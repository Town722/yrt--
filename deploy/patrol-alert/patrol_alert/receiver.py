"""地面站接收端：先持久化，再回应用层 ACK。

幂等规则：
- 同一 (device, event, version) 重复到达 → 不重复展示，但重新回 ACK（ACK 可能丢了）。
- 更老的版本 → 只归档为 superseded，不改当前状态，仍回 ACK（让发送端停这一版）。
- 已解除的事件 → 任何"复活"版本都不采纳，只留 rejected 记录。
媒体单独确认，每块落盘后回 media_ack；摘要的 ACK 不能当作媒体已送达。
"""
from __future__ import annotations

import os

from . import wire
from .config import DEFAULTS
from .event import AlertEvent, EventBook, StorageError
from .store import Journal, read_jsonl


class GroundReceiver:
    def __init__(self, root, policy=DEFAULTS, fsync=True, on_alarm=None, store_media=True):
        self.root = root
        self.policy = policy
        self.fsync = fsync
        self.on_alarm = on_alarm
        self.store_media = store_media
        os.makedirs(root, exist_ok=True)
        self.journal = Journal(os.path.join(root, 'ground-events.jsonl'), fsync=fsync)
        self.media_dir = os.path.join(root, 'media')
        os.makedirs(self.media_dir, exist_ok=True)
        self.book = EventBook()
        self.persisted = {}       # (device,event,version) -> record dict
        self.latest = {}          # (device,event) -> record dict（当前展示）
        self.media_chunks = {}    # (device,event,version,media_seq) -> set(index)
        self.stats = dict(accepted=0, duplicate=0, superseded=0, reactivation=0,
                          invalid=0, media_chunks=0, media_bytes=0, conflicts=0,
                          received=0)
        self.records = []
        self.alarms = []
        self._load()

    def _load(self):
        """重启后从日志恢复幂等状态，避免同一个版本被重新展示。"""
        path = os.path.join(self.root, 'ground-events.jsonl')
        if not os.path.isfile(path):
            return
        for row in read_jsonl(path):
            if row.get('kind') == 'event':
                event = AlertEvent.from_record(row['event'])
                self.persisted[event.key + (event.version,)] = row
                if row.get('accepted'):
                    accepted, _ = self.book.accept(event)
                    if accepted:
                        self.latest[event.key] = dict(row, current=True)
            elif row.get('kind') == 'media':
                key = (row['event'][0], row['event'][1], row['version'], row['media_seq'])
                self.media_chunks.setdefault(key, set()).add(row['chunk'])

    def _alarm(self, kind, detail):
        entry = dict(kind=kind, detail=str(detail), at=len(self.alarms))
        self.alarms.append(entry)
        if self.on_alarm:
            self.on_alarm(entry)

    # ------------------------------------------------------------------ 收包
    def receive(self, link, data, now):
        message = wire.decode(data)
        if message is None:
            self.stats['invalid'] += 1
            return None
        self.stats['received'] += 1
        if message['kind'] == 'summary':
            return self._event(link, message, now, wire.KIND_SUMMARY)
        if message['kind'] == 'detail':
            return self._detail(link, message, now)
        if message['kind'] == 'media':
            return self._media(link, message, now)
        return None

    def _event(self, link, message, now, acked_kind):
        event = AlertEvent(device_id=message['device_id'], event_id=message['event_id'],
                           version=message['version'], state=message['state'],
                           sampled_at_ns=max(1, message['sampled_at_ns']),
                           location_valid=message['location_valid'],
                           lat=message['lat'], lon=message['lon'],
                           bearing_deg=message['bearing_deg'],
                           smoke_pct=message['smoke_pct'], temp_c=message['temp_c'],
                           confidence_pct=message['confidence_pct'],
                           media_ref=None)
        key = event.key + (event.version,)
        previous = self.persisted.get(key)
        if previous is not None:
            if previous['event'] != event.record():
                self.stats['conflicts'] += 1
                self._alarm('version_conflict', f'{event.event_id:016x} v{event.version}')
            self.stats['duplicate'] += 1
            self.records.append(dict(kind='duplicate', link=link, version=event.version,
                                     backfill=message['backfill'], at=now,
                                     event=event.key))
            return self._ack(event, backfill=message['backfill'], acked_kind=acked_kind,
                         seq=message['seq'])

        current = self.book.get(event.key)
        accepted, reason = self.book.accept(event)
        if not accepted and reason == 'version_conflict':
            self.stats['conflicts'] += 1
        if reason == 'stale_version':
            self.stats['superseded'] += 1
        if reason == 'reactivation':
            self.stats['reactivation'] += 1
        record = dict(kind='event', link=link, accepted=accepted, reason=reason,
                      backfill=message['backfill'], at=now,
                      event=event.record())
        try:
            self.journal.append(record)
        except StorageError as error:
            self._alarm('ground_storage_failure', error)
            return None      # 没有落盘，绝不回 ACK
        self.persisted[key] = record
        self.records.append(dict(kind='event', link=link, accepted=accepted, reason=reason,
                                 backfill=message['backfill'], at=now, event=event.key,
                                 version=event.version))
        if accepted:
            self.stats['accepted'] += 1
            self.latest[event.key] = dict(record, current=True)
            self.records[-1]['display'] = True
        elif current is not None and reason in ('stale_version', 'version_conflict'):
            self.records[-1]['display'] = False
        return self._ack(event, backfill=message['backfill'], acked_kind=acked_kind,
                         seq=message['seq'])

    def _detail(self, link, message, now):
        event = AlertEvent(device_id=message['device_id'], event_id=message['event_id'],
                           version=message['version'], state='review', sampled_at_ns=1, location_valid=False)
        record = dict(kind='detail', link=link, backfill=message['backfill'],
                      at=now, payload=message['payload'], event=event.key,
                      version=event.version)
        try:
            self.journal.append(record)
        except StorageError as error:
            self._alarm('ground_storage_failure', error)
            return None
        return self._ack(event, backfill=message['backfill'], acked_kind=wire.KIND_DETAIL)

    def _media(self, link, message, now):
        key = (message['device_id'], message['event_id'], message['version'],
               message['media_seq'])
        done = self.media_chunks.setdefault(key, set())
        if message['chunk_index'] in done:
            self.stats['duplicate'] += 1
            return self._media_ack(message, link)
        if self.store_media:
            name = (f'{message["event_id"]:016x}-v{message["version"]}'
                    f'-m{message["media_seq"]}-{message["chunk_index"]:03d}.bin')
            path = os.path.join(self.media_dir, name)
            temporary = path + '.tmp'
            try:
                with open(temporary, 'wb') as stream:
                    stream.write(message['data'])
                    stream.flush()
                    if self.fsync:
                        os.fsync(stream.fileno())
                os.replace(temporary, path)
            except OSError as error:
                self._alarm('media_storage_failure', error)
                return None
        done.add(message['chunk_index'])
        self.stats['media_chunks'] += 1
        self.stats['media_bytes'] += len(message['data'])
        self.records.append(dict(kind='media', link=link, event=(message['device_id'],
                                 message['event_id']), version=message['version'],
                                 media_seq=message['media_seq'],
                                 chunk=message['chunk_index'], at=now,
                                 backfill=message['backfill']))
        return self._media_ack(message, link)

    def _ack(self, event, *, backfill, acked_kind, seq):
        return wire.encode_ack(event, seq, persisted=True, backfill=backfill,
                               acked_kind=acked_kind)

    def _media_ack(self, message, link):
        event = AlertEvent(device_id=message['device_id'], event_id=message['event_id'],
                           version=message['version'], state='review', sampled_at_ns=1, location_valid=False)
        return wire.encode_media_ack(event, message['media_seq'], message['chunk_index'],
                                     message['seq'], persisted=True,
                                     backfill=message['backfill'])

    # ------------------------------------------------------------------ 展示
    def display(self):
        rows = []
        for key, record in sorted(self.latest.items()):
            event = AlertEvent.from_record(record['event'])
            rows.append(dict(device_id=event.device_id, event_id=event.event_id,
                             version=event.version, state=event.state,
                             backfill=record['backfill'], link=record['link'],
                             lat=event.lat, lon=event.lon,
                             location_valid=event.location_valid,
                             sampled_at_ns=event.sampled_at_ns))
        return rows

    def close(self):
        self.journal.close()
"""持久化：事件日志 + 独立发送队列（outbox）。

- 先落盘再入队；每次写入 fsync，失败抛 StorageError 并留显式告警记录。
- 队列按 (device, event, version) 建键，确认按链路记录。一个版本拿到任一有效
  确认就停止重试，但不会把其它链路标成已送达。
- 重启恢复用墙钟估算停机时长，再把剩余 TTL 换回新的单调时钟；运行期超时用单调时钟。
"""
from __future__ import annotations

import hashlib
import json
import os

from .config import QueuePolicy
from .event import AlertEvent, StorageError


class Journal:
    """一行一个 JSON 的追加日志，写入即 fsync。"""

    def __init__(self, path, *, fsync=True):
        self.path = path
        self.fsync = fsync
        self.directory = os.path.dirname(os.path.abspath(path))
        os.makedirs(self.directory, exist_ok=True)
        self.handle = open(path, 'a', encoding='utf-8', buffering=1)

    def append(self, record):
        line = json.dumps(record, ensure_ascii=False, separators=(',', ':'))
        try:
            self.handle.write(line + '\n')
            self.handle.flush()
            if self.fsync:
                os.fsync(self.handle.fileno())
        except OSError as error:
            raise StorageError(f'写入 {self.path} 失败: {error}') from error

    def close(self):
        try:
            self.handle.close()
        except OSError:
            pass


def read_jsonl(path):
    if not os.path.isfile(path):
        return
    with open(path, encoding='utf-8') as stream:
        for line in stream:
            line = line.strip()
            if not line:
                continue
            try:
                yield json.loads(line)
            except ValueError:
                # 断电时可能留半行；跳过并继续，不让一条坏行毁掉整个队列。
                continue


class EventStore:
    """车辆侧事件日志。报警必须先落盘；落盘失败显式告警但不阻塞发送。"""

    def __init__(self, path, *, fsync=True):
        self.journal = Journal(path, fsync=fsync)

    def append(self, event):
        self.journal.append(dict(op='event', **event.record()))
        return True

    def load(self):
        return [AlertEvent.from_record(row) for row in read_jsonl(self.journal.path)
                if row.get('op') == 'event']

    def close(self):
        self.journal.close()


class MediaJob:
    """分块媒体。内容由事件派生，重启后可重建，不需要把视频本体塞进队列。"""

    def __init__(self, kind, media_seq, total_bytes, chunk_bytes, *, acked=None,
                 retain=False):
        self.kind = kind
        self.media_seq = media_seq
        self.total_bytes = total_bytes
        self.chunk_bytes = chunk_bytes
        self.total_chunks = max(1, -(-total_bytes // chunk_bytes))
        self.acked = set(acked or ())
        self.failed = set()
        # 告警证据（活动告警产生的视频）不能因为一次降级就被静默放弃；
        # 实时视频（例如解除后的巡检流）允许在降级时主动结束。
        self.retain = retain
        self.paused = False
        self.abandoned = False
        self.paused_until = 0.0
        self.retry_count = 0
        self.link = None
        self.started = None

    def chunk(self, index, event):
        if not 0 <= index < self.total_chunks:
            raise IndexError(index)
        size = min(self.chunk_bytes, self.total_bytes - index * self.chunk_bytes)
        seed = f'{event.event_id:016x}:{event.version}:{self.media_seq}:{index}'.encode()
        block = b''
        counter = 0
        while len(block) < size:
            block += hashlib.blake2b(seed + counter.to_bytes(4, 'big'), digest_size=64).digest()
            counter += 1
        return block[:size]

    @property
    def done(self):
        return (self.abandoned or len(self.acked | self.failed) >= self.total_chunks)

    @property
    def delivered(self):
        return self.abandoned is False and len(self.acked) >= self.total_chunks


class Item:
    def __init__(self, event, created_mono, created_wall_ns, ttl_s, *, durable=True):
        self.event = event
        self.created_mono = created_mono
        self.created_wall_ns = created_wall_ns
        self.ttl_s = ttl_s
        self.deadline_mono = created_mono + ttl_s
        self.durable = durable
        self.acked = {}            # link -> 确认时刻（单调）
        self.acked_wall = {}       # link -> 确认墙钟，跨重启后仍能算首次确认延迟
        self.attempts = {}         # link -> 次数
        self.first_sent = None
        self.next_due = created_mono
        self.backoff_index = 0
        self.media = []
        self.expired = False
        self.dropped = False

    @property
    def key(self):
        return self.event.key + (self.event.version,)

    @property
    def confirmed(self):
        return bool(self.acked)

    def due(self, now):
        return (not self.confirmed and not self.expired and not self.dropped
                and now >= self.next_due and now <= self.deadline_mono)

    def add_media(self, kind, total_bytes, chunk_bytes, *, retain=False):
        job = MediaJob(kind, len(self.media) + 1, total_bytes, chunk_bytes,
                       retain=retain)
        self.media.append(job)
        return job


class Outbox:
    def __init__(self, path, clock, policy=None, *, on_alarm=None, fsync=True, load=True):
        self.path = path
        self.clock = clock
        self.policy = policy or QueuePolicy()
        self.on_alarm = on_alarm
        self.fsync = fsync
        self.items = {}
        self.alarms = []
        self.dropped = 0
        self.journal = None
        self.recovered = dict(recovered=0, skipped=0, elapsed_s=None)
        os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
        if load and os.path.isfile(path) and os.path.getsize(path) > 0:
            restored, info = recover(path, clock, self.policy, on_alarm=on_alarm, fsync=fsync)
            self.items = restored.items
            self.alarms = restored.alarms
            self.dropped = restored.dropped
            self.recovered = info

    # ------------------------------------------------------------------ 告警
    def _alarm(self, kind, detail):
        entry = dict(kind=kind, detail=str(detail), at=round(self.clock.monotonic(), 3))
        self.alarms.append(entry)
        if self.on_alarm:
            self.on_alarm(entry)

    def _open(self):
        if self.journal is None:
            self.journal = Journal(self.path, fsync=self.fsync)

    def _write(self, record):
        try:
            self._open()
            self.journal.append(record)
            return True
        except StorageError as error:
            self._alarm('storage_failure', error)
            return False

    # ------------------------------------------------------------------ 入队
    def put(self, event: AlertEvent, now=None):
        now = self.clock.monotonic() if now is None else now
        wall = self.clock.wall_ns()
        existing = self.items.get(event.key + (event.version,))
        if existing:
            return existing
        ttl = self.policy.cleared_ttl_s if event.state == 'cleared' else self.policy.ttl_s
        item = Item(event, now, wall, ttl)
        self.items[item.key] = item
        durable = self._write(dict(op='put', at_wall_ns=wall, event=event.record()))
        item.durable = durable
        if not durable:
            self._alarm('queue_not_durable', f'{event.device_id}/{event.event_id:016x} v{event.version}')
        self._enforce(now)
        return item

    def add_media(self, item, kind, total_bytes, chunk_bytes, *, retain=None):
        if retain is None:
            retain = item.event.state in ('suspected', 'review', 'escalate')
        job = item.add_media(kind, total_bytes, chunk_bytes, retain=retain)
        ok = self._write(dict(op='media', at_wall_ns=self.clock.wall_ns(),
                              device_id=item.event.device_id, event_id=item.event.event_id,
                              version=item.event.version, kind=kind, media_seq=job.media_seq,
                              total_bytes=total_bytes, chunk_bytes=chunk_bytes,
                              retain=retain))
        if not ok:
            self._alarm('media_not_durable', f'{item.event.event_id:016x} v{item.event.version}')
        return job

    def expire(self, now=None):
        """推进 TTL：即使没有新事件，也要把过期项显式标记并落盘。"""
        now = self.clock.monotonic() if now is None else now
        self._enforce(now)

    def _enforce(self, now):
        """上限和过期：先清过期，再按"最旧、最低优先级"丢，解除消息最后丢。"""
        for item in list(self.items.values()):
            if not item.expired and now > item.deadline_mono and not item.confirmed:
                record = dict(op='expire', at_wall_ns=self.clock.wall_ns(),
                              device_id=item.event.device_id, event_id=item.event.event_id,
                              version=item.event.version)
                if self._write(record):
                    item.expired = True
                    if self._has_pending_evidence(item):
                        self._alarm('evidence_expired',
                                    f'{item.event.event_id:016x} v{item.event.version}')
                else:
                    # 落盘失败时不能把内存状态改成"已过期"：否则重启后队列会
                    # 以为它还活着，而当前进程又不再重试，状态就分叉了。
                    self._alarm('expire_not_durable',
                                f'{item.event.event_id:016x} v{item.event.version}')
        live = [item for item in self.items.values() if not item.confirmed and not item.expired
                and not item.dropped]
        total_bytes = sum(self._item_bytes(item) for item in live)
        if len(live) <= self.policy.max_items and total_bytes <= self.policy.max_bytes:
            return
        order = sorted(live, key=lambda item: (item.event.state == 'cleared',
                                               item.event.version, item.created_mono))
        for item in order:
            if len(live) <= self.policy.max_items and total_bytes <= self.policy.max_bytes:
                break
            record = dict(op='drop', at_wall_ns=self.clock.wall_ns(),
                          device_id=item.event.device_id, event_id=item.event.event_id,
                          version=item.event.version, reason='queue_cap')
            if not self._write(record):
                self._alarm('drop_not_durable',
                            f'{item.event.event_id:016x} v{item.event.version}')
                continue
            item.dropped = True
            live.remove(item)
            self.dropped += 1
            total_bytes -= self._item_bytes(item)
            if self._has_pending_evidence(item):
                self._alarm('evidence_dropped',
                            f'{item.event.event_id:016x} v{item.event.version}')
            self._alarm('queue_drop', f'{item.event.event_id:016x} v{item.event.version}')

    @staticmethod
    def _has_pending_evidence(item):
        return any(job.retain and not job.done and not job.delivered
                   for job in item.media)

    @staticmethod
    def _item_bytes(item):
        return sum(job.total_bytes for job in item.media) + 128

    # ------------------------------------------------------------------ 确认
    def ack(self, device_id, event_id, version, link, now=None, at_wall_ns=None):
        now = self.clock.monotonic() if now is None else now
        item = self.items.get((device_id, event_id, version))
        if item is None:
            self._alarm('ack_unknown', f'{device_id}/{event_id:016x} v{version} {link}')
            return False
        if link in item.acked:
            return True
        at_wall_ns = self.clock.wall_ns() if at_wall_ns is None else int(at_wall_ns)
        durable = self._write(dict(op='ack', at_wall_ns=at_wall_ns, device_id=device_id,
                                   event_id=event_id, version=version, link=link))
        if not durable:
            self._alarm('ack_not_durable',
                        f'{device_id}/{event_id:016x} v{version} {link}')
            return False
        item.acked[link] = now
        item.acked_wall[link] = at_wall_ns
        return True

    def media_ack(self, device_id, event_id, version, media_seq, chunk_index, now=None):
        item = self.items.get((device_id, event_id, version))
        if item is None:
            self._alarm('media_ack_unknown',
                        f'{device_id}/{event_id:016x} v{version} m{media_seq}/{chunk_index}')
            return False
        for job in item.media:
            if job.media_seq == media_seq:
                if chunk_index in job.acked:
                    return True
                durable = self._write(dict(op='media_ack', at_wall_ns=self.clock.wall_ns(),
                                           device_id=device_id, event_id=event_id,
                                           version=version, media_seq=media_seq,
                                           chunk_index=chunk_index))
                if not durable:
                    self._alarm('media_ack_not_durable',
                                f'{event_id:016x} v{version} m{media_seq}/{chunk_index}')
                    return False
                job.acked.add(chunk_index)
                return True
        return False

    def mark_sent(self, item, link, now=None):
        now = self.clock.monotonic() if now is None else now
        item.attempts[link] = item.attempts.get(link, 0) + 1
        if item.first_sent is None:
            item.first_sent = now
        backoff = self.policy.retry_backoff_s
        index = min(item.backoff_index, len(backoff) - 1)
        item.next_due = now + backoff[index]
        item.backoff_index = min(item.backoff_index + 1, len(backoff) - 1)

    # ------------------------------------------------------------------ 查询
    def latest_for_event(self, device_id, event_id):
        versions = [item for item in self.items.values()
                    if item.event.device_id == device_id and item.event.event_id == event_id
                    and not item.dropped]
        return max(versions, key=lambda item: item.event.version) if versions else None

    def due(self, now, *, backfill=False):
        """正常模式只发每个事件的最新版本；补传模式才发历史版本。"""
        if backfill:
            pool = [item for item in self.items.values() if item.due(now)]
        else:
            # 先锁定每个事件的全局最新版，再判断是否到点；
            # 不能只在"当前到期"的集合里挑最新，否则旧版会在新版退避期间被顺手发出去。
            newest = {}
            for item in self.items.values():
                if item.dropped:
                    continue
                key = item.event.key
                if key not in newest or item.event.version > newest[key].event.version:
                    newest[key] = item
            pool = [item for item in newest.values() if item.due(now)]
        return sorted(pool, key=lambda item: (item.event.state == 'cleared',
                                              item.created_mono))

    def history(self, device_id, event_id, before_version):
        return sorted((item for item in self.items.values()
                       if item.event.device_id == device_id
                       and item.event.event_id == event_id
                       and item.event.version < before_version
                       and not item.confirmed and not item.dropped),
                      key=lambda item: item.event.version)

    def stats(self):
        live = [item for item in self.items.values() if not item.dropped]
        return dict(items=len(live),
                    unconfirmed=sum(1 for item in live if not item.confirmed),
                    expired=sum(1 for item in live if item.expired),
                    dropped=self.dropped,
                    alarms=len(self.alarms),
                    durable=all(item.durable for item in live))

    def close(self):
        if self.journal:
            self.journal.close()
            self.journal = None


def recover(path, clock, policy=None, *, on_alarm=None, fsync=True):
    """从 outbox.jsonl 重建队列。停机时长用墙钟估，剩余 TTL 落到新单调时钟。"""
    outbox = Outbox(path, clock, policy, on_alarm=on_alarm, fsync=fsync, load=False)
    records = list(read_jsonl(path))
    if not records:
        return outbox, dict(recovered=0, skipped=0, elapsed_s=None)
    puts = {}
    acks = []
    media_acks = []
    expires = set()
    drops = set()
    for row in records:
        op = row.get('op')
        if op == 'put':
            event = AlertEvent.from_record(row['event'])
            item = Item(event, 0.0, int(row.get('at_wall_ns', clock.wall_ns())),
                        outbox.policy.cleared_ttl_s if event.state == 'cleared'
                        else outbox.policy.ttl_s)
            puts[item.key] = item
        elif op == 'ack':
            acks.append(row)
        elif op == 'media':
            key = (row['device_id'], row['event_id'], row['version'])
            item = puts.get(key)
            if item:
                item.add_media(row['kind'], int(row['total_bytes']), int(row['chunk_bytes']),
                               retain=bool(row.get(
                                   'retain', item.event.state in ('suspected', 'review', 'escalate'))))
        elif op == 'media_ack':
            media_acks.append(row)
        elif op == 'expire':
            expires.add((row['device_id'], row['event_id'], row['version']))
        elif op == 'drop':
            drops.add((row['device_id'], row['event_id'], row['version']))
    skipped = 0
    newest_wall = 0
    for item in list(puts.values()):
        newest_wall = max(newest_wall, item.created_wall_ns)
        if item.created_wall_ns <= 0:
            skipped += 1
            puts.pop(item.key, None)
    elapsed = max(0.0, (clock.wall_ns() - newest_wall) / 1e9) if puts else None
    now = clock.monotonic()
    for item in puts.values():
        age = max(0.0, (clock.wall_ns() - item.created_wall_ns) / 1e9)
        item.created_mono = now - min(age, item.ttl_s)
        item.deadline_mono = item.created_mono + item.ttl_s
        item.next_due = now
        item.expired = age >= item.ttl_s or item.key[:3] in expires
        item.dropped = item.key[:3] in drops
    for row in acks:
        key = (row['device_id'], row['event_id'], row['version'])
        if key in puts:
            puts[key].acked[row['link']] = now
            if row.get('at_wall_ns') is not None:
                puts[key].acked_wall[row['link']] = int(row['at_wall_ns'])
    for row in media_acks:
        item = puts.get((row['device_id'], row['event_id'], row['version']))
        if item:
            for job in item.media:
                if job.media_seq == row['media_seq']:
                    job.acked.add(row['chunk_index'])
    outbox.items = puts
    return outbox, dict(recovered=len(puts), skipped=skipped, elapsed_s=elapsed)
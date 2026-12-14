"""车辆侧发送端：告警优先、按版本确认、恢复补传。

控制回路的接口只有 `submit()` 一个写操作：它只做"落盘 + 入队"，不等待任何链路，
所以不会阻塞控制。真正的发送在 `tick()` 里，由调用方按固定节拍推进（本机演示用
SimClock，现场接 100 ms 定时器）。
"""
from __future__ import annotations

import math
import os

from . import store, wire
from .config import DEFAULTS, LINKS
from .event import AlertEvent, EventBook, EventIdAllocator, StorageError
from .links import LinkMonitor
from .lora import LoraBudget
from .planner import AlertPlanner


class AlertSender:
    def __init__(self, root, clock, transport, policy=DEFAULTS, links=LINKS,
                 on_alarm=None, fsync=True):
        self.root = root
        self.clock = clock
        self.transport = transport
        self.policy = policy
        self.links = tuple(links)
        self.on_alarm = on_alarm
        os.makedirs(root, exist_ok=True)

        self.events = store.EventStore(os.path.join(root, 'events.jsonl'), fsync=fsync)
        self.book = EventBook()
        for event in self.events.load():
            self.book.accept(event)
        self.allocator = EventIdAllocator(root, clock, on_error=self._alarm)
        self.outbox, self.recovered = store.recover(
            os.path.join(root, 'outbox.jsonl'), clock, policy.queue,
            on_alarm=self._alarm, fsync=fsync)

        self.monitor = LinkMonitor(policy, self.links)
        self.lora = LoraBudget(policy.lora)
        self.planner = AlertPlanner(policy)
        self.seq = 0
        self.inflight = {}
        self.media_inflight = {}
        self.media_attempts = {}
        self.recovery = {}
        self.recovery_media = set()
        # 重启后队列里还有未确认事件时，按"刚从断链恢复"处理：先同步最新再补历史。
        pending = any(not item.confirmed and not item.expired
                      for item in self.outbox.items.values())
        self.last_state = dict.fromkeys(self.links, 'down' if pending else 'unknown')
        self._boot_recovery = pending
        self._stale_seen = set()
        self.alarms = []
        self.log = []
        self.tick_count = 0

    # ------------------------------------------------------------------ 工具
    def _alarm(self, entry):
        if isinstance(entry, str):
            entry = dict(kind='alarm', detail=entry, at=round(self.clock.monotonic(), 3))
        self.alarms.append(entry)
        if self.on_alarm:
            self.on_alarm(entry)

    def _next_seq(self):
        self.seq = (self.seq + 1) & 0xFFFFFFFF
        return self.seq

    def _rto(self, link):
        srtt = self.monitor.paths[link].srtt
        base = self.policy.link.ack_rto_s
        if srtt is not None:
            base = max(base, 2.5 * srtt)
        return min(base, 2 * self.policy.link.ack_rto_s)

    # ------------------------------------------------------------------ 入队
    def submit(self, event: AlertEvent):
        """落盘并入队。返回 accepted/reason，不等待链路。"""
        ok, reason = self.book.accept(event)
        if not ok:
            self.log.append(dict(kind='submit_rejected', reason=reason,
                                 event=event.key, version=event.version,
                                 at=self.clock.monotonic()))
            return dict(accepted=False, reason=reason)
        try:
            self.events.append(event)
            durable = True
        except StorageError as error:
            durable = False
            self._alarm(dict(kind='event_not_durable', detail=str(error),
                             at=round(self.clock.monotonic(), 3),
                             event=f'{event.device_id}/{event.event_id:016x}'))
        item = self.outbox.put(event)
        if event.media_ref and not item.media:
            media = self.policy.media
            self.outbox.add_media(item, 'video', media.video_bytes,
                                  media.chunk_bytes.get('wifi', 1024))
            self.outbox.add_media(item, 'image', media.image_bytes,
                                  media.chunk_bytes.get('wifi', 1024))
        self.log.append(dict(kind='submit', event=event.key, version=event.version,
                             state=event.state, durable=durable,
                             media=bool(item.media), at=self.clock.monotonic()))
        return dict(accepted=True, reason=reason, durable=durable, item=item)

    # ------------------------------------------------------------------ 发送
    def tick(self, now=None):
        now = self.clock.monotonic() if now is None else now
        self.tick_count += 1
        actions = []
        self._settle(now, actions)
        self._update_links(now)
        self._run_recovery(now, actions)
        alert_pending = any(not item.confirmed and not item.expired and not item.dropped
                            and item.event.state in ('suspected', 'review', 'escalate')
                            for item in self._latest_items().values())
        for item in self.outbox.due(now):
            plan = self.planner.plan(item, self.monitor, self.lora, now,
                                     alert_pending=alert_pending,
                                     has_media=bool(item.media))
            if plan.local_only:
                self.log.append(dict(kind='local_only', event=item.event.key,
                                     version=item.event.version, at=now))
                continue
            for action in plan.actions:
                if action.deferred:
                    actions.append(dict(link=action.link, kind=action.kind, result='deferred',
                                        reason=action.reason, at=now,
                                        event=item.event.key, version=item.event.version))
                    continue
                if action.link in self.recovery:
                    continue
                actions.append(self._send_summary(item, action.link, now,
                                                  reason=action.reason, backfill=False))
        previous_tier = self.planner.media.tier
        tier, media_link, media_reason = self.planner.media.decide(
            self.monitor, now, alert_pending=alert_pending)
        if previous_tier == 'video' and tier != 'video':
            # 降级即放弃当前视频的剩余分块，避免队列里永远有一个"差几块"的僵尸任务。
            for item in self.outbox.items.values():
                for job in item.media:
                    if job.kind == 'video' and not job.done:
                        job.failed.update(set(range(job.total_chunks))
                                          - job.acked - job.failed)
        if not alert_pending and tier != 'none' and media_link:
            actions.extend(self._run_media(now, tier, media_link))
        return actions

    def _settle(self, now, actions):
        for key, record in list(self.inflight.items()):
            link = key[3]
            if now - record['sent'] <= self._rto(link):
                continue
            self.monitor.observe_timeout(link, now)
            self.monitor.awaiting = max(0, self.monitor.awaiting - 1)
            actions.append(dict(link=link, kind=record['kind'], result='timeout',
                                event=key[:2], version=key[2], at=now))
            self.log.append(dict(kind='ack_timeout', link=link, event=key[:2],
                                 version=key[2], sent=record['sent'], at=now))
            del self.inflight[key]
        for key, record in list(self.media_inflight.items()):
            link = key[5]
            if now - record['sent'] <= self._rto(link):
                continue
            job = record['job']
            attempts = self.media_attempts.get(key, 0) + 1
            self.media_attempts[key] = attempts
            self.monitor.media[link].backlog_bytes = max(
                0, self.monitor.media[link].backlog_bytes - record['bytes'])
            if self.monitor.media[link].throughput_bps is None:
                self.monitor.media[link].probe_failures += 1
            if attempts >= 3:
                job.failed.add(record['index'])
            actions.append(dict(link=link, kind='media', result='timeout',
                                event=key[:2], version=key[2],
                                chunk=record['index'], at=now))
            del self.media_inflight[key]

    def _send_summary(self, item, link, now, *, reason, backfill):
        frame = wire.encode_summary(item.event, self._next_seq(), backfill=backfill)
        try:
            sent = self.transport.send(link, frame)
        except OSError:
            sent = False
        if sent:
            self.outbox.mark_sent(item, link, now)
            self.monitor.note_sent(now)
            self.inflight[item.event.key + (item.event.version, link)] = dict(
                sent=now, bytes=len(frame), kind='summary', backfill=backfill)
            self.monitor.awaiting += 1
            if link == 'lora':
                self.lora.note(now, len(frame))
            result = 'sent'
        else:
            self.monitor.observe_local_failure(link, now)
            self.outbox.mark_sent(item, link, now)
            result = 'local_failure'
        record = dict(link=link, kind='summary', result=result, reason=reason,
                      bytes=len(frame), backfill=backfill, at=now,
                      event=item.event.key, version=item.event.version)
        self.log.append(dict(record, kind='send'))
        return record

    # ------------------------------------------------------------------ 链路
    def _update_links(self, now):
        views = self.monitor.view(now)
        for link in self.links:
            state = views[link]['state']
            previous = self.last_state.get(link)
            if state == 'unknown' and self.monitor.stale(now):
                self._stale_seen.add(link)
            newly_usable = state in ('up', 'degraded') and previous not in ('up', 'degraded')
            if newly_usable and (previous == 'down' or link in self._stale_seen
                                 or (self._boot_recovery and previous == 'unknown')):
                # 只有"确认坏过又回来"（或重启后台账里有未确认事件）才进入恢复同步；
                # 冷启动的 unknown 不算恢复。
                self.recovery[link] = dict(started=now, phase='sync',
                                           sent_new=set(), sent_hist=set())
                self.recovery_media.discard(link)
                self._stale_seen.discard(link)
                self.log.append(dict(kind='link_usable', link=link, at=now))
            elif state == 'down' and previous != 'down':
                self.log.append(dict(kind='link_down', link=link, at=now))
            if state != 'unknown':
                self.last_state[link] = state

    def _latest_items(self):
        latest = {}
        for item in self.outbox.items.values():
            if item.dropped:
                continue
            key = item.event.key
            if key not in latest or item.event.version > latest[key].event.version:
                latest[key] = item
        return latest

    def _run_recovery(self, now, actions):
        """先同步最新状态，再补历史，最后补证据；补历史与证据都带 backfill 标记。"""
        latest = self._latest_items()
        for link, record in list(self.recovery.items()):
            if self.last_state.get(link) not in ('up', 'degraded'):
                continue
            if record['phase'] == 'sync':
                blocked = False
                for key, item in latest.items():
                    if (item.event.key + (item.event.version, link)) in self.inflight:
                        record['sent_new'].add(key)
                        continue
                    if key in record['sent_new']:
                        continue
                    if link == 'lora':
                        ok, _ = self.lora.can_send(now, wire.SIZE_SUMMARY)
                        if not ok:
                            blocked = True
                            continue
                    actions.append(self._send_summary(item, link, now, reason='recovery_sync',
                                                      backfill=False))
                    record['sent_new'].add(key)
                if blocked:
                    continue
                record['phase'] = 'history'
            if record['phase'] == 'history':
                blocked = False
                for item in sorted(self.outbox.items.values(),
                                   key=lambda i: (i.event.key, i.event.version)):
                    if item.dropped or item.confirmed:
                        continue
                    key = item.event.key
                    if latest.get(key) is item:
                        continue
                    if (key + (item.event.version,)) in record['sent_hist']:
                        continue
                    if link == 'lora':
                        ok, _ = self.lora.can_send(now, wire.SIZE_SUMMARY)
                        if not ok:
                            blocked = True
                            continue
                    actions.append(self._send_summary(item, link, now, reason='recovery_backfill',
                                                      backfill=True))
                    record['sent_hist'].add(key + (item.event.version,))
                if blocked:
                    continue
                record['phase'] = 'media'
                self.recovery_media.add(link)
                for item in latest.values():
                    for job in item.media:
                        job.failed.clear()
                continue
            if record['phase'] == 'media':
                self.recovery.pop(link)

    # ------------------------------------------------------------------ 媒体
    def _media_candidates(self, tier):
        chosen = []
        for item in sorted(self.outbox.items.values(),
                           key=lambda i: i.created_mono, reverse=True):
            if item.dropped:
                continue
            latest = self.outbox.latest_for_event(item.event.device_id, item.event.event_id)
            if latest is not item:
                continue
            for job in item.media:
                if job.kind != tier:
                    continue
                if job.done:
                    continue
                chosen.append((item, job))
        return chosen

    def _run_media(self, now, tier, link, *, backfill=False, limit=2):
        if tier not in ('video', 'image') or link == 'lora':
            return []
        actions = []
        sent = 0
        for item, job in self._media_candidates(tier):
            if sent >= limit:
                break
            chunk_bytes = self.policy.media.chunk_bytes.get(link, 900)
            for index in range(job.total_chunks):
                if sent >= limit:
                    break
                if index in job.acked or index in job.failed:
                    continue
                key = item.event.key + (item.event.version, job.media_seq, index, link)
                if key in self.media_inflight:
                    continue
                data = job.chunk(index, item.event)
                frame = wire.encode_media(item.event, self._next_seq(), job.media_seq,
                                          index, job.total_chunks, data,
                                          last=index == job.total_chunks - 1,
                                          backfill=backfill or link in self.recovery_media)
                try:
                    ok = self.transport.send(link, frame)
                except OSError:
                    ok = False
                if not ok:
                    self.monitor.observe_local_failure(link, now)
                    continue
                job.link = link
                job.started = job.started or now
                self.media_inflight[key] = dict(sent=now, bytes=len(frame), job=job,
                                                index=index, item=item)
                self.monitor.media[link].backlog_bytes += len(frame)
                actions.append(dict(link=link, kind='media', result='sent', chunk=index,
                                    total=job.total_chunks, bytes=len(frame),
                                    event=item.event.key, version=item.event.version,
                                    backfill=backfill or link in self.recovery_media, at=now))
                sent += 1
        if link in self.recovery_media:
            pending = any(not job.done for item in self.outbox.items.values()
                          if not item.dropped for job in item.media)
            if not pending:
                self.recovery_media.discard(link)
        return actions

    # ------------------------------------------------------------------ 接收
    def on_packet(self, link, data, now=None):
        now = self.clock.monotonic() if now is None else now
        message = wire.decode(data)
        if message is None:
            return dict(result='invalid')
        if message['kind'] == 'ack':
            if not message['persisted']:
                return dict(result='not_persisted')
            key = (message['device_id'], message['event_id'], message['version'], link)
            record = self.inflight.pop(key, None)
            if record is None:
                return dict(result='unmatched_ack', version=message['version'])
            rtt = now - record['sent']
            self.monitor.awaiting = max(0, self.monitor.awaiting - 1)
            self.monitor.observe_ack(link, rtt, now)
            self.outbox.ack(message['device_id'], message['event_id'],
                            message['version'], link, now)
            self.log.append(dict(kind='ack', link=link, event=key[:2],
                                 version=message['version'], rtt=rtt, at=now,
                                 backfill=message['backfill']))
            return dict(result='acked', rtt=rtt, version=message['version'])
        if message['kind'] == 'media_ack':
            key = (message['device_id'], message['event_id'], message['version'],
                   message['media_seq'], message['chunk_index'], link)
            record = self.media_inflight.pop(key, None)
            if record is None:
                return dict(result='unmatched_media_ack')
            rtt = now - record['sent']
            self.outbox.media_ack(message['device_id'], message['event_id'],
                                 message['version'], message['media_seq'],
                                 message['chunk_index'], now)
            self.monitor.media[link].note_ack(record['bytes'], rtt, now,
                                              self.policy.media.throughput_alpha)
            self.monitor.media[link].backlog_bytes = max(
                0, self.monitor.media[link].backlog_bytes - record['bytes'])
            self.log.append(dict(kind='media_ack', link=link, event=key[:2],
                                 version=message['version'], chunk=message['chunk_index'],
                                 at=now))
            return dict(result='media_acked', rtt=rtt)
        return dict(result='ignored', kind=message['kind'])

    # ------------------------------------------------------------------ 状态
    def confirmations(self):
        rows = []
        for item in sorted(self.outbox.items.values(), key=lambda i: (i.event.key, i.event.version)):
            if item.dropped:
                continue
            first = min(item.acked.values()) if item.acked else None
            if item.acked_wall:
                latency = round(max(0.0, (min(item.acked_wall.values())
                                          - item.created_wall_ns) / 1e9), 4)
            else:
                latency = None if first is None else round(first - item.created_mono, 4)
            rows.append(dict(device_id=item.event.device_id,
                             event_id=item.event.event_id,
                             version=item.event.version,
                             state=item.event.state,
                             acked_links=sorted(item.acked),
                             confirmed=bool(item.acked),
                             latency_s=latency,
                             expires_in_s=round(item.deadline_mono - self.clock.monotonic(), 2),
                             durable=item.durable))
        return rows

    def status(self, now=None):
        now = self.clock.monotonic() if now is None else now
        return dict(now=round(now, 3),
                    links=self.monitor.view(now),
                    lora=self.lora.usage(now),
                    queue=self.outbox.stats(),
                    confirmations=self.confirmations(),
                    alarms=self.alarms[-10:],
                    recovered=self.recovered,
                    planner=dict(tier=self.planner.media.tier,
                                 since=round(self.planner.media.since, 3),
                                 history=self.planner.media.history))

    def close(self):
        self.events.close()
        self.outbox.close()
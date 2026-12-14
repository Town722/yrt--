"""车辆侧发送端：告警优先、按版本确认、恢复补传。

控制回路的接口只有 `submit()` 一个写操作：它只做"落盘 + 入队"，不等待任何链路，
所以不会阻塞控制。真正的发送在 `tick()` 里，由调用方按固定节拍推进（本机演示用
SimClock，现场接 100 ms 定时器）。
"""
from __future__ import annotations

import math
import os
from collections import OrderedDict

from . import store, wire
from .config import DEFAULTS, LINKS
from .event import AlertEvent, EventBook, EventIdAllocator, StorageError
from .links import LinkMonitor
from .lora import LoraBudget
from .planner import AlertPlanner


class AlertSender:
    def __init__(self, root, clock, transport, policy=DEFAULTS, links=LINKS,
                 on_alarm=None, fsync=True, routing='fusion'):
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
        self.planner = AlertPlanner(policy, routing=routing)
        self.seq = 0
        # seq -> 发送记录。ACK 必须按 seq 关联，不能再用 (event, version, link)
        # 猜是哪一次发送；超时记录在有界 recent 里保留一段时间，供迟到 ACK 对账。
        self.inflight = {}
        self.inflight_index = {}
        self.recent = OrderedDict()
        self.recent_limit = 256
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

    def _remember(self, seq, record):
        self.recent[seq] = record
        self.recent.move_to_end(seq)
        while len(self.recent) > self.recent_limit:
            # 只淘汰已经结算的记录；仍在途的记录不能因为表满而失去 ACK 对账能力。
            victim = next((key for key, value in self.recent.items()
                           if value.get('state') != 'pending'), None)
            if victim is None:
                break
            self.recent.pop(victim, None)

    def _inflight_for(self, key, version, link):
        seq = self.inflight_index.get(key + (version, link))
        return self.inflight.get(seq) if seq is not None else None

    def _supersede_others(self, record):
        """同版本已由某一路确认：其余路在途副本停止倒计时，但保留在 recent
        里接收迟到 ACK，用于记录“另一路也送达”，且不能把它们误判成丢包。"""
        for seq, other in list(self.inflight.items()):
            if other is record:
                continue
            if (other.get('event_key') == record['event_key']
                    and other.get('version') == record['version']
                    and other.get('kind') == 'summary'):
                self.inflight.pop(seq, None)
                self.inflight_index.pop(other.get('composite'), None)
                other['state'] = 'superseded'
                self.monitor.awaiting = max(0, self.monitor.awaiting - 1)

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
        self.outbox.expire(now)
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
            # 降级时不能把"还没发完的告警证据"直接标 failed：
            # - 活动告警的视频是证据，暂停并留待宽带恢复后补传；
            # - 已解除/实时巡检视频允许主动结束，但要留明确记录。
            for item in self.outbox.items.values():
                for job in item.media:
                    if job.kind != 'video' or job.done:
                        continue
                    if job.retain:
                        job.paused = True
                        actions.append(dict(link=media_link, kind='media',
                                            result='paused_evidence',
                                            event=item.event.key, version=item.event.version,
                                            remaining=job.total_chunks - len(job.acked),
                                            at=now))
                    else:
                        job.abandoned = True
                        actions.append(dict(link=media_link, kind='media',
                                            result='abandoned_live',
                                            event=item.event.key, version=item.event.version,
                                            remaining=job.total_chunks - len(job.acked),
                                            at=now))
        if not alert_pending and tier != 'none' and media_link:
            actions.extend(self._run_media(now, tier, media_link))
        return actions

    def _settle(self, now, actions):
        for seq, record in list(self.inflight.items()):
            link = record['link']
            if now - record['sent'] <= self._rto(link):
                continue
            self.monitor.observe_timeout(link, now)
            self.monitor.awaiting = max(0, self.monitor.awaiting - 1)
            actions.append(dict(link=link, kind=record['kind'], result='timeout',
                                event=record['event_key'], version=record['version'], at=now))
            self.log.append(dict(kind='ack_timeout', link=link, event=record['event_key'],
                                 version=record['version'], seq=seq,
                                 sent=record['sent'], at=now))
            record['state'] = 'timeout'
            record['timed_out_at'] = now
            self.inflight.pop(seq, None)
            self.inflight_index.pop(record['composite'], None)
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
                if job.retain:
                    # 证据不静默丢：暂停一段可观测的退避时间，留告警和待补传状态。
                    job.paused = True
                    job.retry_count = attempts
                    job.paused_until = now + max(30.0, self.policy.queue.ttl_s / 4)
                    self._alarm(dict(kind='evidence_retry',
                                     detail=f'{key[0]}/{key[1]:016x} v{key[2]} '
                                            f'm{key[3]}/{key[4]}',
                                     at=round(now, 3)))
                else:
                    job.failed.add(record['index'])
            actions.append(dict(link=link, kind='media', result='timeout',
                                event=key[:2], version=key[2],
                                chunk=record['index'], at=now))
            record['state'] = 'timeout'
            record['timed_out_at'] = now
            self.media_inflight.pop(key, None)

    def _send_summary(self, item, link, now, *, reason, backfill):
        if getattr(item, 'first_link', None) is None:
            # 切换次数看实际调度决策，而不是事后排序的 ACK 链路。
            item.first_link = link
        composite = item.event.key + (item.event.version, link)
        if composite in self.inflight_index:
            item.next_due = max(item.next_due, now + min(self.policy.queue.retry_backoff_s))
            return dict(link=link, kind='summary', result='already_inflight', reason=reason,
                        at=now, event=item.event.key, version=item.event.version)
        seq = self._next_seq()
        frame = wire.encode_summary(item.event, seq, backfill=backfill)
        try:
            sent = self.transport.send(link, frame)
        except OSError:
            sent = False
        if sent:
            self.outbox.mark_sent(item, link, now)
            self.monitor.note_sent(now)
            record = dict(seq=seq, composite=composite, sent=now, bytes=len(frame),
                          kind='summary', backfill=backfill, state='pending',
                          event_key=item.event.key, version=item.event.version, link=link)
            self.inflight[seq] = record
            self.inflight_index[composite] = seq
            self._remember(seq, record)
            self.monitor.awaiting += 1
            if link == 'lora':
                self.lora.note(now, len(frame))
            result = 'sent'
        else:
            self.monitor.observe_local_failure(link, now)
            self.monitor.note_sent(now)
            self.outbox.mark_sent(item, link, now)
            result = 'local_failure'
        record = dict(link=link, kind='summary', result=result, reason=reason,
                      bytes=len(frame), backfill=backfill, at=now, seq=seq,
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
            # 全断后路径可能一直停在 down（v2 要连续 4 次 ok 才升 up）。
            # 只要这条链路曾被标过 stale、现在又收到及时反馈，就说明上行已恢复，
            # 应尽快进入恢复同步，而不是等状态机慢慢升档。
            recovered_feedback = (link in self._stale_seen
                                  and self.monitor.paths[link].srtt is not None
                                  and now - self.monitor.last_ack.get(link, -math.inf)
                                  <= self.policy.link.feedback_stale_s)
            if ((newly_usable or recovered_feedback)
                    and (previous == 'down' or link in self._stale_seen
                         or recovered_feedback
                         or (self._boot_recovery and previous == 'unknown'))):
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

    def _latest_valid_items(self):
        """最新且未过期的版本；过期版本不能当恢复屏障，也不能挡住更老的补传。"""
        latest = {}
        for item in self.outbox.items.values():
            if item.dropped or item.expired:
                continue
            key = item.event.key
            if key not in latest or item.event.version > latest[key].event.version:
                latest[key] = item
        return latest

    def _run_recovery(self, now, actions):
        """先同步最新状态并等确认，再补历史，最后补证据；补传带 backfill 标记。"""
        latest = self._latest_valid_items()
        for link, record in list(self.recovery.items()):
            # 恢复可能从“down 但刚收到反馈”启动，此时 v2 状态机还没升到 up；
            # 只要最近仍有反馈就继续，反馈过期则暂停等待，防止恢复中再次断网时盲目补传。
            if (self.last_state.get(link) not in ('up', 'degraded')
                    and now - self.monitor.last_ack.get(link, -math.inf)
                    > self.policy.link.feedback_stale_s):
                continue
            if record['phase'] != 'sync':
                # 恢复期间又有新版本：历史补传不能越过"最新状态确认"这道屏障。
                if any(not item.confirmed for item in latest.values()):
                    record['phase'] = 'sync'
                    record['sent_new'].clear()
                    record['sent_hist'].clear()
            if record['phase'] == 'sync':
                blocked = False
                pending = False
                for key, item in latest.items():
                    if item.confirmed:
                        continue
                    pending = True
                    if self._inflight_for(key, item.event.version, link):
                        continue
                    if now < item.next_due:
                        continue
                    if link == 'lora':
                        ok, _ = self.lora.can_send(now, wire.SIZE_SUMMARY)
                        if not ok:
                            blocked = True
                            continue
                    result = self._send_summary(item, link, now, reason='recovery_sync',
                                                backfill=False)
                    if result['result'] == 'sent':
                        record['sent_new'].add(key)
                if pending or blocked:
                    continue
                record['phase'] = 'history'
            if record['phase'] == 'history':
                blocked = False
                waiting = False
                for item in sorted(self.outbox.items.values(),
                                   key=lambda i: (i.event.key, i.event.version)):
                    if item.dropped or item.expired or item.confirmed:
                        continue
                    key = item.event.key
                    if latest.get(key) is item:
                        continue
                    waiting = True
                    if self._inflight_for(key, item.event.version, link):
                        continue
                    if now < item.next_due:
                        continue
                    if link == 'lora':
                        ok, _ = self.lora.can_send(now, wire.SIZE_SUMMARY)
                        if not ok:
                            blocked = True
                            continue
                    result = self._send_summary(item, link, now, reason='recovery_backfill',
                                                backfill=True)
                    actions.append(result)
                    if result['result'] == 'sent':
                        record['sent_hist'].add(key + (item.event.version,))
                if blocked or waiting:
                    continue
                record['phase'] = 'media'
                self.recovery_media.add(link)
                for item in latest.values():
                    for job in item.media:
                        job.failed.clear()
                        job.retry_count = 0
                        job.paused_until = 0.0
                        if job.retain and not job.abandoned:
                            job.paused = True
                continue
            if record['phase'] == 'media':
                self.recovery.pop(link)

    # ------------------------------------------------------------------ 媒体
    def _media_candidates(self, tier, now=0.0):
        chosen = []
        for item in sorted(self.outbox.items.values(),
                           key=lambda i: i.created_mono, reverse=True):
            if item.dropped or item.expired:
                continue
            latest = self.outbox.latest_for_event(item.event.device_id, item.event.event_id)
            for job in item.media:
                if job.kind != tier:
                    continue
                if job.done:
                    continue
                # 旧版本默认不再补实时媒体；但保留的告警证据是例外，不能因为
                # 事件已经升级/解除就静默丢掉（解除只影响实时流，不影响证据）。
                if latest is not item and not (job.retain and not job.abandoned):
                    continue
                if now < job.paused_until:
                    continue
                chosen.append((item, job))
        return chosen

    def _run_media(self, now, tier, link, *, backfill=False, limit=2):
        if tier not in ('video', 'image') or link == 'lora':
            return []
        actions = []
        sent = 0
        for item, job in self._media_candidates(tier, now):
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
                seq = self._next_seq()
                resumed = job.paused
                frame = wire.encode_media(item.event, seq, job.media_seq,
                                          index, job.total_chunks, data,
                                          last=index == job.total_chunks - 1,
                                          backfill=(backfill or link in self.recovery_media
                                                    or resumed))
                try:
                    ok = self.transport.send(link, frame)
                except OSError:
                    ok = False
                if not ok:
                    self.monitor.observe_local_failure(link, now)
                    continue
                job.link = link
                job.started = job.started or now
                job.paused = False
                self.media_inflight[key] = dict(sent=now, bytes=len(frame), job=job,
                                                index=index, item=item, seq=seq,
                                                composite=key, link=link,
                                                state='pending', kind='media',
                                                event_key=item.event.key,
                                                version=item.event.version)
                self._remember(seq, self.media_inflight[key])
                self.monitor.media[link].backlog_bytes += len(frame)
                actions.append(dict(link=link, kind='media', result='sent', chunk=index,
                                    total=job.total_chunks, bytes=len(frame),
                                    event=item.event.key, version=item.event.version,
                                    resumed=resumed,
                                    backfill=(backfill or link in self.recovery_media
                                              or resumed), at=now))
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
            # ACK 的墙钟也要用包实际到达时刻，而不是当前 tick；否则跨重启
            # 的首次确认延迟会和端点 RTT 混在一起，产生 0.1 s 级偏差。
            arrival_wall_ns = (self.clock.wall_ns()
                               + int(round((now - self.clock.monotonic()) * 1e9)))
            seq = message['seq']
            record = self.recent.get(seq)
            if record is None or record.get('kind') != 'summary':
                return dict(result='unknown_ack', seq=seq, version=message['version'])
            if (record['event_key'] != (message['device_id'], message['event_id'])
                    or record['version'] != message['version'] or record['link'] != link):
                return dict(result='mismatched_ack', seq=seq, version=message['version'])
            state = record.get('state')
            if state in ('acked', 'late_acked'):
                return dict(result='duplicate_ack', seq=seq, version=message['version'])
            if state == 'superseded':
                # 另一条链路已确认该版本；这次 ACK 只补充“这一路也送达”，
                # 不重新打开重试。它仍是这次发送自己的样本，可以按实际
                # 往返时间更新该链路，但不能被算到别的新重试头上。
                if not self.outbox.ack(message['device_id'], message['event_id'],
                                       message['version'], link, now,
                                       at_wall_ns=arrival_wall_ns):
                    return dict(result='late_ack_storage_failed', seq=seq,
                                version=message['version'])
                age = now - record['sent']
                if age <= self.policy.link.late_window_s:
                    self.monitor.observe_ack(link, age, now)
                else:
                    self.monitor.observe_late_ack(link, now)
                record['state'] = 'late_acked'
                record['late_at'] = now
                self.log.append(dict(kind='late_ack', link=link, event=record['event_key'],
                                     version=message['version'], seq=seq, at=now))
                return dict(result='late_ack', seq=seq, version=message['version'])
            if state == 'timeout':
                # 超时只说明"没在 RTO 内回来"，不等于地面站没落库。迟到确认仍要
                # 结算事件，但不能拿它给下一次发送估 RTT。
                if not self.outbox.ack(message['device_id'], message['event_id'],
                                       message['version'], link, now,
                                       at_wall_ns=arrival_wall_ns):
                    return dict(result='late_ack_storage_failed', seq=seq,
                                version=message['version'])
                self.monitor.observe_late_ack(link, now)
                record['state'] = 'late_acked'
                record['late_at'] = now
                # 事件已经确认，旧 ACK 之后不应再让同版本的新重试去
                # 触发一次"假超时"（那会把刚恢复的链路又判成丢失）。
                self._supersede_others(record)
                self.log.append(dict(kind='late_ack', link=link, event=record['event_key'],
                                     version=message['version'], seq=seq, at=now))
                return dict(result='late_ack', seq=seq, version=message['version'])
            if state != 'pending' or seq not in self.inflight:
                return dict(result='unknown_ack', seq=seq, version=message['version'])
            if not self.outbox.ack(message['device_id'], message['event_id'],
                                   message['version'], link, now,
                                   at_wall_ns=arrival_wall_ns):
                return dict(result='ack_storage_failed', seq=seq, version=message['version'])
            self.inflight.pop(seq, None)
            self.inflight_index.pop(record['composite'], None)
            rtt = now - record['sent']
            record['state'] = 'acked'
            record['acked_at'] = now
            # 任一路确认即停止该版本重试；其余链路的在途副本只保留在
            # recent 里供迟到/重复 ACK 对账，不能继续倒计时制造假丢包。
            self._supersede_others(record)
            self.monitor.awaiting = max(0, self.monitor.awaiting - 1)
            self.monitor.observe_ack(link, rtt, now)
            self.log.append(dict(kind='ack', link=link, event=record['event_key'],
                                 version=message['version'], seq=seq, rtt=rtt, at=now,
                                 backfill=message['backfill']))
            return dict(result='acked', rtt=rtt, seq=seq, version=message['version'])
        if message['kind'] == 'media_ack':
            if not message['persisted']:
                return dict(result='not_persisted')
            seq = message['seq']
            record = self.recent.get(seq)
            if record is None or record.get('kind') != 'media':
                return dict(result='unknown_media_ack', seq=seq)
            if (record['event_key'] != (message['device_id'], message['event_id'])
                    or record['version'] != message['version']
                    or record['link'] != link
                    or record['job'].media_seq != message['media_seq']
                    or record['index'] != message['chunk_index']):
                return dict(result='mismatched_media_ack', seq=seq)
            state = record.get('state')
            if state in ('acked', 'late_acked'):
                return dict(result='duplicate_media_ack', seq=seq)
            if state == 'timeout':
                if not self.outbox.media_ack(message['device_id'], message['event_id'],
                                             message['version'], message['media_seq'],
                                             message['chunk_index'], now):
                    return dict(result='late_media_ack_storage_failed', seq=seq)
                record['state'] = 'late_acked'
                record['late_at'] = now
                self.log.append(dict(kind='late_media_ack', link=link,
                                     event=record['event_key'], version=message['version'],
                                     chunk=message['chunk_index'], seq=seq, at=now))
                return dict(result='late_media_ack', seq=seq)
            if state != 'pending' or record['composite'] not in self.media_inflight:
                return dict(result='unknown_media_ack', seq=seq)
            fresh_chunk = message['chunk_index'] not in record['job'].acked
            if not self.outbox.media_ack(message['device_id'], message['event_id'],
                                         message['version'], message['media_seq'],
                                         message['chunk_index'], now):
                return dict(result='media_ack_storage_failed', seq=seq)
            self.media_inflight.pop(record['composite'], None)
            rtt = now - record['sent']
            record['state'] = 'acked'
            record['acked_at'] = now
            record['job'].retry_count = 0
            record['job'].paused_until = 0.0
            self.media_attempts.pop(record['composite'], None)
            if fresh_chunk:
                self.monitor.media[link].note_ack(record['bytes'], rtt, now,
                                                  self.policy.media.throughput_alpha)
                self.monitor.media[link].backlog_bytes = max(
                    0, self.monitor.media[link].backlog_bytes - record['bytes'])
            self.log.append(dict(kind='media_ack', link=link, event=record['event_key'],
                                 version=message['version'], chunk=message['chunk_index'],
                                 seq=seq, at=now))
            return dict(result='media_acked', rtt=rtt, seq=seq)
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
                             link=(getattr(item, 'first_link', None)
                                   or (sorted(item.acked)[0] if item.acked else None)),
                             first_link=getattr(item, 'first_link', None),
                             confirmed_link=(sorted(item.acked)[0]
                                             if item.acked else None),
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
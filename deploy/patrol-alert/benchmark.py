#!/usr/bin/env python3
"""巡查告警融合通信 V1.2 基准：公平、可复现的纯模拟对比。

原则：
- 同一 seed 下，所有策略看到完全相同的故障轨迹、业务负载、发送预算和 ACK 观测；
- 固定优先级只根据"发过什么、有没有按时收到 ACK"决策，不读取 SimNetwork 的
  `up/bandwidth` 真值；
- 保留简化 V2 基线，并增加 vendor `Scheduler` 的真实 V2 基线；
- 统计键统一为 (device_id, event_id, version)，支持多设备并发。

只跑模拟。实测/回放由 `replay.py` 单独输出，不在这里伪造。
"""
from __future__ import annotations

import argparse
import json
import math
import os
import random
import statistics
import sys
import tempfile

from patrol_alert import wire
from patrol_alert.clock import SimClock
from patrol_alert.config import DEFAULTS, LINKS
from patrol_alert.event import AlertEvent
from patrol_alert.lora import LoraBudget
from patrol_alert.receiver import GroundReceiver
from patrol_alert.sender import AlertSender
from patrol_alert.simulate import SimNetwork
from patrol_alert.v2_adapter import V2, new_path

DEADLINE = DEFAULTS.link.alert_deadline_s
SUMMARY_BYTES = wire.SIZE_SUMMARY
VIDEO_BYTES = DEFAULTS.media.video_bytes
IMAGE_BYTES = DEFAULTS.media.image_bytes
CHUNK = DEFAULTS.media.chunk_bytes
ACTIVE = ('suspected', 'review', 'escalate')


def default_root():
    if os.name == 'nt' and os.path.isdir('D:\\'):
        return os.path.join('D:\\融合通信项目\\07-开发\\_runtime', 'benchmark-v11')
    return os.path.join(os.path.expanduser('~'), '.local', 'state', 'patrol-alert', 'benchmark-v11')


# --------------------------------------------------------------------- 场景
def _one(events):
    return [dict(at=at, device='bench-01', idx=1, state=state, media=media)
            for at, state, media in events]


BASE = dict(
    wifi=dict(up=True, bandwidth_bps=2_000_000, delay_s=0.025, jitter_s=0.005, loss=0.01),
    **{'4g': dict(up=True, bandwidth_bps=300_000, delay_s=0.08, jitter_s=0.02, loss=0.03)},
    lora=dict(up=True, bandwidth_bps=960, delay_s=0.18, jitter_s=0.02, loss=0.02),
)

SCENARIOS = {
    'stable': dict(
        title='稳定网络',
        duration=40.0,
        events=_one([(2, 'suspected', True), (10, 'review', True),
                     (20, 'review', False), (32, 'cleared', False)]),
        faults=[(0, BASE)],
    ),
    'random_jitter': dict(
        title='随机抖动与丢包',
        duration=48.0,
        events=_one([(2, 'suspected', True), (12, 'review', True),
                     (24, 'escalate', False), (40, 'cleared', False)]),
        faults=[(0, BASE)],
    ),
    'periodic_outage': dict(
        title='周期性断网（10 s 通 / 10 s 断）',
        duration=60.0,
        events=_one([(2, 'suspected', True), (12, 'review', True),
                     (28, 'escalate', False), (48, 'cleared', False)]),
        faults=[(0, BASE)],
    ),
    'burst_congestion': dict(
        title='突发拥塞（4G 周期性掉到 1.8 kbit/s）',
        duration=55.0,
        events=_one([(2, 'suspected', True), (10, 'review', True),
                     (24, 'review', False), (44, 'cleared', False)]),
        faults=[(0, BASE)],
    ),
    'one_way_failure': dict(
        title='单向链路故障（上行能发、ACK 回不来）',
        duration=50.0,
        events=_one([(2, 'suspected', True), (9, 'review', True),
                     (20, 'escalate', False), (40, 'cleared', False)]),
        faults=[(0, BASE)],
    ),
    'full_outage_recovery': dict(
        title='全断恢复（0–20 s 三路全断，随后仅网桥恢复）',
        duration=52.0,
        restore=20.0,
        events=_one([(2, 'suspected', True), (10, 'escalate', False),
                     (36, 'cleared', False)]),
        faults=[
            (0, dict(wifi=dict(up=False), **{'4g': dict(up=False)}, lora=dict(up=False))),
            (20, dict(wifi=dict(up=True, bandwidth_bps=2_000_000, delay_s=0.025,
                                jitter_s=0.005, loss=0.02))),
        ],
    ),
    'multi_device': dict(
        title='多设备、多事件并发',
        duration=52.0,
        events=[
            dict(at=2, device='bench-01', idx=1, state='suspected', media=True),
            dict(at=5, device='bench-02', idx=2, state='suspected', media=True),
            dict(at=9, device='bench-03', idx=3, state='suspected', media=False),
            dict(at=16, device='bench-01', idx=1, state='review', media=True),
            dict(at=21, device='bench-02', idx=2, state='review', media=False),
            dict(at=27, device='bench-03', idx=3, state='escalate', media=False),
            dict(at=35, device='bench-01', idx=1, state='cleared', media=False),
            dict(at=40, device='bench-02', idx=2, state='cleared', media=False),
        ],
        faults=[(0, BASE)],
    ),
}
SCENARIO_ORDER = tuple(SCENARIOS)


def apply_static_faults(net, scenario, now):
    for at, changes in scenario['faults']:
        if at <= now:
            for link, values in changes.items():
                net.configure(link, **values)


def apply_dynamic_faults(net, scenario, now, seed):
    """按 seed 生成的确定性地形；所有策略在同一 tick 看到同一组状态。"""
    name = None
    for candidate, value in SCENARIOS.items():
        if value is scenario:
            name = candidate
            break
    if name == 'random_jitter':
        rng = random.Random(seed * 100003 + int(now * 2))
        net.configure('wifi', delay_s=0.02 + rng.random() * 0.10,
                      jitter_s=rng.random() * 0.06, loss=rng.random() * 0.08)
        net.configure('4g', delay_s=0.08 + rng.random() * 0.25,
                      jitter_s=rng.random() * 0.08, loss=rng.random() * 0.18)
        net.configure('lora', loss=rng.random() * 0.06)
    elif name == 'periodic_outage':
        up = (now % 20.0) < 10.0
        net.configure('wifi', up=up)
    elif name == 'burst_congestion':
        busy = 15.0 <= (now % 25.0) < 19.0
        net.configure('4g', bandwidth_bps=1_800 if busy else 300_000,
                      delay_s=0.9 if busy else 0.08,
                      loss=0.15 if busy else 0.03)
    elif name == 'one_way_failure':
        net.configure('wifi', ack_up=not (10.0 <= now < 30.0))
        net.configure('4g', ack_up=not (20.0 <= now < 38.0))
    elif name == 'multi_device':
        net.configure('wifi', up=not (15.0 <= now < 22.0))


def full_outage_on_time_bound(scenario):
    """全断场景按期率上界：恢复前 2 s 内提交的事件物理上不可能按期。

    这是检测统计口径的护栏，不是算法结果。没有 restore 的场景返回 None。
    """
    restore = scenario.get('restore')
    events = scenario.get('events', [])
    if restore is None or not events:
        return None
    possible = sum(1 for event in events
                   if event['at'] + DEADLINE >= restore)
    return 100.0 * possible / len(events)


# --------------------------------------------------------------------- 基线
class BaselineSender:
    """固定优先级 / 简化 V2 / 真实 V2 的公平基线。

    fixed 只使用自己维护的 ACK 观测（fails/down_until），不读 net.profile；
    v2-simple 只复用 Path 的观测状态；
    v2-real 原样调用 vendor Scheduler，ACK 回显 seq 后 feedback。
    """

    def __init__(self, strategy, root, clock, net, policy=DEFAULTS, seed=0):
        self.strategy = strategy
        self.root = root
        self.clock = clock
        self.net = net
        self.policy = policy
        self.seed = seed
        self.items = {}
        self.inflight = {}
        self.sent_by_seq = {}
        self.seq = 0
        self.lora = LoraBudget(policy.lora)
        self.lora_frames = 0
        self.lora_bytes = 0
        self.log = []
        self.media = []
        self.fixed = {link: dict(fails=0, down_until=-1e9, last_ack=-1e9)
                      for link in LINKS}
        self.paths = {link: new_path(link, period_s=policy.link.period_s,
                                     ack_rto_s=policy.link.ack_rto_s,
                                     recover_ok=policy.link.recover_ok,
                                     hold_cycles=policy.link.hold_cycles)
                      for link in LINKS}
        self.path_seq = dict.fromkeys(LINKS, 0)
        self.scheduler = None
        self.sched_seq = 0
        if strategy == 'v2-real':
            v2p = V2.Policy(period=policy.link.period_s,
                            ack_timeout=policy.link.ack_rto_s,
                            recover=policy.link.recover_ok,
                            hold=policy.link.hold_cycles)
            self.scheduler = V2.Scheduler(f'bench-{id(self)}', links=LINKS, policy=v2p)

    # ------------------------------------------------------------------ 入队
    def submit(self, event):
        key = event.key + (event.version,)
        self.items[key] = dict(event=event, created=self.clock.monotonic(),
                               next_due=self.clock.monotonic(), acked=None,
                               link=None, first_link=None, attempts=0)
        if event.media_ref:
            self.media.append(dict(kind='image', event=event, cursor=0,
                                   total=max(1, -(-IMAGE_BYTES // CHUNK['wifi']))))
            self.media.append(dict(kind='video', event=event, cursor=0,
                                   total=max(1, -(-VIDEO_BYTES // CHUNK['wifi']))))
            del self.media[:-12]

    def _latest(self):
        newest = {}
        for key, item in self.items.items():
            event = item['event']
            if event.key not in newest or event.version > newest[event.key]['event'].version:
                newest[event.key] = item
        return newest

    # ------------------------------------------------------------------ 观测
    def _fixed_fail(self, link, now):
        info = self.fixed[link]
        info['fails'] += 1
        if info['fails'] >= 2:
            info['down_until'] = now + max(4.0, self.policy.link.hold_cycles
                                           * self.policy.link.period_s)

    def _fixed_ok(self, link, now):
        info = self.fixed[link]
        info['fails'] = 0
        info['down_until'] = -1e9
        info['last_ack'] = now

    def _choose(self, item, now):
        if self.strategy == 'fixed':
            for link in LINKS:
                if self.fixed[link]['down_until'] <= now:
                    return [link]
            return [LINKS[0]]
        if self.strategy == 'v2-simple':
            ranked = sorted(LINKS, key=lambda l: (self.paths[l].tier(), LINKS.index(l)))
            return [ranked[0]]
        self.sched_seq += 1
        decision = self.scheduler.choose(self.sched_seq, now)
        return list(decision['links'])

    def _observe_failure(self, link, now):
        if self.strategy == 'fixed':
            self._fixed_fail(link, now)
        elif self.strategy == 'v2-simple':
            self.path_seq[link] += 1
            self.paths[link].observe(self.path_seq[link], 'lost', None, now)

    def _observe_local(self, link, now):
        if self.strategy == 'fixed':
            self._fixed_fail(link, now)
        elif self.strategy == 'v2-simple':
            self.path_seq[link] += 1
            self.paths[link].observe(self.path_seq[link], 'local', None, now)

    # ------------------------------------------------------------------ 发送
    def tick(self, now):
        actions = []
        for (key, link), rec in list(self.inflight.items()):
            if now - rec['sent'] <= self.policy.link.ack_rto_s:
                continue
            del self.inflight[(key, link)]
            item = self.items[key]
            item['next_due'] = now + max(0.5, self.policy.link.period_s)
            self._observe_failure(link, now)
            if self.strategy == 'v2-real':
                self.scheduler.feedback(self.scheduler.run, rec['seq'], link, now,
                                        failed=True)
            actions.append(dict(kind='summary', link=link, result='timeout',
                                version=item['event'].version, at=now))
        for item in self._latest().values():
            if item['acked'] is not None or now < item['next_due']:
                continue
            links = self._choose(item, now)
            if links and item['first_link'] is None:
                item['first_link'] = links[0]
            sent_any = False
            for link in links:
                if link == 'lora':
                    ok_budget, _ = self.lora.can_send(now, SUMMARY_BYTES)
                    if not ok_budget:
                        if self.strategy == 'v2-real':
                            self.scheduler.feedback(self.scheduler.run, self.sched_seq,
                                                    link, now, failed=True)
                        continue
                self.seq += 1
                seq = self.sched_seq if self.strategy == 'v2-real' else self.seq
                frame = wire.encode_summary(item['event'], seq, backfill=False)
                ok = self.net.send(link, frame)
                if not ok:
                    self._observe_local(link, now)
                    if self.strategy == 'v2-real':
                        self.scheduler.feedback(self.scheduler.run, seq, link, now,
                                                failed=True)
                    continue
                rec = dict(key=item['event'].key + (item['event'].version,),
                           event=item['event'], link=link, seq=seq, sent=now,
                           bytes=len(frame))
                self.inflight[(rec['key'], link)] = rec
                self.sent_by_seq[(seq, link)] = rec
                item['attempts'] += 1
                item['link'] = link
                sent_any = True
                if link == 'lora':
                    self.lora.note(now, len(frame))
                    self.lora_frames += 1
                    self.lora_bytes += len(frame)
                actions.append(dict(kind='summary', link=link, result='sent',
                                    version=item['event'].version, bytes=len(frame), at=now))
            if sent_any:
                item['next_due'] = now + max(0.5, self.policy.link.period_s)
            else:
                item['next_due'] = now + 0.5
        actions.extend(self._tick_media(now))
        return actions

    def _media_link(self):
        if self.strategy == 'fixed':
            for link in ('wifi', '4g'):
                if self.fixed[link]['down_until'] <= self.clock.monotonic():
                    return link
            return None
        if self.strategy == 'v2-simple':
            ranked = sorted(('wifi', '4g'), key=lambda l: (self.paths[l].tier(),
                                                           LINKS.index(l)))
            return ranked[0]
        ranked = sorted(('wifi', '4g'), key=lambda l: self.scheduler.paths[l].rank())
        return ranked[0]

    def _tick_media(self, now):
        actions = []
        limit = 2
        for job in list(self.media):
            if limit <= 0:
                break
            event = job['event']
            if job['cursor'] >= job['total']:
                self.media.remove(job)
                continue
            link = self._media_link()
            if link is None:
                break
            size = min(CHUNK[link], (IMAGE_BYTES if job['kind'] == 'image' else VIDEO_BYTES)
                       - job['cursor'] * CHUNK['wifi'])
            index = job['cursor']
            data = bytes((i * 31 + index) & 0xFF for i in range(size))
            seq = self.seq + 1
            self.seq = seq
            frame = wire.encode_media(event, seq, 1 if job['kind'] == 'image' else 2,
                                      index, job['total'], data,
                                      last=index == job['total'] - 1)
            if not self.net.send(link, frame):
                self._observe_local(link, now)
                continue
            job['cursor'] += 1
            actions.append(dict(kind='media', link=link, result='sent',
                                version=event.version, bytes=len(frame), at=now))
            limit -= 1
        return actions

    # ------------------------------------------------------------------ ACK
    def on_packet(self, link, data, now):
        message = wire.decode(data)
        if not message or message['kind'] != 'ack' or not message['persisted']:
            return
        seq = message['seq']
        rec = self.sent_by_seq.get((seq, link))
        if rec is None or rec.get('acked'):
            return
        key = rec['key']
        item = self.items.get(key)
        if item is None:
            return
        age = now - rec['sent']
        rec['acked'] = True
        if self.strategy == 'fixed':
            self._fixed_ok(link, now)
        elif self.strategy == 'v2-simple':
            self.path_seq[link] += 1
            self.paths[link].observe(self.path_seq[link],
                                     'ok' if age <= self.policy.link.alert_deadline_s else 'late',
                                     age, now)
        else:
            self.scheduler.feedback(self.scheduler.run, seq, link, now,
                                    timely=age <= self.policy.link.alert_deadline_s)
        if item['acked'] is not None:
            return
        item['acked'] = now
        item['confirmed_link'] = link
        # 端到端确认延迟必须从事件产生算起；age 只是这次重发的 RTT，
        # 仅用于链路估计，不能当作“按期率”的延迟。
        item['last_rtt_s'] = age
        item['latency_s'] = round(now - item['created'], 4)
        for (other_key, other_link), other in list(self.inflight.items()):
            if other_key == key:
                del self.inflight[(other_key, other_link)]
        self.log.append(dict(kind='ack', link=link, version=message['version'], at=now))

    def confirmations(self):
        rows = []
        for item in sorted(self.items.values(),
                           key=lambda i: (i['event'].device_id, i['event'].event_id,
                                          i['event'].version)):
            event = item['event']
            rows.append(dict(device_id=event.device_id, event_id=event.event_id,
                             version=event.version, state=event.state,
                             confirmed=item['acked'] is not None,
                             latency_s=item.get('latency_s'),
                             link=item.get('first_link') or item.get('confirmed_link'),
                             confirmed_link=item.get('confirmed_link'),
                             first_link=item.get('first_link')))
        return rows

    def close(self):
        pass


# --------------------------------------------------------------------- 运行
class Run:
    def __init__(self, strategy, scenario_name, scenario, seed, root, policy=DEFAULTS):
        self.strategy = strategy
        self.scenario_name = scenario_name
        self.scenario = scenario
        self.seed = seed
        self.root = root
        self.policy = policy
        self.clock = SimClock()
        self.net = SimNetwork(self.clock, seed=seed)
        self.receiver = GroundReceiver(os.path.join(root, 'ground'), policy, fsync=False,
                                       store_media=False)
        if strategy in ('fusion', 'fusion-fixed', 'fusion-v2'):
            routing = {'fusion': 'fusion', 'fusion-fixed': 'fixed',
                       'fusion-v2': 'v2'}[strategy]
            self.sender = AlertSender(os.path.join(root, 'vehicle'), self.clock, self.net,
                                      policy, fsync=False, routing=routing)
        else:
            self.sender = BaselineSender(strategy, os.path.join(root, 'vehicle'),
                                         self.clock, self.net, policy, seed=seed)
        self.versions = {}
        self.event_ids = {}
        self.submitted = []

    def _event_id(self, device, idx):
        key = (device, idx)
        if key not in self.event_ids:
            self.event_ids[key] = 0xB0B0000000000000 | (idx & 0xFFFF)
        return self.event_ids[key]

    def submit(self, spec):
        key = (spec['device'], spec['idx'])
        self.versions[key] = self.versions.get(key, 0) + 1
        event = AlertEvent(device_id=spec['device'], event_id=self._event_id(*key),
                           version=self.versions[key], state=spec['state'],
                           sampled_at_ns=self.clock.wall_ns(), location_valid=True,
                           lat=36.0, lon=120.0, bearing_deg=90.0, smoke_pct=60,
                           temp_c=35, confidence_pct=70,
                           media_ref='synthetic/clip.bin' if spec['media'] else None)
        self.sender.submit(event)
        self.submitted.append(dict(device_id=event.device_id, event_id=event.event_id,
                                   version=event.version, state=event.state,
                                   media=spec['media'], at=self.clock.monotonic()))

    def pump(self):
        now = self.clock.monotonic()
        for packet in self.net.poll(now):
            if packet['direction'] == 'up':
                answer = self.receiver.receive(packet['link'], packet['data'], packet['at'])
                if answer:
                    self.net.send_back(packet['link'], answer)
            else:
                self.sender.on_packet(packet['link'], packet['data'], packet['at'])

    def run(self):
        pending = sorted(self.scenario['events'], key=lambda e: e['at'])
        step = 0.1
        end = self.scenario['duration']
        while self.clock.monotonic() < end - 1e-9:
            now = self.clock.monotonic()
            apply_static_faults(self.net, self.scenario, now)
            apply_dynamic_faults(self.net, self.scenario, now, self.seed)
            while pending and pending[0]['at'] <= now:
                self.submit(pending.pop(0))
            self.sender.tick(now)
            self.pump()
            self.clock.advance(step)
        self.pump()
        return self.collect()

    def collect(self):
        duration = self.clock.monotonic()
        rows = self.sender.confirmations()
        samples = len(self.submitted)
        confirmed_rows = [row for row in rows if row['confirmed']]
        for row in confirmed_rows:
            if not row.get('link'):
                row['link'] = (row.get('acked_links') or [None])[0]
        latencies = sorted(row['latency_s'] for row in confirmed_rows
                           if row['latency_s'] is not None)
        confirmed = len(confirmed_rows)
        on_time = sum(1 for value in latencies if value <= DEADLINE)
        bound = full_outage_on_time_bound(self.scenario)
        actual_on_time_rate = 100.0 * on_time / samples if samples else 0.0
        if bound is not None and actual_on_time_rate > bound + 1e-6:
            raise AssertionError(
                f'{self.strategy}/{self.scenario_name}: 按期率 {actual_on_time_rate:.1f}% '
                f'超过全断理论上界 {bound:.1f}%，检查延迟统计口径')
        by_event = {}
        for row in rows:
            if not row.get('link'):
                continue
            by_event.setdefault((row['device_id'], row['event_id']), []).append(row)
        switches = 0
        for pairs in by_event.values():
            links = [row['link'] for row in sorted(pairs, key=lambda r: r['version'])]
            switches += sum(1 for a, b in zip(links, links[1:]) if a and b and a != b)
        net = self.net.stats()
        media_bytes = self.receiver.stats['media_bytes']
        total_up = sum(net['bytes_up'].values())
        redundant = max(0, total_up - SUMMARY_BYTES * confirmed - media_bytes)
        lora_bytes = net['bytes_up'].get('lora', 0)
        if hasattr(self.sender, 'lora_frames'):
            lora_frames = self.sender.lora_frames
        else:
            lora_frames = self.sender.lora.usage(duration)['frames']
        airtime = (lora_bytes + self.policy.lora.ack_bytes * lora_frames) \
            * self.policy.lora.bits_per_byte / self.policy.lora.baud \
            + lora_frames * self.policy.lora.fixed_overhead_s
        recovery = None
        restore = self.scenario.get('restore')
        if restore is not None:
            before = [row for row in rows if self._created_at(row) <= restore]
            if before and all(row['confirmed'] for row in before):
                recovery = max(0.0, max(self._created_at(row) + row['latency_s']
                                       for row in before) - restore)
        return dict(samples=samples, confirmed=confirmed, on_time=on_time,
                    on_time_upper_bound=bound,
                    latencies=latencies, unconfirmed=samples - confirmed,
                    switches=switches, redundant_bytes=redundant,
                    lora_bytes=lora_bytes, lora_frames=lora_frames,
                    lora_occupancy_pct=100 * airtime / duration if duration else 0.0,
                    recovery_s=recovery, duration=duration, media_bytes=media_bytes,
                    final_rate=100 * confirmed / samples if samples else 0.0)

    def _created_at(self, row):
        for item in self.submitted:
            if (item['device_id'], item['event_id'], item['version']) == (
                    row['device_id'], row['event_id'], row['version']):
                return item['at']
        return 0.0

    def close(self):
        if hasattr(self.sender, 'close'):
            self.sender.close()
        self.receiver.close()


def percentile(values, q):
    if not values:
        return None
    ordered = sorted(values)
    index = max(0, min(len(ordered) - 1, math.ceil(q / 100 * len(ordered)) - 1))
    return ordered[index]


def summarize(strategy, scenario_name, runs):
    latencies = [x for run in runs for x in run['latencies']]
    samples = sum(run['samples'] for run in runs)
    on_time = sum(run['on_time'] for run in runs)
    confirmed = sum(run['confirmed'] for run in runs)
    unconfirmed = sum(run['unconfirmed'] for run in runs)
    recoveries = [run['recovery_s'] for run in runs if run['recovery_s'] is not None]
    bounds = [run['on_time_upper_bound'] for run in runs
              if run.get('on_time_upper_bound') is not None]
    return dict(
        strategy=strategy, scenario=scenario_name, runs=len(runs), samples=samples,
        on_time_rate=100 * on_time / samples if samples else 0.0,
        on_time_upper_bound=(statistics.mean(bounds) if bounds else None),
        final_rate=100 * confirmed / samples if samples else 0.0,
        p50=percentile(latencies, 50), p95=percentile(latencies, 95),
        p99=percentile(latencies, 99), confirmed=confirmed, unconfirmed=unconfirmed,
        switches=sum(run['switches'] for run in runs) / len(runs),
        redundant_bytes=sum(run['redundant_bytes'] for run in runs) / len(runs),
        lora_occupancy_pct=statistics.mean(run['lora_occupancy_pct'] for run in runs),
        recovery_s=statistics.median(recoveries) if recoveries else None,
        recovery_max=max(recoveries) if recoveries else None)


def fmt(value, digits=2):
    return '—' if value is None else f'{value:.{digits}f}'


def table(rows):
    print(f'{"场景":<22}{"策略":<13}{"样本":>6}{"按期%":>7}{"送达%":>7}'
          f'{"P50":>7}{"P95":>7}{"P99":>7}{"未确认":>6}{"冗余KB":>8}'
          f'{"切换":>6}{"LoRa%":>7}{"恢复s":>7}')
    for row in rows:
        print(f'{row["scenario"]:<22}{row["strategy"]:<13}{row["samples"]:>6}'
              f'{row["on_time_rate"]:>6.1f}%{row["final_rate"]:>6.1f}%'
              f'{fmt(row["p50"]):>7}{fmt(row["p95"]):>7}{fmt(row["p99"]):>7}'
              f'{row["unconfirmed"]:>6}{row["redundant_bytes"] / 1024:>8.1f}'
              f'{row["switches"]:>6.2f}{row["lora_occupancy_pct"]:>6.2f}%'
              f'{fmt(row["recovery_s"]):>7}')


def main(argv=None):
    parser = argparse.ArgumentParser(description='巡查告警融合通信 V1.2 公平基准')
    parser.add_argument('--seeds', type=int, default=30)
    parser.add_argument('--scenarios', default=','.join(SCENARIO_ORDER))
    parser.add_argument('--strategies',
                        default='fixed,v2-simple,v2-real,fusion,fusion-fixed,fusion-v2')
    parser.add_argument('--root', default=default_root())
    parser.add_argument('--json', default=None)
    args = parser.parse_args(argv)
    root = os.path.abspath(args.root)
    os.makedirs(root, exist_ok=True)
    scenarios = [name for name in args.scenarios.split(',') if name]
    strategies = [name for name in args.strategies.split(',') if name]
    for name in scenarios:
        if name not in SCENARIOS:
            parser.error(f'未知场景 {name}')
    for name in strategies:
        if name not in ('fixed', 'v2-simple', 'v2-real', 'fusion',
                        'fusion-fixed', 'fusion-v2'):
            parser.error(f'未知策略 {name}')

    results = []
    for scenario_name in scenarios:
        scenario = SCENARIOS[scenario_name]
        for strategy in strategies:
            runs = []
            for seed in range(args.seeds):
                run_root = tempfile.mkdtemp(prefix=f'{scenario_name}-{strategy}-{seed}-',
                                            dir=root)
                run = Run(strategy, scenario_name, scenario, 20261214 + seed,
                          run_root)
                try:
                    runs.append(run.run())
                finally:
                    run.close()
            results.append(summarize(strategy, scenario_name, runs))

    print(f'巡查告警融合通信 V1.2 基准（纯模拟，{args.seeds} seeds/场景）')
    print('公平性：同一 seed 下故障轨迹/业务负载/发送预算/ACK 观测相同；'
          'fixed 只看自己的 ACK 历史，不读仿真通断真值。')
    print('消融：fusion-fixed/fusion-v2 与 fusion 共用队列、重传、恢复补传，'
          '仅替换摘要选路；用于区分持久化补传与调度算法的贡献。')
    table(results)
    print('\n注：按期率=首次持久化确认≤2 s 的样本/全部提交样本；送达率=最终确认/全部提交；'
          'P50/P95/P99 仅统计已确认样本；恢复=恢复时刻到恢复前全部版本确认的中位时间。')
    print('全断场景按期率受理论恢复时刻约束（Run.collect 内校验上界）；'
          '切换=同一事件相邻版本实际首个调度链路的变化次数。')
    print('V2-real 使用 vendor Scheduler 默认 1 s 周期；V2-simple 保留简化选路；'
          '两者都通过 ACK 回显 seq 关联。所有数据均为模拟，不含实测。')

    if args.json:
        with open(args.json, 'w', encoding='utf-8') as stream:
            json.dump(dict(seeds=args.seeds, scenarios=scenarios, strategies=strategies,
                           results=results), stream, ensure_ascii=False, indent=2)
        print(f'JSON 已写入 {args.json}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
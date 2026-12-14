#!/usr/bin/env python3
"""固定种子、相同故障轨迹下对比三种策略。

策略：
  fixed  固定优先级：网桥 > 4G > LoRa，单路发送，不做冗余；媒体尽力发。
  v2     原 v2 短包策略：复用 v2 的 Path 状态机选"最好的一条"链路，单路发送。
  fusion 本方案：摘要多路冗余、LoRa 预算、媒体降级、断链恢复补传。

只跑模拟。实测与回放列在报告里保留，但没有可用数据时标"未知"，不编造。
用法：
    python benchmark.py
    python benchmark.py --seeds 5 --json D:\\tmp\\bench.json
"""
from __future__ import annotations

import argparse
import json
import math
import os
import statistics
import sys
import tempfile

from patrol_alert import wire
from patrol_alert.clock import SimClock
from patrol_alert.config import DEFAULTS, LINKS
from patrol_alert.event import AlertEvent
from patrol_alert.receiver import GroundReceiver
from patrol_alert.sender import AlertSender
from patrol_alert.simulate import SimNetwork
from patrol_alert.v2_adapter import new_path

DEADLINE = DEFAULTS.link.alert_deadline_s
SUMMARY_BYTES = wire.SIZE_SUMMARY
VIDEO_BYTES = DEFAULTS.media.video_bytes
IMAGE_BYTES = DEFAULTS.media.image_bytes
CHUNK = DEFAULTS.media.chunk_bytes


def default_root():
    if os.name == 'nt' and os.path.isdir('D:\\'):
        return os.path.join('D:\\融合通信项目\\07-开发\\_runtime', 'benchmark')
    return os.path.join(os.path.expanduser('~'), '.local', 'state', 'patrol-alert', 'benchmark')


# --------------------------------------------------------------------- 场景
SCENARIOS = {
    'mixed': dict(
        title='混合故障（网桥断→4G拥塞→仅LoRa→全断→恢复）',
        duration=78.0,
        restore=46.0,
        events=[(2, 'suspected', True), (10, 'review', True), (20, 'review', False),
                (30, 'review', False), (42, 'escalate', False), (62, 'cleared', False)],
        faults=[
            (0, dict(wifi=dict(up=True, bandwidth_bps=2_000_000, delay_s=0.025, loss=0.01),
                     **{'4g': dict(up=True, bandwidth_bps=300_000, delay_s=0.08, loss=0.03)},
                     lora=dict(up=True, bandwidth_bps=960, delay_s=0.18, loss=0.02))),
            (8, dict(wifi=dict(up=False))),
            (18, dict(**{'4g': dict(bandwidth_bps=1_800, delay_s=0.9, loss=0.10)})),
            (28, dict(**{'4g': dict(up=False)})),
            (34, dict(lora=dict(loss=1.0))),
            (38, dict(lora=dict(up=False))),
            (46, dict(wifi=dict(up=True, bandwidth_bps=2_000_000, loss=0.01),
                      **{'4g': dict(up=False)}, lora=dict(up=False, loss=0.0))),
        ],
    ),
    'full_outage': dict(
        title='全断单列（开局三路全断，20 s 后仅网桥恢复）',
        duration=50.0,
        restore=20.0,
        events=[(2, 'suspected', True), (10, 'escalate', False), (36, 'cleared', False)],
        faults=[
            (0, dict(wifi=dict(up=False), **{'4g': dict(up=False)}, lora=dict(up=False))),
            (20, dict(wifi=dict(up=True, bandwidth_bps=2_000_000, loss=0.02))),
        ],
    ),
}


def apply_faults(net, scenario, now):
    for at, changes in scenario['faults']:
        if at <= now:
            for link, values in changes.items():
                net.configure(link, **values)


# --------------------------------------------------------------------- 基线
class BaselineSender:
    """固定优先级 / v2 短包的简化发送端，只保留与指标相关的行为。"""

    def __init__(self, strategy, root, clock, net, policy=DEFAULTS):
        self.strategy = strategy
        self.root = root
        self.clock = clock
        self.net = net
        self.policy = policy
        self.items = {}
        self.inflight = {}
        self.media_queue = []
        self.media_cursor = {}
        self.media_sent = 0
        self.log = []
        self.paths = {name: new_path(name, period_s=policy.link.period_s,
                                     ack_rto_s=policy.link.ack_rto_s,
                                     recover_ok=policy.link.recover_ok,
                                     hold_cycles=policy.link.hold_cycles)
                      for name in LINKS}
        self.seq = dict.fromkeys(LINKS, 0)
        self.seed = 1

    def submit(self, event):
        self.items[(event.device_id, event.event_id, event.version)] = dict(
            event=event, created=self.clock.monotonic(), next_due=self.clock.monotonic(),
            acked=None, link=None, attempts=0)
        if event.media_ref:
            self.media_queue.extend([('image', event), ('video', event)])

    def _latest(self):
        newest = {}
        for key, item in self.items.items():
            event = item['event']
            if event.key not in newest or event.version > newest[event.key]['event'].version:
                newest[event.key] = item
        return newest

    def _choose(self, item):
        event = item['event']
        if self.strategy == 'fixed':
            for link in LINKS:
                if self.net.profile(link).up:
                    return link
            return LINKS[0]
        # v2：按 tier 选最好的一条，tier 相同按固定顺序。
        candidates = sorted(LINKS, key=lambda name: (self.paths[name].tier(), LINKS.index(name)))
        return candidates[0]

    def tick(self, now):
        actions = []
        for key, item in list(self.inflight.items()):
            if now - item['sent'] < self.policy.link.ack_rto_s:
                continue
            link = item['link']
            self.paths[link].observe(self.seq[link], 'lost', None, now)
            del self.inflight[key]
            item['next_due'] = now + 1.0
            actions.append(dict(kind='summary', link=link, result='timeout',
                                version=item['event'].version, at=now))
        for item in self._latest().values():
            if item['acked'] is not None or now < item['next_due']:
                continue
            link = self._choose(item)
            frame = wire.encode_summary(item['event'], 1, backfill=False)
            ok = self.net.send(link, frame)
            item['attempts'] += 1
            if not ok:
                item['next_due'] = now + 1.0
                continue
            item['sent'] = now
            item['link'] = link
            self.inflight[item['event'].key] = item
            item['next_due'] = now + self.policy.link.ack_rto_s
            actions.append(dict(kind='summary', link=link, result='sent',
                                version=item['event'].version, bytes=len(frame), at=now))
        actions.extend(self._tick_media(now))
        return actions

    def _tick_media(self, now):
        actions = []
        if len(self.media_queue) > 12:
            del self.media_queue[12:]
        for kind, event in list(self.media_queue):
            key = (event.key, event.version, kind)
            total = VIDEO_BYTES if kind == 'video' else IMAGE_BYTES
            index = self.media_cursor.get(key, 0)
            total_chunks = max(1, -(-total // CHUNK['wifi']))
            if index >= total_chunks:
                self.media_queue.remove((kind, event))
                continue
            link = 'wifi' if self.net.profile('wifi').up else ('4g' if self.net.profile('4g').up else None)
            if link is None:
                continue
            size = CHUNK[link]
            data = bytes((i * 31 + index) & 0xFF for i in range(min(size, total - index * size)))
            frame = wire.encode_media(event, 1, 1 if kind == 'image' else 2, index,
                                      total_chunks, data, last=index == total_chunks - 1)
            self.net.send(link, frame)
            self.media_cursor[key] = index + 1
            self.media_sent += len(frame)
            actions.append(dict(kind='media', link=link, result='sent',
                                version=event.version, bytes=len(frame), at=now))
        return actions

    def on_packet(self, link, data, now):
        message = wire.decode(data)
        if not message or message['kind'] != 'ack' or not message['persisted']:
            return
        key = (message['device_id'], message['event_id'], message['version'])
        item = self.items.get(key)
        if item is None or item['acked'] is not None:
            return
        item['acked'] = now
        item['confirmed_link'] = link
        self.inflight.pop(item['event'].key, None)
        self.seq[link] += 1
        self.paths[link].observe(self.seq[link], 'ok', now - item['sent'], now)
        self.log.append(dict(kind='ack', link=link, version=message['version'],
                             rtt=now - item['sent'], at=now))

    def confirmations(self):
        return [dict(version=item['event'].version, confirmed=item['acked'] is not None,
                     latency_s=None if item['acked'] is None else round(item['acked'] - item['created'], 4),
                     link=item.get('confirmed_link'))
                for item in sorted(self.items.values(), key=lambda i: i['event'].version)]


# --------------------------------------------------------------------- 运行
class Run:
    def __init__(self, strategy, scenario, seed, root, policy=DEFAULTS):
        self.strategy = strategy
        self.scenario = scenario
        self.seed = seed
        self.root = root
        self.policy = policy
        self.clock = SimClock()
        self.net = SimNetwork(self.clock, seed=seed)
        self.receiver = GroundReceiver(os.path.join(root, 'ground'), policy, fsync=False)
        if strategy == 'fusion':
            self.sender = AlertSender(os.path.join(root, 'vehicle'), self.clock, self.net,
                                      policy, fsync=False)
        else:
            self.sender = BaselineSender(strategy, os.path.join(root, 'vehicle'),
                                         self.clock, self.net, policy)
        self.version = 0
        self.event_id = 0xB0B0000000000001
        self.submitted = []
        self.confirmations = []

    def pump(self):
        now = self.clock.monotonic()
        for packet in self.net.poll(now):
            if packet['direction'] == 'up':
                answer = self.receiver.receive(packet['link'], packet['data'], packet['at'])
                if answer:
                    self.net.send_back(packet['link'], answer)
            else:
                self.sender.on_packet(packet['link'], packet['data'], packet['at'])

    def submit(self, state, media):
        self.version += 1
        event = AlertEvent(device_id='bench-01', event_id=self.event_id,
                           version=self.version, state=state,
                           sampled_at_ns=self.clock.wall_ns(), location_valid=True,
                           lat=36.0, lon=120.0, bearing_deg=90.0, smoke_pct=60,
                           temp_c=35, confidence_pct=70,
                           media_ref='synthetic/clip.bin' if media else None)
        self.sender.submit(event)
        self.submitted.append(dict(version=event.version, state=state, media=media, at=self.clock.monotonic()))

    def run(self):
        scenario = self.scenario
        pending = list(scenario['events'])
        step = 0.05
        end = scenario['duration']
        while self.clock.monotonic() < end - 1e-9:
            now = self.clock.monotonic()
            apply_faults(self.net, scenario, now)
            while pending and pending[0][0] <= now:
                _, state, media = pending.pop(0)
                self.submit(state, media)
            self.sender.tick(now)
            self.pump()
            self.clock.advance(step)
        self.pump()
        self.confirmations = self.sender.confirmations()
        return self.collect()

    def collect(self):
        duration = self.clock.monotonic()
        rows = self.confirmations
        latencies = [row['latency_s'] for row in rows if row['confirmed']]
        confirmed = sum(1 for row in rows if row['confirmed'])
        # 首次确认链路：按版本顺序取第一条 ACK。
        ack_link = {}
        for entry in getattr(self.sender, 'log', []):
            if entry.get('kind') == 'ack' and entry['version'] not in ack_link:
                ack_link[entry['version']] = entry['link']
        ordered = sorted(rows, key=lambda r: r['version'])
        links = [ack_link.get(row['version']) for row in ordered if row['confirmed']]
        switches = sum(1 for a, b in zip(links, links[1:]) if a and b and a != b)
        media_bytes = self.receiver.stats['media_bytes']
        net = self.net.stats()
        redundant = sum(net['bytes_up'].values()) - SUMMARY_BYTES * confirmed - media_bytes
        if self.strategy == 'fusion':
            usage = self.sender.lora.usage(duration)
            lora_bytes, lora_frames = usage['bytes'], usage['frames']
        else:
            lora_bytes = net['bytes_up'].get('lora', 0)
            lora_frames = lora_bytes // max(1, SUMMARY_BYTES)
        airtime = lora_bytes * self.policy.lora.bits_per_byte / self.policy.lora.baud \
            + lora_frames * self.policy.lora.fixed_overhead_s
        restore = self.scenario.get('restore')
        clear = None
        if restore is not None and rows and all(row['confirmed'] for row in rows):
            ack_at = [item['at'] + row['latency_s']
                      for item, row in zip(sorted(self.submitted, key=lambda i: i['version']), ordered)]
            clear = max(0.0, max(ack_at) - restore)
        return dict(samples=len(rows), confirmed=confirmed,
                    on_time=sum(1 for x in latencies if x <= DEADLINE),
                    latencies=sorted(latencies), unconfirmed=len(rows) - confirmed,
                    switches=switches, redundant_bytes=max(0, redundant),
                    lora_bytes=lora_bytes, lora_frames=lora_frames,
                    lora_occupancy_pct=100 * airtime / duration if duration else 0.0,
                    clear_s=clear, duration=duration,
                    media_bytes=media_bytes)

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
    unconfirmed = sum(run['unconfirmed'] for run in runs)
    switches = sum(run['switches'] for run in runs) / len(runs)
    redundant = sum(run['redundant_bytes'] for run in runs) / len(runs)
    occupancy = statistics.mean(run['lora_occupancy_pct'] for run in runs)
    clears = [run['clear_s'] for run in runs if run['clear_s'] is not None]
    return dict(strategy=strategy, scenario=scenario_name, runs=len(runs), samples=samples,
                on_time_rate=100 * on_time / samples if samples else 0.0,
                p50=percentile(latencies, 50), p95=percentile(latencies, 95),
                p99=percentile(latencies, 99), confirmed=len(latencies),
                unconfirmed=unconfirmed, switches=switches, redundant_bytes=redundant,
                lora_occupancy_pct=occupancy,
                clear_s=statistics.median(clears) if clears else None,
                clear_max=max(clears) if clears else None)


def fmt(value, digits=2):
    return '—' if value is None else f'{value:.{digits}f}'


def table(rows, title):
    print(f'\n{title}')
    print(f'{"策略":<12}{"样本":>6}{"按期率":>9}{"P50":>8}{"P95":>8}{"P99":>8}'
          f'{"未确认":>7}{"切换/次":>8}{"冗余KB":>9}{"LoRa占用":>9}{"恢复清空":>9}')
    for row in rows:
        print(f'{row["strategy"]:<12}{row["samples"]:>6}{row["on_time_rate"]:>8.1f}%'
              f'{fmt(row["p50"]):>8}{fmt(row["p95"]):>8}{fmt(row["p99"]):>8}'
              f'{row["unconfirmed"]:>7}{row["switches"]:>8.2f}'
              f'{row["redundant_bytes"] / 1024:>9.1f}{row["lora_occupancy_pct"]:>8.2f}%'
              f'{fmt(row["clear_s"]):>9}')


def main(argv=None):
    parser = argparse.ArgumentParser(description='巡查告警融合通信 V1 基准对比')
    parser.add_argument('--seeds', type=int, default=5)
    parser.add_argument('--root', default=default_root())
    parser.add_argument('--json', default=None)
    args = parser.parse_args(argv)
    root = os.path.abspath(args.root)
    os.makedirs(root, exist_ok=True)

    results = []
    for scenario_name in ('mixed', 'full_outage'):
        scenario = SCENARIOS[scenario_name]
        for strategy in ('fixed', 'v2', 'fusion'):
            runs = []
            for seed in range(args.seeds):
                run_root = tempfile.mkdtemp(prefix=f'{scenario_name}-{strategy}-{seed}-', dir=root)
                run = Run(strategy, scenario, 20261214 + seed, run_root)
                try:
                    runs.append(run.run())
                finally:
                    run.close()
            results.append(summarize(strategy, scenario_name, runs))

    print('巡查告警融合通信 V1 基准（模拟，固定种子 20261214 起）')
    print('说明：固定优先级使用仿真链路通断选路，不依赖 ACK，结果对它偏乐观；'
          'v2 只复用 Path 选一条最好链路，不复用会误判迟到包的 Scheduler。')
    mixed = [r for r in results if r['scenario'] == 'mixed']
    outage = [r for r in results if r['scenario'] == 'full_outage']
    table(mixed, '表 1 混合故障（网桥断→4G 拥塞→仅 LoRa→全断→恢复）')
    table(outage, '表 2 全断单列（开局三路全断，20 s 后网桥恢复）')
    print('\n注：P50/P95/P99 为首次持久化确认延迟（秒），仅统计已确认样本；'
          '"恢复清空"为恢复后到最后一个版本确认的中位时间。')
    print('实测/回放：本次未接入新的链路层抓包，相关列留空并标未知；表中全部为模拟。')

    if args.json:
        with open(args.json, 'w', encoding='utf-8') as stream:
            json.dump(results, stream, ensure_ascii=False, indent=2)
        print(f'JSON 已写入 {args.json}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
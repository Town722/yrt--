#!/usr/bin/env python3
"""巡查告警融合通信 V1 —— 本机回环演示。

覆盖任务书要求的完整序列：
正常巡查 → 疑似 → 网桥断 → 4G 拥塞 → 仅 LoRa → 全断期间升级
→ 进程重启 → 恢复补传 → 解除。

不连接实车、云服务器或任何真实无线电；网络、时钟、存储都可注入。
用法：
    python demo.py                 # 默认运行时目录
    python demo.py --root D:\\tmp\\patrol-demo --seed 7
"""
from __future__ import annotations

import argparse
import os
import sys
import time

from patrol_alert import planner
from patrol_alert.sender import AlertSender
from patrol_alert.testing import Harness

REASON = planner.REASON_LABEL


def default_root():
    env = os.environ.get('PATROL_RUNTIME')
    if env:
        return os.path.join(env, 'demo')
    if os.name == 'nt' and os.path.isdir('D:\\'):
        return os.path.join('D:\\融合通信项目\\07-开发\\_runtime', 'demo')
    return os.path.join(os.path.expanduser('~'), '.local', 'state', 'patrol-alert', 'demo')


def fmt(value, digits=2):
    return f'{value:.{digits}f}'


class Demo:
    def __init__(self, root, seed=20261214):
        self.root = root
        self.h = Harness(root, seed=seed)
        self.h.net.configure('wifi', delay_s=0.025, jitter_s=0.005,
                             bandwidth_bps=2_000_000, loss=0.01)
        self.h.net.configure('4g', delay_s=0.08, jitter_s=0.02,
                             bandwidth_bps=300_000, loss=0.03)
        self.h.net.configure('lora', delay_s=0.18, jitter_s=0.02,
                             bandwidth_bps=960, loss=0.02)
        self.action_at = 0
        self.record_at = 0
        self.media_at = 0
        self.step = 0

    # ---------------------------------------------------------------- 输出
    def section(self, title, detail=''):
        self.step += 1
        print(f'\n=== {self.step}. {title} ===')
        if detail:
            print(f'    {detail}')
        print(f'    t={fmt(self.h.clock.monotonic())}s  '
              f'链路={self.link_line()}')

    def link_line(self):
        view = self.h.sender.monitor.view(self.h.clock.monotonic())
        return '  '.join(f'{name}:{view[name]["state"]}' for name in view)

    def advance(self, seconds, note=''):
        before = len(self.h.actions)
        self.h.run(seconds)
        actions = self.h.actions[before:]
        if note:
            print(f'    {note}')
        self.show_actions(actions)
        self.show_records()
        print(f'    t={fmt(self.h.clock.monotonic())}s  '
              f'链路={self.link_line()}')

    def show_actions(self, actions):
        media = {}
        for action in actions:
            kind = action.get('kind')
            if kind == 'media':
                key = (action['link'], action.get('result'))
                entry = media.setdefault(key, dict(count=0, chunks=0, backfill=False))
                entry['count'] += 1
                if 'chunk' in action:
                    entry['chunks'] += 1
                entry['backfill'] = entry['backfill'] or action.get('backfill', False)
                continue
            at = fmt(action.get('at', self.h.clock.monotonic()))
            if action.get('result') == 'deferred':
                print(f'    [{at}s] 暂缓 {action["link"]:4s} {kind} v{action.get("version")}'
                      f'  原因={REASON.get(action.get("reason"), action.get("reason"))}')
            elif action.get('result') == 'timeout':
                print(f'    [{at}s] 超时 {action["link"]:4s} {kind} v{action.get("version")}'
                      f'  ACK 未回')
            elif action.get('result') == 'local_failure':
                print(f'    [{at}s] 本机写失败 {action["link"]:4s} {kind} v{action.get("version")}')
            else:
                tag = '补传' if action.get('backfill') else '实时'
                print(f'    [{at}s] 发送 {action["link"]:4s} {kind} v{action.get("version")}'
                      f' {action.get("bytes")}B {tag}'
                      f'  原因={REASON.get(action.get("reason"), action.get("reason"))}')
        for (link, result), entry in media.items():
            tag = '补传' if entry['backfill'] else '实时'
            print(f'    媒体 {link} {tag} {entry["chunks"]} 块（{result}）')

    def show_records(self):
        records = self.h.receiver.records[self.record_at:]
        self.record_at = len(self.h.receiver.records)
        for record in records:
            if record['kind'] == 'media':
                self.media_at += 1
                if self.media_at % 16 == 1:
                    print(f'    [{fmt(record["at"])}s] 地面站收到媒体块 '
                          f'{record["event"][0]} v{record["version"]} '
                          f'#{record["chunk"]}（{record["link"]}）')
                continue
            if record['kind'] == 'duplicate':
                continue
            verdict = '落库' if record.get('accepted') else f'不改变当前状态({record.get("reason")})'
            tag = '补传' if record.get('backfill') else '实时'
            print(f'    [{fmt(record["at"])}s] 地面站 {tag} 收到 '
                  f'{record["event"][0]} v{record["version"]} '
                  f'经 {record["link"]}：{verdict}')

    def display(self):
        rows = self.h.display()
        if not rows:
            print('    地面站当前无告警')
            return
        for row in rows:
            print(f'    地面站当前状态：{row["device_id"]} v{row["version"]} '
                  f'{row["state"]} 位置有效={row["location_valid"]} '
                  f'经 {row["link"]} 补传={row["backfill"]}')

    # ---------------------------------------------------------------- 场景
    def run(self):
        print(f'巡查告警融合通信 V1 本机回环演示（seed={self.h.world.net.seed}）')
        print(f'运行时目录：{self.root}')
        print('说明：全部为模拟数据；链路状态来自 ACK 观测，不读取仿真真值。')

        self.section('正常巡查', '无告警，仅维持链路反馈。')
        self.advance(2.0)

        self.section('疑似烟雾立即上报', '不等复核；带视频/图片引用，告警抢占媒体。')
        event, result = self.h.emit('suspected', media=True)
        print(f'    本地落库={result["durable"]} 事件 v{event.version}')
        self.advance(14.0, '等待媒体探针与 10 s 回升迟滞后再升到视频。')

        self.section('实验网桥断开', 'WiFi 断，4G 与 LoRa 继续；复核版本更新。')
        self.h.net.configure('wifi', up=False)
        self.advance(4.5, '连续两个发送周期无 ACK 后判 down。')
        event, _ = self.h.emit('review', media=True)
        print(f'    复核版本 v{event.version}')
        self.advance(4.0)

        self.section('4G 拥塞', '带宽降到 1.8 kbps、时延 0.9 s、丢包 10%；媒体应降级。')
        self.h.net.configure('4g', bandwidth_bps=1_800, delay_s=0.9, loss=0.10)
        self.advance(1.0)
        event, _ = self.h.emit('review')
        print(f'    复核版本 v{event.version}')
        self.advance(5.0)

        self.section('仅 LoRa 可用', '4G 断；LoRa 限频 1 帧/s，为遥控预留一半容量。')
        self.h.net.configure('4g', up=False)
        self.advance(2.0)
        event, _ = self.h.emit('review')
        print(f'    复核版本 v{event.version}')
        self.advance(4.0)

        self.section('LoRa 上行也开始丢包', '版本只落本地：上行未达，地面站不会 ACK。')
        self.h.net.configure('lora', loss=1.0)
        event, _ = self.h.emit('review')
        print(f'    复核版本 v{event.version}')
        self.advance(3.0)

        self.section('三路全断期间升级', '本地记录不丢；升级版本无法外发，保持未确认。')
        self.h.net.configure('lora', up=False)
        event, _ = self.h.emit('escalate')
        print(f'    升级版本 v{event.version}')
        self.advance(6.0)
        print('    未确认：', [row['version'] for row in self.h.confirmations()
                              if not row['confirmed']])

        self.section('进程重启', '从磁盘重建队列与计时；停机时长用墙钟估算。')
        old = self.h.sender
        old.close()
        restarted = AlertSender(os.path.join(self.h.root, 'vehicle'), self.h.clock,
                                self.h.net, old.policy, fsync=False)
        self.h.world.sender = restarted
        print(f'    恢复队列：{restarted.recovered}')
        print(f'    启动后链路先按 down 处理，等待观测：{restarted.last_state}')
        self.advance(2.0)

        self.section('网桥恢复：先同步最新，再补历史与证据', '补传包必须带 backfill 标记。')
        self.h.net.configure('wifi', up=True)
        self.advance(12.0)
        backfilled = sorted({record['version'] for record in self.h.receiver.records
                             if record['kind'] == 'event' and record.get('backfill')})
        print(f'    已补传版本：{backfilled}')
        self.display()

        self.section('解除', '已解除事件不得被旧包重新激活。')
        event, _ = self.h.emit('cleared')
        print(f'    解除版本 v{event.version}')
        self.advance(4.0)
        self.display()
        self.summary()

    def summary(self):
        print('\n=== 结果摘要 ===')
        rows = self.h.confirmations()
        for row in rows:
            latency = '未确认' if row['latency_s'] is None else f'{fmt(row["latency_s"], 3)}s'
            print(f'  v{row["version"]:<2d} {row["state"]:<9s} 确认={row["confirmed"]} '
                  f'首次确认延迟={latency} 链路={row["acked_links"]}')
        stats = self.h.receiver.stats
        print(f'  地面站：接收={stats["received"]} 落库={stats["accepted"]} '
              f'重复={stats["duplicate"]} 旧版={stats["superseded"]} '
              f'复活拒绝={stats["reactivation"]} 媒体块={stats["media_chunks"]} '
              f'媒体字节={stats["media_bytes"]}')
        usage = self.h.sender.lora.usage(self.h.clock.monotonic())
        print(f'  LoRa：帧={usage["frames"]} 字节={usage["bytes"]} '
              f'单帧空口≈{fmt(usage["airtime_s"], 3)}s 占用={fmt(usage["occupancy_pct"], 1)}%'
              f'（预留 {usage["reserve_pct"]}%）')
        net = self.h.net.stats()
        print(f'  上行字节：{net["bytes_up"]}')
        print(f'  下行字节：{net["bytes_down"]}  丢弃={net["dropped"]}')

    def close(self):
        self.h.close()


def main(argv=None):
    parser = argparse.ArgumentParser(description='巡查告警融合通信 V1 回环演示')
    parser.add_argument('--root', default=default_root(), help='运行时目录（日志/队列/媒体）')
    parser.add_argument('--seed', type=int, default=20261214, help='网络随机种子')
    args = parser.parse_args(argv)

    root = os.path.abspath(args.root)
    os.makedirs(root, exist_ok=True)
    root = os.path.join(root, 'run-' + time.strftime('%Y%m%d-%H%M%S'))
    os.makedirs(root, exist_ok=True)
    demo = Demo(root, seed=args.seed)
    try:
        demo.run()
    finally:
        demo.close()
    return 0


if __name__ == '__main__':
    sys.exit(main())
#!/usr/bin/env python3
"""已有实验数据的只读回放适配器。

只做三件事：
1. 读取历史 JSONL（tx `submitted`、rx `start/adopted/duplicate/late`、link `offline`）；
2. 按 (run, seq, link) 对齐，输出实测到达率/迟到率/重复率和可测的 UTC 端到端时延；
3. 明确标注 `data_type=measured`、`mode=replay`、`counterfactual=false`。

不把历史轨迹倒灌进发送器，不生成"如果换算法就会怎样"的反事实结果。
缺失字段保留 None，不用 0 或猜测填充。

用法：
    python replay.py --file D:\\...\\rk3588-latest-experiments-final.jsonl
    python replay.py --dir D:\\...\\地面站日志 --link-log link-20261210.jsonl
    python replay.py --file ... --json D:\\...\\replay.json
"""
from __future__ import annotations

import argparse
import json
import math
import os
import sys

SOURCE_MEASURED = 'measured'


def read_jsonl(path):
    with open(path, encoding='utf-8') as stream:
        for line in stream:
            line = line.strip()
            if not line:
                continue
            try:
                yield json.loads(line)
            except ValueError:
                continue


def percentile(values, q):
    if not values:
        return None
    ordered = sorted(values)
    index = max(0, min(len(ordered) - 1, math.ceil(q / 100 * len(ordered)) - 1))
    return ordered[index]


class LinkReplay:
    def __init__(self):
        self.tx = {}            # (run, seq, link) -> tx utc_ns
        self.adopted = {}       # (run, seq, link) -> first rx utc_ns
        self.late = set()
        self.duplicate = set()
        self.tx_links = {}
        self.rx_links = {}
        self.unknown_latency = 0

    def add(self, row):
        outcome = row.get('outcome')
        run = row.get('run')
        seq = row.get('seq')
        link = row.get('link')
        if run is None or seq is None or link is None:
            return False
        if seq in (0, 0xFFFFFFFF):
            return False
        key = (run, int(seq), str(link))
        if outcome == 'submitted':
            self.tx[key] = row.get('utc_ns')
            self.tx_links.setdefault(key, 0)
            self.tx_links[key] += 1
        elif outcome == 'adopted':
            self.rx_links.setdefault(key, 0)
            self.rx_links[key] += 1
            self.adopted.setdefault(key, row.get('utc_ns'))
        elif outcome == 'late':
            self.rx_links.setdefault(key, 0)
            self.rx_links[key] += 1
            self.late.add(key)
        elif outcome == 'duplicate':
            self.rx_links.setdefault(key, 0)
            self.rx_links[key] += 1
            self.duplicate.add(key)
        else:
            return False
        return True

    def summary(self):
        links = sorted(set(k[2] for k in self.tx) | set(k[2] for k in self.rx_links))
        rows = []
        all_latencies = []
        for link in links:
            tx_keys = {k for k in self.tx if k[2] == link}
            adopted_all = {k for k in self.adopted if k[2] == link}
            adopted = {k for k in adopted_all if k in tx_keys}
            rx_only = {k for k in adopted_all if k not in tx_keys}
            late_all = {k for k in self.late if k[2] == link}
            duplicate_all = {k for k in self.duplicate if k[2] == link}
            late = {k for k in late_all if k in tx_keys}
            duplicate = {k for k in duplicate_all if k in tx_keys}
            latencies = []
            unknown = 0
            for key in adopted:
                tx_utc = self.tx.get(key)
                rx_utc = self.adopted.get(key)
                if tx_utc is None or rx_utc is None:
                    unknown += 1
                    continue
                delta_ms = (int(rx_utc) - int(tx_utc)) / 1e6
                if 0 <= delta_ms <= 60_000:
                    latencies.append(delta_ms)
                else:
                    unknown += 1
            all_latencies.extend(latencies)
            self.unknown_latency += unknown
            arrived = {k for k in (adopted | late | duplicate)}
            tx_count = len(tx_keys)
            rows.append(dict(
                link=link,
                tx_unique=tx_count,
                rx_unique=len(adopted | late | duplicate),
                rx_only_unique=len(rx_only),
                arrived_unique=len(arrived),
                adopted_unique=len(adopted),
                late_unique=len(late),
                duplicate_unique=len(duplicate),
                delivery_rate=None if not tx_count else 100 * len(arrived) / tx_count,
                arrival_rate=None if not tx_count else 100 * len(arrived) / tx_count,
                adopted_rate=None if not tx_count else 100 * len(adopted) / tx_count,
                late_rate=None if not tx_count else 100 * len(late) / tx_count,
                duplicate_rate=None if not tx_count else 100 * len(duplicate) / tx_count,
                latency_ms_p50=percentile(latencies, 50),
                latency_ms_p95=percentile(latencies, 95),
                latency_samples=len(latencies),
                latency_unknown=unknown,
            ))
        return dict(data_type=SOURCE_MEASURED, mode='replay', counterfactual=False,
                    links=rows,
                    latency_ms_p50=percentile(all_latencies, 50),
                    latency_ms_p95=percentile(all_latencies, 95),
                    latency_samples=len(all_latencies),
                    latency_unknown=self.unknown_latency,
                    note='只读回放：按 tx/rx 的 run+seq+link 对齐；缺失时延保留 unknown，'
                         '不推导策略反事实结果。')


def analyze_files(paths):
    replay = LinkReplay()
    records = 0
    for path in paths:
        if not os.path.isfile(path):
            continue
        for row in read_jsonl(path):
            if replay.add(row):
                records += 1
    result = replay.summary()
    result['files'] = [os.path.abspath(p) for p in paths if os.path.isfile(p)]
    result['records'] = records
    return result


def discover(directory):
    paths = []
    for name in sorted(os.listdir(directory)):
        if name.endswith('.jsonl'):
            paths.append(os.path.join(directory, name))
    return paths


def fmt(value, digits=2):
    return '—' if value is None else f'{value:.{digits}f}'


def main(argv=None):
    parser = argparse.ArgumentParser(description='已有实验数据只读回放')
    parser.add_argument('--file', action='append', default=[])
    parser.add_argument('--dir', default=None)
    parser.add_argument('--link-log', default=None, help='可选：地面站 link-*.jsonl，统计离线间隙')
    parser.add_argument('--json', default=None)
    args = parser.parse_args(argv)
    paths = list(args.file)
    if args.dir:
        paths.extend(discover(args.dir))
    if not paths:
        parser.error('至少提供一个 --file 或 --dir')
    result = analyze_files(paths)
    if args.link_log:
        gaps = []
        for row in read_jsonl(args.link_log):
            if row.get('kind') == 'offline' and row.get('gap_ms') is not None:
                gaps.append(float(row['gap_ms']))
        result['link_log'] = dict(path=os.path.abspath(args.link_log),
                                  offline_events=len(gaps),
                                  offline_total_ms=sum(gaps),
                                  offline_max_ms=max(gaps) if gaps else None,
                                  data_type=SOURCE_MEASURED)
    print('已有实验数据只读回放（data_type=measured, mode=replay, counterfactual=false）')
    print(f'文件 {len(result["files"])} 个，有效记录 {result["records"]} 条')
    print(f'{"链路":<8}{"TX唯一":>8}{"到达":>7}{"有效":>7}{"迟到":>7}{"重复":>7}'
          f'{"到达%":>8}{"有效%":>8}{"迟到%":>8}{"重复%":>8}{"P50ms":>9}{"P95ms":>9}{"时延样本":>9}')
    for row in result['links']:
        print(f'{row["link"]:<8}{row["tx_unique"]:>8}{row["arrived_unique"]:>7}'
              f'{row["adopted_unique"]:>7}{row["late_unique"]:>7}{row["duplicate_unique"]:>7}'
              f'{fmt(row["arrival_rate"], 1):>8}{fmt(row["adopted_rate"], 1):>8}'
              f'{fmt(row["late_rate"], 1):>8}'
              f'{fmt(row["duplicate_rate"], 1):>8}'
              f'{fmt(row["latency_ms_p50"]):>9}{fmt(row["latency_ms_p95"]):>9}'
              f'{row["latency_samples"]:>9}')
    if result.get('link_log'):
        log = result['link_log']
        print(f'链路日志：offline {log["offline_events"]} 次，累计 {log["offline_total_ms"]:.1f} ms，'
              f'最大 {fmt(log["offline_max_ms"], 1)} ms')
    print(result['note'])
    if args.json:
        with open(args.json, 'w', encoding='utf-8') as stream:
            json.dump(result, stream, ensure_ascii=False, indent=2)
        print(f'JSON 已写入 {args.json}')
    return 0


if __name__ == '__main__':
    sys.exit(main())
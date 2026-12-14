"""只读回放：只统计有 TX 对照的到达/迟到/时延，不生成反事实。"""
import json
import os
import tempfile
import unittest

import replay


class ReplayTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.path = os.path.join(self.tmp.name, 'tx.jsonl')
        self.rx = os.path.join(self.tmp.name, 'rx.jsonl')
        rows = [
            dict(run='r1', seq=1, link='wifi', outcome='submitted', utc_ns=1_000_000_000),
            dict(run='r1', seq=2, link='4g', outcome='submitted', utc_ns=2_000_000_000),
            dict(run='r2', seq=1, link='lora', outcome='submitted', utc_ns=3_000_000_000),
        ]
        with open(self.path, 'w', encoding='utf-8') as stream:
            for row in rows:
                stream.write(json.dumps(row) + '\n')
        rx = [
            dict(run='r1', seq=1, link='wifi', outcome='adopted', utc_ns=1_050_000_000),
            dict(run='r1', seq=1, link='4g', outcome='duplicate', utc_ns=1_060_000_000),
            dict(run='r1', seq=2, link='4g', outcome='late', utc_ns=2_400_000_000),
            dict(run='r2', seq=1, link='lora', outcome='adopted', utc_ns=3_200_000_000),
            # 没有 TX 对照的 RX 只能计入 rx_only，不能进送达率分母。
            dict(run='r3', seq=9, link='wifi', outcome='adopted', utc_ns=9_000_000_000),
        ]
        with open(self.rx, 'w', encoding='utf-8') as stream:
            for row in rx:
                stream.write(json.dumps(row) + '\n')

    def tearDown(self):
        self.tmp.cleanup()

    def test_measured_replay_labels_and_rates(self):
        result = replay.analyze_files([self.path, self.rx])
        self.assertEqual(result['data_type'], 'measured')
        self.assertEqual(result['mode'], 'replay')
        self.assertFalse(result['counterfactual'])
        by_link = {row['link']: row for row in result['links']}
        self.assertEqual(by_link['wifi']['arrived_unique'], 1)
        self.assertEqual(by_link['wifi']['rx_only_unique'], 1)
        self.assertAlmostEqual(by_link['wifi']['delivery_rate'], 100.0)
        self.assertEqual(by_link['4g']['late_unique'], 1)
        self.assertAlmostEqual(by_link['4g']['delivery_rate'], 100.0)
        self.assertAlmostEqual(by_link['wifi']['latency_ms_p50'], 50.0)
        self.assertAlmostEqual(by_link['lora']['latency_ms_p50'], 200.0)

    def test_missing_latency_is_unknown_not_zero(self):
        with open(self.rx, 'w', encoding='utf-8') as stream:
            stream.write(json.dumps(dict(run='r1', seq=1, link='wifi',
                                         outcome='adopted', utc_ns=None)) + '\n')
        result = replay.analyze_files([self.path, self.rx])
        wifi = next(row for row in result['links'] if row['link'] == 'wifi')
        self.assertIsNone(wifi['latency_ms_p50'])
        self.assertEqual(wifi['latency_samples'], 0)


if __name__ == '__main__':
    unittest.main()
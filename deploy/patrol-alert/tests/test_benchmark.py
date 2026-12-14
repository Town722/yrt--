"""基准统计口径回归：全断上界、事件龄延迟、实际调度链路。"""
import os
import tempfile
import unittest

import benchmark
from patrol_alert.testing import Harness


class BenchmarkStatsTests(unittest.TestCase):
    def test_full_outage_bound_and_event_age_latency(self):
        scenario = benchmark.SCENARIOS['full_outage_recovery']
        bound = benchmark.full_outage_on_time_bound(scenario)
        self.assertAlmostEqual(bound, 100.0 / 3.0, places=4)
        with tempfile.TemporaryDirectory() as root:
            run = benchmark.Run('fixed', 'full_outage_recovery', scenario,
                                20261214, os.path.join(root, 'fixed'))
            try:
                result = run.run()
            finally:
                run.close()
            self.assertEqual(result['on_time_upper_bound'], bound)
            self.assertLessEqual(100 * result['on_time'] / result['samples'],
                                 bound + 1e-9)
            # 修正后 v2 这条（第 10 s 产生、20 s 恢复）的确认延迟应在 10 s 量级；
            # 若仍统计“最后一次重发 RTT”，这里会掉到 0.2 s 左右。
            self.assertGreaterEqual(max(result['latencies']), 9.0)
            self.assertLess(result['confirmed'], result['samples'],
                            '全断场景基线只重试最新版，不能全部送达')

    def test_ablation_keeps_persistence_but_changes_routes(self):
        scenario = benchmark.SCENARIOS['full_outage_recovery']
        with tempfile.TemporaryDirectory() as root:
            for strategy in ('fusion-fixed', 'fusion-v2'):
                run = benchmark.Run(strategy, 'full_outage_recovery', scenario,
                                    20261214, os.path.join(root, strategy))
                try:
                    result = run.run()
                finally:
                    run.close()
                self.assertEqual(result['unconfirmed'], 0,
                                 f'{strategy} 应保留补传能力')
                self.assertLessEqual(100 * result['on_time'] / result['samples'],
                                     benchmark.full_outage_on_time_bound(scenario) + 1e-9)

    def test_confirmation_link_is_first_scheduling_decision(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        h = Harness(tmp.name, fsync=False)
        self.addCleanup(h.close)
        h.emit('suspected')
        h.run(0.5)
        row = h.sender.confirmations()[0]
        self.assertIsNotNone(row['first_link'])
        self.assertEqual(row['link'], row['first_link'],
                         '切换统计不能用排序后的 ACK 链路替代首个调度链路')
        self.assertIn(row['link'], ('wifi', '4g', 'lora'))


if __name__ == '__main__':
    unittest.main()
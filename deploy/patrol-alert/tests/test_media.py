"""媒体升档迟滞：必须从"候选链路持续满足条件"开始计时。"""
import unittest
from dataclasses import replace

from patrol_alert.config import DEFAULTS
from patrol_alert.links import LinkMonitor
from patrol_alert.planner import MediaPlanner


class MediaHoldTests(unittest.TestCase):
    def setUp(self):
        self.policy = DEFAULTS.with_overrides(media=replace(DEFAULTS.media, recover_hold_s=10.0))
        self.monitor = LinkMonitor(self.policy, ('wifi', '4g', 'lora'))
        self.planner = MediaPlanner(self.policy)
        self.planner.tier = 'image'
        self.planner.since = 0.0

    def sample(self, link, bps, now):
        stat = self.monitor.media[link]
        stat.throughput_bps = bps
        stat.updated_at = now
        stat.backlog_bytes = 0
        stat.probe_failures = 0

    def decide(self, now):
        return self.planner.decide(self.monitor, now, alert_pending=False)

    def test_recovery_starts_at_candidate_time_not_tier_time(self):
        # 99 s 没有可用样本：当前档位持续了很久，但不能拿这个时间当"稳定"。
        self.sample('wifi', 10_000, 99.0)
        self.monitor.media['wifi'].updated_at = 99.0 - self.policy.media.fresh_s - 1
        tier, _, reason = self.decide(99.0)
        self.assertEqual(tier, 'none')
        # 100 s 刚恢复：先回图片档，视频必须重新等 10 s。
        self.sample('wifi', 300_000, 100.0)
        tier, _, reason = self.decide(100.0)
        self.assertEqual((tier, reason), ('image', 'recover_hold'))
        for at in (101.0, 105.0, 109.9):
            self.sample('wifi', 300_000, at)
            tier, _, _ = self.decide(at)
            self.assertEqual(tier, 'image', f'{at}s 不应立即恢复视频')
        self.sample('wifi', 300_000, 110.1)
        tier, _, reason = self.decide(110.1)
        self.assertEqual((tier, reason), ('video', 'recover'))
        self.assertIsNone(self.planner.candidate_since)

    def test_candidate_link_change_resets_hold(self):
        self.sample('wifi', 200_000, 100.0)
        self.decide(100.0)                     # 开始候选计时
        self.sample('wifi', 200_000, 105.0)
        self.sample('4g', 400_000, 105.0)      # 更好的候选出现
        self.decide(105.0)
        self.assertEqual(self.planner.candidate_link, '4g')
        self.assertAlmostEqual(self.planner.candidate_since, 105.0)
        self.sample('wifi', 200_000, 110.1)
        self.sample('4g', 400_000, 110.1)
        tier, _, _ = self.decide(110.1)
        self.assertEqual(tier, 'image', '候选链路变化后必须重新计满 10 s')
        self.sample('wifi', 200_000, 115.1)
        self.sample('4g', 400_000, 115.1)
        tier, _, _ = self.decide(115.1)
        self.assertEqual(tier, 'video')

    def test_quality_drop_resets_hold(self):
        self.sample('wifi', 300_000, 100.0)
        self.decide(100.0)
        self.sample('wifi', 20_000, 105.0)     # 跌破视频门槛、仍在图片门槛上
        tier, _, _ = self.decide(105.0)
        self.assertEqual(tier, 'image')
        self.assertIsNone(self.planner.candidate_since)
        self.sample('wifi', 300_000, 106.0)
        self.decide(106.0)
        self.assertAlmostEqual(self.planner.candidate_since, 106.0)


if __name__ == '__main__':
    unittest.main()
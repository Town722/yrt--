import unittest

from patrol_alert.config import Policy
from patrol_alert.links import LATE, LOST, OK, LinkMonitor


class MonitorTests(unittest.TestCase):
    def setUp(self):
        self.policy = Policy()
        self.monitor = LinkMonitor(self.policy)

    def test_four_acks_make_link_up(self):
        now = 0.0
        self.assertIn(self.monitor.view(now)['wifi']['state'], ('degraded', 'unknown'))
        for _ in range(4):
            now += 0.2
            self.monitor.observe_ack('wifi', 0.1, now)
        self.assertTrue(self.monitor.paths['wifi'].up)
        self.assertEqual(self.monitor.view(now)['wifi']['state'], 'up')

    def test_two_losses_down_and_wtr_blocks_recovery(self):
        now = 0.0
        for _ in range(4):
            now += 0.2
            self.monitor.observe_ack('wifi', 0.1, now)
        self.monitor.observe_timeout('wifi', now)
        self.monitor.observe_timeout('wifi', now + 0.1)
        self.assertFalse(self.monitor.paths['wifi'].up)
        now += 0.2
        for _ in range(4):
            now += 0.2
            self.monitor.observe_ack('wifi', 0.1, now)
        self.assertFalse(self.monitor.paths['wifi'].up, 'WTR 期间不应回切')
        now += 6.0
        for _ in range(4):
            now += 0.2
            self.monitor.observe_ack('wifi', 0.1, now)
        self.assertTrue(self.monitor.paths['wifi'].up)

    def test_late_and_lost_are_different(self):
        self.monitor.observe_ack('wifi', 4.0, 4.0)      # 超过 2 s 时限，仍在 5 s 窗口
        self.assertEqual(self.monitor.trace[-1]['outcome'], LATE)
        self.monitor.observe_ack('wifi', 8.0, 12.0)     # 超过迟到窗口
        self.assertEqual(self.monitor.trace[-1]['outcome'], LOST)
        self.monitor.observe_ack('4g', 0.2, 13.0)
        self.assertEqual(self.monitor.trace[-1]['outcome'], OK)

    def test_stale_requires_outstanding(self):
        self.monitor.last_feedback = 0.0
        self.assertFalse(self.monitor.stale(10.0))
        self.monitor.awaiting = 1
        self.assertTrue(self.monitor.stale(10.0))

    def test_summary_targets_all_when_stale(self):
        self.monitor.awaiting = 1
        self.monitor.last_feedback = 0.0
        self.assertEqual(set(self.monitor.summary_targets(10.0)), {'wifi', '4g', 'lora'})

    def test_media_never_lora(self):
        self.monitor.media['lora'].throughput_bps = 10_000_000
        self.monitor.media['lora'].updated_at = 0.0
        self.assertIsNone(self.monitor.media_link(1, 0.0))


if __name__ == '__main__':
    unittest.main()
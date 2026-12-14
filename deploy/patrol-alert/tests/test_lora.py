import unittest

from patrol_alert.lora import LoraBudget


class BudgetTests(unittest.TestCase):
    def setUp(self):
        self.budget = LoraBudget()

    def test_airtime_matches_uart_plus_overhead(self):
        # 60 B 摘要 + 39 B ACK = 99 B → 99*10/9600 = 103.125 ms，加 120 ms 固定开销
        self.assertAlmostEqual(self.budget.airtime_s(60), 0.223125, places=5)

    def test_rate_limit(self):
        ok, _ = self.budget.can_send(0.0, 60)
        self.assertTrue(ok)
        self.budget.note(0.0, 60)
        ok, reason = self.budget.can_send(0.5, 60)
        self.assertFalse(ok)
        self.assertEqual(reason, 'rate_limited')
        ok, _ = self.budget.can_send(1.0, 60)
        self.assertTrue(ok)

    def test_control_reserve(self):
        for index in range(24):
            self.budget.history.append((index * 0.1, 60))
        ok, reason = self.budget.can_send(9.9, 60)
        self.assertFalse(ok)
        self.assertEqual(reason, 'control_reserve')

    def test_frame_limit(self):
        ok, reason = self.budget.can_send(0.0, 200)
        self.assertFalse(ok)
        self.assertEqual(reason, 'frame_too_large')

    def test_usage_reports_simulated_fields(self):
        self.budget.note(0.0, 60)
        usage = self.budget.usage(0.0)
        self.assertIn('reserve_ratio', usage['simulated'])
        self.assertEqual(usage['limit_hz'], 1.0)
        self.assertLess(usage['occupancy_pct'], 100)

    def test_ack_counted_in_occupancy(self):
        self.assertGreater(self.budget.airtime_s(60), self.budget.uart_s(60))


if __name__ == '__main__':
    unittest.main()
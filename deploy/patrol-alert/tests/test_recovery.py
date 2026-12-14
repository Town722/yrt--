"""断网恢复：最新状态确认屏障、过期过滤、恢复中再次断网。"""
import tempfile
import unittest

from patrol_alert import wire
from patrol_alert.simulate import Profile
from patrol_alert.testing import Harness


class RecoveryBarrierTests(unittest.TestCase):
    def make(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.h = Harness(tmp.name, fsync=False)
        self.addCleanup(self.h.close)
        for link in ('wifi', '4g', 'lora'):
            self.h.net.configure(link, ack_up=False)
        # 先注入一次"链路曾经可用"的观测，再把 last_state 压到 down，
        # 这样下一次 tick 会进入恢复同步，而不是冷启动的 unknown。
        now = self.h.clock.monotonic()
        for _ in range(5):
            self.h.sender.monitor.observe_ack('wifi', 0.05, now)
        event_id = 0x5A5A000000000010
        self.events = []
        # v1 先正常发出一次，留下"旧版本在途"的记录；v2/v3 在它之后提交。
        event, _ = self.h.emit('suspected', event_id=event_id, version=1)
        self.events.append(event)
        self.h.sender.tick()
        for version in (2, 3):
            event, _ = self.h.emit('suspected', event_id=event_id, version=version)
            self.events.append(event)
        self.h.sender.tick()
        self.h.sender.last_state['wifi'] = 'down'
        self.h.sender.tick()
        self.h.run(0.5)

    def record(self, version, link='wifi'):
        rows = [r for r in self.h.sender.recent.values()
                if r['version'] == version and r['link'] == link]
        return rows[-1] if rows else None

    def test_history_waits_for_latest_state_ack(self):
        self.make()
        recovery = self.h.sender.recovery.get('wifi')
        self.assertIsNotNone(recovery)
        self.assertEqual(recovery['phase'], 'sync')
        self.assertFalse([a for a in self.h.actions if a.get('reason') == 'recovery_backfill'])
        latest = self.record(3)
        self.assertIsNotNone(latest)
        self.h.actions.clear()
        self.h.sender.on_packet('wifi', wire.encode_ack(self.events[2], latest['seq']))
        self.h.run(1.0)
        self.assertTrue([a for a in self.h.actions if a.get('reason') == 'recovery_backfill'],
                        '最新状态确认后才允许历史补传')

    def test_old_version_ack_does_not_open_history_door(self):
        self.make()
        old = self.record(1)
        latest = self.record(3)
        self.assertIsNotNone(old)
        self.assertIsNotNone(latest)
        self.h.actions.clear()
        result = self.h.sender.on_packet('wifi', wire.encode_ack(self.events[0], old['seq']))
        self.assertIn(result['result'], ('acked', 'late_ack'))
        self.h.run(0.5)
        self.assertEqual(self.h.sender.recovery['wifi']['phase'], 'sync')
        self.assertFalse([a for a in self.h.actions if a.get('reason') == 'recovery_backfill'])
        self.h.sender.on_packet('wifi', wire.encode_ack(self.events[2], latest['seq']))
        self.h.run(1.0)
        self.assertTrue([a for a in self.h.actions if a.get('reason') == 'recovery_backfill'])

    def test_expired_history_is_not_backfilled(self):
        self.make()
        expired = self.h.sender.outbox.items[self.events[0].key + (1,)]
        expired.expired = True
        latest = self.record(3)
        self.h.sender.on_packet('wifi', wire.encode_ack(self.events[2], latest['seq']))
        self.h.run(1.0)
        versions = [a.get('version') for a in self.h.actions if a.get('reason') == 'recovery_backfill']
        self.assertNotIn(1, versions)
        self.assertIn(2, versions)

    def test_link_drops_again_during_sync(self):
        self.make()
        self.h.net.configure('wifi', up=False)
        self.h.run(1.0)
        self.assertIn('wifi', self.h.sender.recovery)
        self.h.net.configure('wifi', up=True)
        self.h.run(2.0)
        self.assertIn('wifi', self.h.sender.recovery)
        self.assertEqual(self.h.sender.recovery['wifi']['phase'], 'sync')

    def test_other_link_ack_does_not_start_its_recovery(self):
        # 独立构造：三路全断，只有 WiFi 恢复并收到 ACK；4G/LoRa 不能因
        # 全局 last_feedback 被误判为已恢复。
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        node = Harness(tmp.name, fsync=False)
        self.addCleanup(node.close)
        for link in ('wifi', '4g', 'lora'):
            node.net.configure(link, up=False)
        node.emit('suspected')
        node.run(7)
        node.net.configure('wifi', up=True)
        node.run(3)
        self.assertTrue(any(e.get('kind') == 'link_usable' and e.get('link') == 'wifi'
                            for e in node.sender.log))
        self.assertNotIn('4g', node.sender.recovery)
        self.assertNotIn('lora', node.sender.recovery)


if __name__ == '__main__':
    unittest.main()
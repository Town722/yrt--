"""ACK 关联：迟到、重复、未知确认必须与正常确认分开。"""
import os
import tempfile
import unittest

from patrol_alert import wire
from patrol_alert.testing import Harness


class AckSemanticsTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.h = Harness(self.tmp.name, fsync=False)
        for link in ('wifi', '4g', 'lora'):
            self.h.net.configure(link, ack_up=False)
        self.event, _ = self.h.emit('suspected')
        self.h.run(0.2)

    def tearDown(self):
        self.h.close()
        self.tmp.cleanup()

    def record(self, link='wifi'):
        return next(r for r in self.h.sender.recent.values()
                    if r['version'] == self.event.version and r['link'] == link)

    def test_unknown_seq_is_not_an_ack(self):
        result = self.h.sender.on_packet(
            'wifi', wire.encode_ack(self.event, 0xDEADBEEF))
        self.assertEqual(result['result'], 'unknown_ack')

    def test_duplicate_ack_after_success(self):
        record = self.record()
        ack = wire.encode_ack(self.event, record['seq'])
        self.assertEqual(self.h.sender.on_packet('wifi', ack)['result'], 'acked')
        self.assertEqual(self.h.sender.on_packet('wifi', ack)['result'], 'duplicate_ack')

    def test_late_ack_confirms_without_fresh_rtt(self):
        record = self.record()
        self.h.clock.advance(3.0)
        actions = []
        self.h.sender._settle(self.h.clock.monotonic(), actions)
        self.assertEqual(record['state'], 'timeout')
        srtt_before = self.h.sender.monitor.paths['wifi'].srtt
        result = self.h.sender.on_packet(
            'wifi', wire.encode_ack(self.event, record['seq']))
        self.assertEqual(result['result'], 'late_ack')
        self.assertTrue(self.h.confirmations()[0]['confirmed'])
        self.assertEqual(self.h.sender.monitor.paths['wifi'].srtt, srtt_before,
                         '迟到 ACK 不能当正常 RTT 样本')
        self.assertEqual(self.h.sender.on_packet(
            'wifi', wire.encode_ack(self.event, record['seq']))['result'],
            'duplicate_ack')

    def test_late_ack_does_not_touch_new_retry_rtt(self):
        old = self.record()
        self.h.clock.advance(3.0)
        self.h.sender._settle(self.h.clock.monotonic(), [])
        # 超时后重新发一次，得到新的 seq；旧 ACK 只能结算事件，不能改写新记录。
        self.h.sender.outbox.items[old['event_key'] + (old['version'],)].next_due = 0
        self.h.sender.tick()
        new = next(r for r in self.h.sender.recent.values()
                   if r['version'] == old['version'] and r['link'] == 'wifi'
                   and r['seq'] != old['seq'])
        self.assertEqual(new['state'], 'pending')
        srtt_before = self.h.sender.monitor.paths['wifi'].srtt
        self.h.sender.on_packet('wifi', wire.encode_ack(self.event, old['seq']))
        self.assertEqual(new['state'], 'superseded',
                         '事件已确认，旧 ACK 不能让新重试继续制造假超时')
        self.assertIsNone(new.get('acked_at'))
        self.assertEqual(self.h.sender.monitor.paths['wifi'].srtt, srtt_before)

    def test_other_link_ack_supersedes_without_false_timeout(self):
        wifi = self.record('wifi')
        four = self.record('4g')
        self.assertEqual(self.h.sender.on_packet(
            'wifi', wire.encode_ack(self.event, wifi['seq']))['result'], 'acked')
        self.assertEqual(four['state'], 'superseded')
        self.h.clock.advance(3.0)
        actions = []
        self.h.sender._settle(self.h.clock.monotonic(), actions)
        self.assertFalse([a for a in actions if a.get('link') == '4g'],
                         '另一路已经确认，不能让 4G 副本超时并被判丢包')
        result = self.h.sender.on_packet(
            '4g', wire.encode_ack(self.event, four['seq']))
        self.assertEqual(result['result'], 'late_ack')
        self.assertIn('4g', self.h.confirmations()[0]['acked_links'])


if __name__ == '__main__':
    unittest.main()
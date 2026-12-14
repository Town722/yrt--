import os
import tempfile
import unittest

from patrol_alert import wire
from patrol_alert.event import AlertEvent, StorageError
from patrol_alert.sender import AlertSender
from patrol_alert.testing import Harness


class EndToEndTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.root = self._tmp.name
        self.harnesses = []

    def tearDown(self):
        for harness in self.harnesses:
            harness.close()
        self._tmp.cleanup()

    def harness(self, **kwargs):
        h = Harness(os.path.join(self.root, 'case'), **kwargs)
        self.harnesses.append(h)
        return h

    # ------------------------------------------------------------ 基础连通
    def test_cold_start_three_links(self):
        h = self.harness()
        event, result = h.emit('suspected')
        self.assertTrue(result['accepted'])
        h.run(2)
        rows = h.confirmations()
        self.assertEqual(len(rows), 1)
        self.assertTrue(rows[0]['confirmed'])
        self.assertLess(rows[0]['latency_s'], 2.0)
        self.assertEqual(set(rows[0]['acked_links']), {'wifi', '4g', 'lora'})
        self.assertEqual(len(h.display()), 1)
        self.assertEqual(h.display()[0]['state'], 'suspected')

    def test_single_link_lora_only(self):
        h = self.harness()
        h.net.configure('wifi', up=False)
        h.net.configure('4g', up=False)
        h.emit('suspected')
        h.run(3)
        row = h.confirmations()[0]
        self.assertTrue(row['confirmed'])
        self.assertEqual(row['acked_links'], ['lora'])
        self.assertGreaterEqual(h.sender.lora.usage(h.clock.monotonic())['frames'], 1)
        self.assertEqual(len(h.display()), 1)

    def test_dual_link_4g_down(self):
        h = self.harness()
        h.net.configure('4g', up=False)
        h.emit('suspected')
        h.run(3)
        self.assertEqual(set(h.confirmations()[0]['acked_links']), {'wifi', 'lora'})

    # ------------------------------------------------------------ 故障
    def test_one_way_uplink_ok_ack_lost(self):
        h = self.harness()
        h.net.configure('wifi', ack_up=False)
        h.emit('suspected')
        h.run(4)
        row = h.confirmations()[0]
        self.assertTrue(row['confirmed'])
        self.assertNotIn('wifi', row['acked_links'])
        self.assertEqual(len(h.display()), 1, '上行到达就要展示，不能因为 ACK 没回来否定送达')

    def test_stale_feedback_goes_conservative(self):
        h = self.harness()
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, ack_up=False)
        h.emit('suspected')
        h.run(7)
        self.assertFalse(h.confirmations()[0]['confirmed'])
        reasons = {a['reason'] for a in h.actions if a.get('kind') == 'summary' and 'reason' in a}
        self.assertIn('feedback_stale', reasons)
        outcomes = {entry['outcome'] for entry in h.sender.monitor.trace}
        self.assertIn('unknown', outcomes)

    def test_transient_jitter_still_confirms(self):
        h = self.harness()
        h.net.configure('wifi', jitter_s=0.15, loss=0.25)
        h.net.configure('4g', jitter_s=0.08, loss=0.10)
        h.net.configure('lora', jitter_s=0.05, loss=0.05)
        h.emit('suspected')
        h.run(3)
        h.emit('review')
        h.run(3)
        rows = h.confirmations()
        self.assertTrue(all(row['confirmed'] for row in rows))
        self.assertEqual(h.display()[0]['state'], 'review')

    def test_low_rtt_low_throughput_degrades_media(self):
        h = self.harness()
        h.net.configure('wifi', delay_s=0.005, bandwidth_bps=80)
        h.net.configure('4g', up=False)
        h.emit('suspected', media=True)
        h.run(30)
        self.assertTrue(h.confirmations()[0]['confirmed'])
        self.assertEqual(h.receiver.stats['media_chunks'], 0)
        tiers = [step['to'] for step in h.sender.planner.media.history]
        self.assertNotIn('video', tiers)
        media = [r for r in h.receiver.records if r['kind'] == 'media']
        self.assertEqual(media, [])

    # ------------------------------------------------------------ ACK 语义
    def test_ack_loss_retries_until_confirmed(self):
        h = self.harness()
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, ack_loss=1.0)
        h.emit('suspected')
        h.run(3.0)
        timeouts = [a for a in h.actions if a.get('result') == 'timeout']
        self.assertTrue(timeouts, '首轮 ACK 全丢必须超时重试')
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, ack_loss=0.0)
        h.run(6)
        self.assertTrue(h.confirmations()[0]['confirmed'])

    def test_old_ack_cannot_confirm_new_version(self):
        h = self.harness()
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, ack_up=False)
        first, _ = h.emit('suspected')
        h.run(0.5)
        second, _ = h.emit('escalate')
        h.run(0.5)
        rec1 = next(r for r in h.sender.recent.values()
                    if r['version'] == first.version and r['link'] == 'wifi')
        result = h.sender.on_packet('wifi', wire.encode_ack(first, rec1['seq']))
        self.assertEqual(result['result'], 'acked')
        rows = {row['version']: row for row in h.confirmations()}
        self.assertFalse(rows[2]['confirmed'], '旧版本的 ACK 不能确认新版本')
        # 新版本自己的 ACK 才能确认它
        rec2 = next(r for r in h.sender.recent.values()
                    if r['version'] == second.version and r['link'] == 'wifi')
        h.sender.on_packet('wifi', wire.encode_ack(second, rec2['seq']))
        rows = {row['version']: row for row in h.confirmations()}
        self.assertTrue(rows[2]['confirmed'])

    def test_duplicate_and_reordered_ack_ignored(self):
        h = self.harness()
        h.emit('suspected')
        h.run(2)
        event = h.display()[0]
        record = next(r for r in h.sender.recent.values()
                      if r['version'] == 1 and r['link'] == 'wifi')
        ack = wire.encode_ack(AlertEvent(device_id=event['device_id'],
                                         event_id=event['event_id'], version=1,
                                         state='suspected', sampled_at_ns=1,
                                         location_valid=False), record['seq'])
        self.assertEqual(h.sender.on_packet('wifi', ack)['result'], 'duplicate_ack')
        self.assertEqual(h.sender.on_packet('wifi', ack)['result'], 'duplicate_ack')

    # ------------------------------------------------------------ 并发与重启
    def test_concurrent_events(self):
        h = self.harness()
        for index in range(3):
            h.emit('suspected', event_id=0x1000 + index, device_id=f'yrt-0{index + 1}')
        h.run(4)
        rows = h.confirmations()
        self.assertEqual(len(rows), 3)
        self.assertTrue(all(row['confirmed'] for row in rows))
        self.assertEqual(len(h.display()), 3)

    def test_restart_syncs_then_backfills(self):
        h = self.harness()
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, up=False)
        h.emit('suspected')
        h.run(2)
        h.emit('escalate')
        h.run(2)
        self.assertFalse(any(row['confirmed'] for row in h.confirmations()))
        old = h.sender
        old.close()
        restarted = AlertSender(os.path.join(h.root, 'vehicle'), h.clock, h.net,
                                h.sender.policy, fsync=False)
        h.world.sender = restarted
        self.assertGreaterEqual(restarted.recovered['recovered'], 2)
        self.assertEqual(len(h.display()), 0)
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, up=True)
        h.run(12)
        rows = restarted.confirmations()
        self.assertTrue(all(row['confirmed'] for row in rows), rows)
        self.assertEqual(len(h.display()), 1)
        backfilled = [r for r in h.receiver.records if r.get('backfill') and r['kind'] == 'event']
        self.assertTrue(backfilled, '恢复后旧版本要以补传标记落库')
        self.assertEqual(h.display()[0]['state'], 'escalate')

    def test_restart_keeps_first_confirmation_latency(self):
        h = self.harness()
        h.emit('suspected')
        h.run(1)
        old = h.sender
        old.close()
        restarted = AlertSender(os.path.join(h.root, 'vehicle'), h.clock, h.net,
                                h.sender.policy, fsync=False)
        h.world.sender = restarted
        h.run(1)
        row = restarted.confirmations()[0]
        self.assertTrue(row['confirmed'])
        self.assertLess(row['latency_s'], 1.0, '重启后不能把历史确认时间算成"刚刚确认"')

    def test_disk_failure_alarms_but_still_sends(self):
        h = self.harness()
        def broken(*args, **kwargs):
            raise StorageError('disk full')
        h.sender.events.append = broken
        event, result = h.emit('suspected')
        self.assertTrue(result['accepted'])
        self.assertFalse(result['durable'])
        self.assertTrue(any(a['kind'] == 'event_not_durable' for a in h.sender.alarms))
        h.run(2)
        self.assertTrue(h.confirmations()[0]['confirmed'])

    def test_no_location_still_alerts(self):
        h = self.harness()
        h.emit('suspected', location=False)
        h.run(3)
        self.assertTrue(h.confirmations()[0]['confirmed'])
        row = h.display()[0]
        self.assertFalse(row['location_valid'])
        self.assertIsNone(row['lat'])

    # ------------------------------------------------------------ 恢复完整性
    def test_recovery_backfills_all_versions_then_clears(self):
        h = self.harness()
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, up=False)
        h.emit('suspected')
        h.emit('review')
        h.emit('escalate')
        h.emit('cleared')
        h.run(7)
        self.assertTrue(all(not row['confirmed'] for row in h.confirmations()))
        for link in ('wifi', '4g', 'lora'):
            h.net.configure(link, up=True)
        h.run(15)
        keys = {(key[0], key[1], key[2]) for key in h.receiver.persisted}
        self.assertEqual({k[2] for k in keys}, {1, 2, 3, 4})
        self.assertEqual(h.display()[0]['state'], 'cleared')
        self.assertTrue(all(row['confirmed'] for row in h.confirmations()))

    def test_cleared_event_cannot_reactivate_after_recovery(self):
        h = self.harness()
        h.emit('suspected')
        h.emit('cleared')
        h.run(4)
        rejected, result = h.emit('suspected')
        self.assertFalse(result['accepted'])
        self.assertEqual(result['reason'], 'reactivation')
        self.assertEqual(h.display()[0]['state'], 'cleared')

    def test_lora_never_carries_media(self):
        h = self.harness()
        h.net.configure('wifi', up=False)
        h.net.configure('4g', up=False)
        h.emit('suspected', media=True)
        h.run(30)
        media = [r for r in h.receiver.records if r['kind'] == 'media']
        self.assertEqual(media, [])
        self.assertEqual(h.receiver.stats['media_chunks'], 0)
        lora_bytes = h.net.stats()['bytes_up']['lora']
        self.assertEqual(lora_bytes % wire.SIZE_SUMMARY, 0)

    def test_duplicate_packets_never_duplicate_display(self):
        h = self.harness()
        for state in ('suspected', 'review', 'escalate', 'cleared'):
            h.emit(state)
            h.run(1.5)
        self.assertEqual(len(h.display()), 1)
        self.assertEqual(h.display()[0]['state'], 'cleared')
        self.assertGreater(h.receiver.stats['duplicate'], 0)


if __name__ == '__main__':
    unittest.main()
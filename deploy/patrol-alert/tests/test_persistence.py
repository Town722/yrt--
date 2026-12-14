"""队列持久化一致性：内存状态不能先于落盘变化。"""
import os
import tempfile
import unittest
from dataclasses import replace

from patrol_alert import wire
from patrol_alert.config import DEFAULTS
from patrol_alert.event import StorageError
from patrol_alert.testing import Harness


class PersistenceTests(unittest.TestCase):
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

    def test_ack_write_failure_does_not_confirm_in_memory(self):
        record = next(r for r in self.h.sender.recent.values()
                      if r['version'] == 1 and r['link'] == 'wifi')
        original = self.h.sender.outbox.journal.append
        def broken(*args, **kwargs):
            raise StorageError('disk full')
        self.h.sender.outbox.journal.append = broken
        result = self.h.sender.on_packet('wifi', wire.encode_ack(self.event, record['seq']))
        self.assertEqual(result['result'], 'ack_storage_failed')
        self.assertFalse(self.h.confirmations()[0]['confirmed'])
        self.assertEqual(record['state'], 'pending')
        self.assertTrue(any(a['kind'] == 'ack_not_durable' for a in self.h.sender.alarms))
        # 磁盘恢复后，同一个 seq 的 ACK 仍能正常结算。
        self.h.sender.outbox.journal.append = original
        result = self.h.sender.on_packet('wifi', wire.encode_ack(self.event, record['seq']))
        self.assertEqual(result['result'], 'acked')
        self.assertTrue(self.h.confirmations()[0]['confirmed'])

    def test_ack_wall_timestamp_can_follow_packet_arrival(self):
        item = self.h.sender.outbox.items[self.event.key + (1,)]
        arrival_wall = item.created_wall_ns + 500_000_000
        self.assertTrue(self.h.sender.outbox.ack(
            self.event.device_id, self.event.event_id, 1, 'wifi',
            self.h.clock.monotonic(), at_wall_ns=arrival_wall))
        self.assertEqual(item.acked_wall['wifi'], arrival_wall)

    def test_ttl_expiry_runs_without_new_events(self):
        self.h.close()
        fresh = tempfile.TemporaryDirectory()
        self.addCleanup(fresh.cleanup)
        policy = DEFAULTS.with_overrides(queue=replace(DEFAULTS.queue, ttl_s=1.0))
        self.h = Harness(fresh.name, fsync=False, policy=policy)
        for link in ('wifi', '4g', 'lora'):
            self.h.net.configure(link, ack_up=False)
        self.event, _ = self.h.emit('suspected')
        self.h.run(2.0)
        item = self.h.sender.outbox.items[self.event.key + (1,)]
        self.assertTrue(item.expired)
        self.assertGreaterEqual(self.h.sender.outbox.stats()['expired'], 1)


if __name__ == '__main__':
    unittest.main()
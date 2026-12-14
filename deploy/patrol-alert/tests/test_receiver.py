import os
import tempfile
import unittest

from patrol_alert import wire
from patrol_alert.event import AlertEvent, StorageError
from patrol_alert.receiver import GroundReceiver


def event(version=1, state='suspected', **changes):
    values = dict(device_id='yrt-01', event_id=0xABC, version=version, state=state,
                  sampled_at_ns=1_000_000, location_valid=True, lat=36.0, lon=120.0,
                  bearing_deg=10.0, smoke_pct=70, temp_c=35, confidence_pct=80)
    values.update(changes)
    return AlertEvent(**values)


class ReceiverTests(unittest.TestCase):
    def setUp(self):
        self.root = tempfile.mkdtemp()
        self.receiver = GroundReceiver(self.root, fsync=False)

    def tearDown(self):
        self.receiver.close()

    def test_persist_before_ack(self):
        def broken(*args, **kwargs):
            raise StorageError('disk full')
        self.receiver.journal.append = broken
        answer = self.receiver.receive('wifi', wire.encode_summary(event(), 1), 0.0)
        self.assertIsNone(answer)
        self.assertEqual(self.receiver.stats['accepted'], 0)

    def test_duplicate_reacks_without_display(self):
        frame = wire.encode_summary(event(), 1)
        first = wire.decode(self.receiver.receive('wifi', frame, 0.0))
        second = wire.decode(self.receiver.receive('4g', frame, 0.1))
        self.assertEqual(first['kind'], 'ack')
        self.assertEqual(second['kind'], 'ack')
        self.assertEqual(self.receiver.stats['duplicate'], 1)
        self.assertEqual(len(self.receiver.display()), 1)

    def test_old_version_does_not_rollback(self):
        # 先到 v2（中途接入），再补到一封从没见过的 v1：只归档，不改展示状态。
        self.receiver.receive('wifi', wire.encode_summary(event(2, 'review'), 1), 0.0)
        ack = wire.decode(self.receiver.receive('wifi', wire.encode_summary(event(1), 2), 0.1))
        self.assertEqual(self.receiver.display()[0]['version'], 2)
        self.assertEqual(self.receiver.display()[0]['state'], 'review')
        self.assertEqual(ack['version'], 1)
        self.assertEqual(self.receiver.stats['superseded'], 1)
        # 已经见过的 v1 再来一次：算重复，仍然回 ACK，不新增展示。
        self.receiver.receive('wifi', wire.encode_summary(event(1), 3), 0.2)
        self.assertEqual(self.receiver.stats['duplicate'], 1)
        self.assertEqual(len(self.receiver.display()), 1)

    def test_cleared_never_reactivates(self):
        self.receiver.receive('wifi', wire.encode_summary(event(1), 1), 0.0)
        self.receiver.receive('wifi', wire.encode_summary(event(2, 'cleared'), 2), 0.1)
        self.receiver.receive('wifi', wire.encode_summary(event(3, 'suspected'), 3), 0.2)
        self.assertEqual(self.receiver.display()[0]['state'], 'cleared')
        self.assertEqual(self.receiver.stats['reactivation'], 1)

    def test_media_ack_is_separate(self):
        summary_ack = wire.decode(
            self.receiver.receive('wifi', wire.encode_summary(event(), 1), 0.0))
        self.assertEqual(summary_ack['acked_kind'], wire.KIND_SUMMARY)
        media_frame = wire.encode_media(event(), 2, 1, 0, 2, b'a' * 100)
        media_ack = wire.decode(self.receiver.receive('wifi', media_frame, 0.1))
        self.assertEqual(media_ack['kind'], 'media_ack')
        self.assertEqual(self.receiver.stats['media_chunks'], 1)
        self.assertEqual(self.receiver.stats['media_bytes'], 100)

    def test_restart_does_not_duplicate_display(self):
        frame = wire.encode_summary(event(), 1)
        self.receiver.receive('wifi', frame, 0.0)
        self.receiver.close()
        restarted = GroundReceiver(self.root, fsync=False)
        try:
            restarted.receive('wifi', frame, 1.0)
            self.assertEqual(restarted.stats['duplicate'], 1)
            self.assertEqual(len(restarted.display()), 1)
        finally:
            restarted.close()

    def test_media_disk_failure_no_ack(self):
        media_frame = wire.encode_media(event(), 1, 1, 0, 1, b'a' * 10)
        self.receiver.media_dir = os.path.join(self.root, 'missing', 'nested')
        answer = self.receiver.receive('wifi', media_frame, 0.0)
        self.assertIsNone(answer)


if __name__ == '__main__':
    unittest.main()
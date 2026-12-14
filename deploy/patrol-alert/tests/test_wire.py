import unittest

from patrol_alert import wire
from patrol_alert.event import AlertEvent


def sample(**changes):
    values = dict(device_id='yrt-01', event_id=0x1122334455667788, version=3,
                  state='review', sampled_at_ns=1_800_000_000_123_456_789,
                  location_valid=True, lat=36.0671234, lon=120.3826123,
                  bearing_deg=123.45, smoke_pct=88, temp_c=41,
                  confidence_pct=75, media_ref='cam1/a.jpg')
    values.update(changes)
    return AlertEvent(**values)


class SummaryTests(unittest.TestCase):
    def test_roundtrip(self):
        event = sample()
        data = wire.encode_summary(event, 7)
        self.assertEqual(len(data), wire.SIZE_SUMMARY)
        decoded = wire.decode(data)
        self.assertEqual(decoded['kind'], 'summary')
        self.assertEqual(decoded['device_id'], 'yrt-01')
        self.assertEqual(decoded['event_id'], event.event_id)
        self.assertEqual(decoded['version'], 3)
        self.assertEqual(decoded['state'], 'review')
        self.assertEqual(decoded['sampled_at_ns'], event.sampled_at_ns)
        self.assertAlmostEqual(decoded['lat'], event.lat, places=7)
        self.assertAlmostEqual(decoded['lon'], event.lon, places=7)
        self.assertAlmostEqual(decoded['bearing_deg'], 123.45, places=2)
        self.assertEqual(decoded['smoke_pct'], 88)
        self.assertEqual(decoded['temp_c'], 41)
        self.assertTrue(decoded['has_media'])

    def test_fits_lora_budget(self):
        self.assertLessEqual(wire.SIZE_SUMMARY, 96)

    def test_no_location(self):
        event = sample(location_valid=False, lat=None, lon=None, bearing_deg=None)
        decoded = wire.decode(wire.encode_summary(event, 1))
        self.assertFalse(decoded['location_valid'])
        self.assertIsNone(decoded['lat'])
        self.assertIsNone(decoded['bearing_deg'])

    def test_backfill_flag(self):
        decoded = wire.decode(wire.encode_summary(sample(), 1, backfill=True))
        self.assertTrue(decoded['backfill'])

    def test_corrupt_and_truncated(self):
        data = bytearray(wire.encode_summary(sample(), 1))
        data[10] ^= 0xFF
        self.assertIsNone(wire.decode(bytes(data)))
        self.assertIsNone(wire.decode(bytes(data[:-1])))
        self.assertIsNone(wire.decode(b'PA' + bytes(10)))


class AckTests(unittest.TestCase):
    def test_ack_carries_exact_version_and_seq(self):
        event = sample(version=4)
        decoded = wire.decode(wire.encode_ack(event, 77))
        self.assertEqual(decoded['version'], 4)
        self.assertEqual(decoded['seq'], 77)
        self.assertTrue(decoded['persisted'])
        self.assertEqual(len(wire.encode_ack(event, 77)), wire.SIZE_ACK)

    def test_media_ack(self):
        event = sample()
        decoded = wire.decode(wire.encode_media_ack(event, 2, 5, 88))
        self.assertEqual(decoded['media_seq'], 2)
        self.assertEqual(decoded['chunk_index'], 5)
        self.assertEqual(decoded['seq'], 88)
        self.assertEqual(len(wire.encode_media_ack(event, 2, 5, 88)), wire.SIZE_MEDIA_ACK)


class MediaTests(unittest.TestCase):
    def test_roundtrip(self):
        event = sample()
        data = wire.encode_media(event, 9, 1, 3, 8, b'x' * 900, last=False, backfill=True)
        decoded = wire.decode(data)
        self.assertEqual(decoded['kind'], 'media')
        self.assertEqual(decoded['chunk_index'], 3)
        self.assertEqual(len(decoded['data']), 900)
        self.assertTrue(decoded['backfill'])
        self.assertFalse(decoded['last'])

    def test_rejects_bad_index(self):
        with self.assertRaises(ValueError):
            wire.encode_media(sample(), 1, 1, 8, 8, b'x')


class DetailTests(unittest.TestCase):
    def test_roundtrip(self):
        event = sample()
        data = wire.encode_detail(event, 2, {'sensor': {'smoke': 0.88}, 'note': '复核中'})
        decoded = wire.decode(data)
        self.assertEqual(decoded['kind'], 'detail')
        self.assertEqual(decoded['payload']['note'], '复核中')

    def test_too_large(self):
        with self.assertRaises(ValueError):
            wire.encode_detail(sample(), 1, {'blob': 'x' * 1000})


class DeviceTests(unittest.TestCase):
    def test_device_bounds(self):
        with self.assertRaises(ValueError):
            AlertEvent(device_id='x' * 17, event_id=1, version=1, state='suspected',
                       sampled_at_ns=1, location_valid=False)


if __name__ == '__main__':
    unittest.main()
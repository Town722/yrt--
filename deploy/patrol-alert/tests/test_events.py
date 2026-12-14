import os
import tempfile
import unittest

from patrol_alert.clock import SimClock
from patrol_alert.event import AlertEvent, EventBook, EventIdAllocator


def event(version=1, state='suspected', **changes):
    values = dict(device_id='yrt-01', event_id=7, version=version, state=state,
                  sampled_at_ns=1000, location_valid=False)
    values.update(changes)
    return AlertEvent(**values)


class EventModelTests(unittest.TestCase):
    def test_versions_only_forward(self):
        first = event(1)
        second = first.next('review')
        self.assertEqual(second.version, 2)
        self.assertEqual(second.state, 'review')
        with self.assertRaises(ValueError):
            second.next('suspected')

    def test_location_required_when_valid(self):
        with self.assertRaises(ValueError):
            AlertEvent(device_id='yrt-01', event_id=1, version=1, state='suspected',
                       sampled_at_ns=1, location_valid=True)


class EventBookTests(unittest.TestCase):
    def setUp(self):
        self.book = EventBook()

    def test_new_then_newer(self):
        self.assertEqual(self.book.accept(event(1))[1], 'new')
        self.assertEqual(self.book.accept(event(2, 'review'))[1], 'newer')
        self.assertEqual(self.book.get(('yrt-01', 7)).version, 2)

    def test_duplicate_and_conflict(self):
        self.book.accept(event(1))
        self.assertEqual(self.book.accept(event(1))[1], 'duplicate')
        self.assertEqual(self.book.accept(event(1, confidence_pct=99))[1], 'version_conflict')

    def test_stale_version_does_not_rollback(self):
        self.book.accept(event(3, 'escalate'))
        accepted, reason = self.book.accept(event(1))
        self.assertFalse(accepted)
        self.assertEqual(reason, 'stale_version')
        self.assertEqual(self.book.get(('yrt-01', 7)).version, 3)

    def test_cleared_is_terminal(self):
        self.book.accept(event(1))
        self.book.accept(event(2, 'cleared'))
        accepted, reason = self.book.accept(event(3, 'suspected'))
        self.assertFalse(accepted)
        self.assertEqual(reason, 'reactivation')
        self.assertEqual(self.book.get(('yrt-01', 7)).state, 'cleared')


class EventIdTests(unittest.TestCase):
    def test_unique_across_restarts(self):
        with tempfile.TemporaryDirectory() as root:
            clock = SimClock()
            first = EventIdAllocator(root, clock)
            ids = {first.next() for _ in range(20)}
            second = EventIdAllocator(root, clock)   # 进程重启：盐变化，计数续上
            ids |= {second.next() for _ in range(20)}
            self.assertEqual(len(ids), 40)

    def test_survives_missing_counter(self):
        with tempfile.TemporaryDirectory() as root:
            clock = SimClock()
            first = EventIdAllocator(root, clock)
            value = first.next()
            os.remove(os.path.join(root, 'event-counter.json'))
            second = EventIdAllocator(root, clock)
            self.assertNotEqual(value, second.next())


if __name__ == '__main__':
    unittest.main()
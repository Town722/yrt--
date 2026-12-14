"""降级时区分实时视频与告警证据：证据暂停待补传，不静默标 failed。"""
import tempfile
import unittest

from patrol_alert.testing import Harness


class MediaEvidenceTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.h = Harness(self.tmp.name, fsync=False)
        self.event, _ = self.h.emit('suspected', media=True)
        self.h.run(0.3)                 # 先让摘要确认，媒体不再被告警抢占
        now = self.h.clock.monotonic()
        stat = self.h.sender.monitor.media['wifi']
        stat.throughput_bps = 300_000
        stat.updated_at = now
        self.h.sender.planner.media.tier = 'video'
        self.h.sender.planner.media.since = now
        self.h.run(0.2)

    def tearDown(self):
        self.h.close()
        self.tmp.cleanup()

    def item(self):
        return self.h.sender.outbox.items[self.event.key + (1,)]

    def degrade(self):
        now = self.h.clock.monotonic()
        stat = self.h.sender.monitor.media['wifi']
        stat.throughput_bps = 20_000
        stat.updated_at = now
        stat.backlog_bytes = 0
        return self.h.sender.tick()

    def test_active_alert_video_is_paused_not_failed(self):
        job = next(j for j in self.item().media if j.kind == 'video')
        self.assertTrue(job.retain)
        before = set(job.failed)
        actions = self.degrade()
        self.assertTrue(job.paused)
        self.assertEqual(job.failed, before)
        self.assertTrue(any(a.get('result') == 'paused_evidence' for a in actions))
        self.assertLess(len(job.acked), job.total_chunks)

    def test_paused_evidence_resumes_with_backfill_flag(self):
        job = next(j for j in self.item().media if j.kind == 'video')
        self.degrade()
        now = self.h.clock.monotonic()
        stat = self.h.sender.monitor.media['wifi']
        stat.throughput_bps = 300_000
        stat.updated_at = now
        self.h.sender.planner.media.tier = 'video'
        self.h.sender.planner.media.since = now
        actions = self.h.sender.tick()
        sent = [a for a in actions if a.get('kind') == 'media' and a.get('result') == 'sent']
        self.assertTrue(sent)
        self.assertTrue(any(a.get('resumed') and a.get('backfill') for a in sent))
        self.assertFalse(job.paused)

    def test_live_video_can_be_abandoned_without_failed(self):
        job = next(j for j in self.item().media if j.kind == 'video')
        job.retain = False
        actions = self.degrade()
        self.assertTrue(job.abandoned)
        self.assertEqual(job.failed, set())
        self.assertTrue(any(a.get('result') == 'abandoned_live' for a in actions))

    def test_old_retained_evidence_is_not_dropped_after_new_version(self):
        item = self.item()
        job = next(j for j in item.media if j.kind == 'video')
        self.h.emit('review', media=False)
        self.h.emit('cleared', media=False)
        chosen = self.h.sender._media_candidates('video', self.h.clock.monotonic())
        self.assertIn((item, job), chosen,
                      '旧版本保留的告警证据不能因最新版无媒体而消失')

    def test_pending_evidence_expiry_is_explicit(self):
        item = self.item()
        job = next(j for j in item.media if j.kind == 'video')
        job.paused = True
        item.acked.clear()
        item.acked_wall.clear()
        item.deadline_mono = self.h.clock.monotonic() - 1
        self.h.sender.outbox.expire(self.h.clock.monotonic())
        self.assertTrue(item.expired)
        self.assertTrue(any(a['kind'] == 'evidence_expired' for a in self.h.sender.alarms),
                        self.h.sender.alarms)


if __name__ == '__main__':
    unittest.main()
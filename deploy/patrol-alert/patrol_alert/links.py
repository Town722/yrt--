"""链路观测：在 v2 的 EWMA + WTR 状态机上补三件事。

1. 把确认分成 `ok / late / lost / unknown` 四种，`local` 单列，不再混为一谈；
2. 媒体侧单独记有效吞吐、积压和新旧程度，未知就按保守降级；
3. 反馈陈旧时只把"结论"标未知，不清空历史（v2 的做法）。
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field

from . import v2_adapter
from .config import LINKS, Policy

OK = 'ok'
LATE = 'late'
LOST = 'lost'
UNKNOWN = 'unknown'
LOCAL = 'local'


@dataclass
class MediaStat:
    throughput_bps: float | None = None
    backlog_bytes: int = 0
    updated_at: float | None = None
    last_ack_at: float | None = None
    sent_bytes: int = 0
    acked_bytes: int = 0
    chunks: int = 0
    probe_failures: int = 0

    def note_ack(self, size, rtt_s, now, alpha):
        # 单块有效吞吐：字节 / (确认往返)，下限 10 ms 防止除零放大。
        sample = size * 8 / max(rtt_s, 0.01)
        self.throughput_bps = (sample if self.throughput_bps is None
                               else (1 - alpha) * self.throughput_bps + alpha * sample)
        self.updated_at = now
        self.last_ack_at = now
        self.acked_bytes += size
        self.chunks += 1
        self.probe_failures = 0

    def fresh(self, now, fresh_s):
        return self.updated_at is not None and now - self.updated_at <= fresh_s

    def can(self, need_bps, now, cap_bytes, fresh_s):
        """有容量 = 吞吐样本新鲜且够用、积压未超上限。未知一律 False。"""
        if not self.fresh(now, fresh_s) or self.throughput_bps is None:
            return False
        return self.throughput_bps >= need_bps and self.backlog_bytes <= cap_bytes


@dataclass
class LinkMonitor:
    policy: Policy = field(default_factory=Policy)
    links: tuple = LINKS

    def __post_init__(self):
        self.paths = {
            name: v2_adapter.new_path(name,
                                      period_s=self.policy.link.period_s,
                                      ack_rto_s=self.policy.link.ack_rto_s,
                                      recover_ok=self.policy.link.recover_ok,
                                      hold_cycles=self.policy.link.hold_cycles)
            for name in self.links
        }
        self.seq = dict.fromkeys(self.links, 0)
        self.last_feedback = -math.inf
        self.first_send = None
        self.seen_feedback = False
        self.awaiting = 0
        self.observations = dict.fromkeys(self.links, 0)
        self.media = {name: MediaStat() for name in self.links}
        self.trace = []

    # ------------------------------------------------------------------ 观测
    def _observe(self, link, outcome, delay, now):
        self.seq[link] += 1
        self.observations[link] += 1
        self.paths[link].observe(self.seq[link], outcome, delay, now)
        if outcome in (OK, LATE):
            self.last_feedback = max(self.last_feedback, now)
            self.seen_feedback = True
        self.trace.append(dict(link=link, outcome=outcome, delay=delay, at=now))

    def observe_ack(self, link, rtt_s, now):
        """应用层持久化确认到达。超过时限但仍在迟到窗口内，记 late。"""
        if rtt_s <= self.policy.link.alert_deadline_s:
            outcome = OK
        elif rtt_s <= self.policy.link.late_window_s:
            outcome = LATE
        else:
            outcome = LOST
        self._observe(link, outcome, rtt_s, now)

    def observe_timeout(self, link, now):
        self._observe(link, UNKNOWN if self.stale(now) else LOST, None, now)

    def observe_local_failure(self, link, now):
        self._observe(link, LOCAL, None, now)

    def note_sent(self, now):
        if self.first_send is None:
            self.first_send = now

    def stale(self, now):
        # 收到过反馈：只有"确实有在途报文却收不到反馈"才算陈旧；链路空闲不算。
        if math.isfinite(self.last_feedback):
            return self.awaiting > 0 and now - self.last_feedback > self.policy.link.feedback_stale_s
        # 从没收到过任何反馈：发过包且超过阈值，就按"反馈通路本身可疑"处理。
        if self.first_send is None:
            return False
        return now - self.first_send > self.policy.link.feedback_stale_s

    # ------------------------------------------------------------------ 视图
    def _state(self, name, now):
        if self.stale(now):
            return 'unknown'
        if self.observations[name] == 0:
            return 'unknown'
        path = self.paths[name]
        if path.up:
            return 'up'
        return 'degraded' if path.tier() <= 1 else 'down'

    def view(self, now):
        result = {}
        for name in self.links:
            path = self.paths[name]
            media = self.media[name]
            result[name] = dict(
                name=name,
                state=self._state(name, now),
                tier=path.tier(),
                timely=round(path.timely, 4),
                loss=round(path.loss, 4),
                srtt_s=path.srtt,
                usable=self._state(name, now) in ('up', 'degraded'),
                feedback_age_s=(None if self.last_feedback == -math.inf
                                else round(now - self.last_feedback, 2)),
                throughput_bps=media.throughput_bps,
                media_fresh=media.fresh(now, self.policy.media.fresh_s),
                backlog_bytes=media.backlog_bytes,
            )
        return result

    def usable(self, now):
        return [name for name in self.links if self._state(name, now) in ('up', 'degraded')]

    def ranked(self, now):
        """按 v2 的 rank 排序：先状态档，再按期率分档，再 SRTT。"""
        order = sorted(self.links, key=lambda name: self.paths[name].rank())
        return order

    def summary_targets(self, now):
        """告警摘要的发送目标。

        - 反馈新鲜：所有可用链路（单路可用也立刻发，不等其他路）；
        - 反馈陈旧：所有链路都发，和 v2 "未知即扩到最大副本"的保守方向一致；
        - 全部判死：返回空，交给本地记录与恢复补传。
        """
        if self.stale(now):
            return list(self.links)
        usable = self.usable(now)
        if not usable and all(count == 0 for count in self.observations.values()):
            return list(self.links)      # 冷启动还没有任何观测，先按保守档发
        return usable

    def media_link(self, need_bps, now):
        """视频/图片只选一条宽带链路；LoRa 永不入选。"""
        candidates = [name for name in self.links
                      if name != 'lora'
                      and self.media[name].can(need_bps, now,
                                               self.policy.media.backlog_cap_bytes,
                                               self.policy.media.fresh_s)]
        if not candidates:
            return None
        return max(candidates, key=lambda name: (self.media[name].throughput_bps,
                                                 -self.paths[name].tier()))

    def probe_link(self, now):
        """没有任何吞吐样本时，用一条"状态可用"的宽带链路做保守探针。"""
        for name in ('wifi', '4g'):
            stat = self.media[name]
            if (self._state(name, now) in ('up', 'degraded')
                    and (stat.throughput_bps is None
                         or not stat.fresh(now, self.policy.media.fresh_s))
                    and stat.probe_failures < 2):
                return name
        return None
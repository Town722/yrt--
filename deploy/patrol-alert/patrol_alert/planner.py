"""发送计划：告警先发、关键摘要冗余、媒体逐级降级。

规则只有四条：
1. 摘要走所有"可用"链路；反馈陈旧时按三路全发（未知就保守），单路可用也立刻发。
2. LoRa 只发摘要，且必须过空口预算；过不了就延后，不挤掉遥控。
3. 媒体先视频、再图片、最后只剩摘要；只选一条宽带链路，回升要观察够久。
4. 有未确认告警时媒体让路，确认后再等一小段恢复。
"""
from __future__ import annotations

from dataclasses import dataclass, field

from .config import Policy, LINKS
from .links import LinkMonitor
from .wire import SIZE_SUMMARY

REASON_LABEL = {
    'up': '链路正常',
    'degraded': '链路降级但可用',
    'feedback_stale': '反馈陈旧，三路保守发送',
    'rate_limited': 'LoRa 限频中，延后',
    'control_reserve': 'LoRa 为遥控预留，延后',
    'frame_too_large': 'LoRa 帧过大',
    'lora_rate_limited': 'LoRa 限频中，延后',
    'lora_control_reserve': 'LoRa 为遥控预留，延后',
    'lora_frame_too_large': 'LoRa 帧过大',
    'all_down': '三路全断，仅本地记录',
    'cold_start': '冷启动，按保守档发送',
}


@dataclass
class Action:
    link: str
    kind: str
    bytes: int
    reason: str
    deferred: bool = False

    def as_dict(self):
        return dict(link=self.link, kind=self.kind, bytes=self.bytes,
                    reason=self.reason, deferred=self.deferred)


@dataclass
class Plan:
    event_key: tuple
    version: int
    actions: list = field(default_factory=list)
    media_tier: str = 'none'
    media_link: str | None = None
    local_only: bool = False
    notes: list = field(default_factory=list)

    def as_dict(self):
        return dict(device_id=self.event_key[0], event_id=self.event_key[1],
                    version=self.version, actions=[a.as_dict() for a in self.actions],
                    media_tier=self.media_tier, media_link=self.media_link,
                    local_only=self.local_only, notes=self.notes)


@dataclass
class MediaPlanner:
    policy: Policy = field(default_factory=Policy)
    tier: str = 'none'
    since: float = 0.0
    paused_until: float = 0.0
    last_alert_at: float = -1e9
    history: list = field(default_factory=list)
    # 升档候选：只有候选档位和候选链路都持续满足条件，才累计 hold 时间。
    candidate_tier: str | None = None
    candidate_link: str | None = None
    candidate_since: float | None = None

    _ORDER = {'none': 0, 'image': 1, 'video': 2}

    def note_alert(self, now):
        self.last_alert_at = now
        self.paused_until = now + self.policy.media.resume_after_alert_s

    def _reset_candidate(self):
        self.candidate_tier = None
        self.candidate_link = None
        self.candidate_since = None

    def decide(self, monitor: LinkMonitor, now, *, alert_pending):
        """返回 (tier, link, reason)。tier 只会按 视频→图片→摘要 逐级降。"""
        if alert_pending or now < self.paused_until:
            self._set('none', now, 'alert_preempts_media')
            self._reset_candidate()
            return 'none', None, 'alert_preempts_media'
        video_link = monitor.media_link(self.policy.media.video_min_bps, now)
        image_link = monitor.media_link(self.policy.media.image_min_bps, now)
        if not video_link and not image_link:
            # 还没有吞吐样本时先发一张图当探针：这是"未知就保守降级"，不是放开视频。
            probe = monitor.probe_link(now)
            if probe:
                self._set('image', now, 'probe')
                self._reset_candidate()
                return 'image', probe, 'probe'
        desired, link = ('video', video_link) if video_link else (
            ('image', image_link) if image_link else ('none', None))
        current = self.tier
        if self._ORDER[desired] < self._ORDER[current]:
            self._set(desired, now, 'degrade')
            self._reset_candidate()
            return desired, link, 'degrade'
        if self._ORDER[desired] > self._ORDER[current]:
            if current == 'none' and desired == 'video' and image_link:
                # 先回到图片档，视频档另行计时，避免"要么 4K 要么什么都没有"。
                self._set('image', now, 'step_image')
                self.candidate_tier = 'video'
                self.candidate_link = video_link
                self.candidate_since = now
                return 'image', image_link, 'recover_hold'
            if desired != 'video':
                # 图片档是降级基线，不做 10 s 迟滞；这里只处理视频升档。
                self._set(desired, now, 'recover')
                self._reset_candidate()
                return desired, link, 'recover'
            if (self.candidate_tier != 'video' or self.candidate_link != video_link
                    or self.candidate_since is None):
                # 候选链路变了或质量档刚刚变化，重新计时。
                self.candidate_tier = 'video'
                self.candidate_link = video_link
                self.candidate_since = now
                return current, monitor.media_link(
                    self.policy.media.image_min_bps, now), 'recover_hold'
            if now - self.candidate_since < self.policy.media.recover_hold_s:
                return current, monitor.media_link(
                    self.policy.media.image_min_bps, now), 'recover_hold'
            self._set('video', now, 'recover')
            self._reset_candidate()
            return 'video', video_link, 'recover'
        self._reset_candidate()
        return current, link, 'hold'

    def _set(self, tier, now, cause):
        if tier != self.tier:
            self.history.append(dict(at=now, **{'from': self.tier, 'to': tier, 'cause': cause}))
            self.tier = tier
            self.since = now


class AlertPlanner:
    def __init__(self, policy=None, routing='fusion'):
        self.policy = policy or Policy()
        self.routing = routing
        self.media = MediaPlanner(self.policy)
        self.plans = 0

    def _targets(self, monitor: LinkMonitor, now):
        """消融用：同一持久化/重传/补传下，只替换摘要选路策略。

        fusion 保持多路冗余；fixed 按固定链路顺序选一条；v2 按 Path.rank()
        选一条。三者仍共用 AlertSender 的队列、重试、恢复和证据逻辑。
        """
        if self.routing == 'fusion':
            return monitor.summary_targets(now)
        usable = monitor.usable(now)
        if self.routing == 'fixed':
            for link in LINKS:
                if link in usable:
                    return [link]
            return [LINKS[0]]
        ranked = monitor.ranked(now)
        return [ranked[0]] if ranked else []

    def plan(self, item, monitor: LinkMonitor, lora, now, *, alert_pending, has_media):
        event = item.event
        actions = []
        notes = []
        stale = monitor.stale(now)
        targets = self._targets(monitor, now)
        if not targets:
            notes.append(REASON_LABEL['all_down'])
            self.plans += 1
            return Plan(event.key, event.version, actions, 'none', None, True, notes)
        for link in targets:
            view = monitor.view(now)[link]
            if stale:
                reason = 'feedback_stale'
            elif monitor.observations.get(link, 0) == 0:
                reason = 'cold_start'
            else:
                reason = view['state']
            if link == 'lora':
                wire_bytes = SIZE_SUMMARY
                ok, why = lora.can_send(now, wire_bytes)
                if not ok:
                    lora.defer()
                    actions.append(Action('lora', 'summary', wire_bytes, why, deferred=True))
                    notes.append(REASON_LABEL[why])
                    continue
            actions.append(Action(link, 'summary', SIZE_SUMMARY, reason))
        self.plans += 1
        return Plan(event.key, event.version, actions, self.media.tier, None, False, notes)
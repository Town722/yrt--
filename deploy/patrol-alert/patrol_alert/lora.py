"""LoRa 空口预算：把"能不能发"算成字节、秒和占用率，而不是拍脑袋限速。

9600 8N1 下每字节 10 bit：60 B 摘要的 UART 时间是 62.5 ms；实测 20 B 完整帧
端到端中位 141–188 ms，扣掉 20.8 ms UART，固定开销取 120 ms（下界）。
每发一帧摘要还要回一帧 35 B ACK，半双工下同样占发送端时间，所以一起计入。
"""
from __future__ import annotations

from dataclasses import dataclass, field

from .config import LoraPolicy


@dataclass
class LoraBudget:
    policy: LoraPolicy = field(default_factory=LoraPolicy)
    history: list = field(default_factory=list)   # [(at, wire_bytes)]
    last_sent: float | None = None
    sent_frames: int = 0
    sent_bytes: int = 0
    deferred: int = 0

    def uart_s(self, wire_bytes):
        return wire_bytes * self.policy.bits_per_byte / self.policy.baud

    def airtime_s(self, wire_bytes, *, count_ack=True):
        total = wire_bytes + (self.policy.ack_bytes if count_ack else 0)
        return self.uart_s(total) + self.policy.fixed_overhead_s

    def _trim(self, now):
        cutoff = now - self.policy.window_s
        self.history = [item for item in self.history if item[0] >= cutoff]

    def used_s(self, now):
        self._trim(now)
        return sum(self.airtime_s(size) for _, size in self.history)

    def allowed_s(self):
        return self.policy.window_s * (1 - self.policy.reserve_ratio)

    def can_send(self, now, wire_bytes):
        if wire_bytes > self.policy.max_frame_bytes:
            return False, 'frame_too_large'
        if self.last_sent is not None and now - self.last_sent < self.policy.min_interval_s:
            return False, 'rate_limited'
        if self.used_s(now) + self.airtime_s(wire_bytes) > self.allowed_s():
            return False, 'control_reserve'
        return True, 'ok'

    def note(self, now, wire_bytes):
        self.history.append((now, wire_bytes))
        self.last_sent = now
        self.sent_frames += 1
        self.sent_bytes += wire_bytes
        self._trim(now)

    def defer(self):
        self.deferred += 1

    def usage(self, now, wire_bytes=60):
        used = self.used_s(now)
        window = self.policy.window_s
        return dict(
            wire_bytes=wire_bytes,
            ack_bytes=self.policy.ack_bytes,
            uart_ms=round(1000 * self.uart_s(wire_bytes + self.policy.ack_bytes), 1),
            airtime_s=round(self.airtime_s(wire_bytes), 3),
            limit_hz=round(1 / self.policy.min_interval_s, 2),
            window_s=window,
            used_s=round(used, 3),
            allowed_s=round(self.allowed_s(), 3),
            occupancy_pct=round(100 * used / window, 1),
            reserve_pct=round(100 * self.policy.reserve_ratio, 1),
            frames=self.sent_frames,
            bytes=self.sent_bytes,
            deferred=self.deferred,
            simulated=['fixed_overhead_s', 'reserve_ratio', 'ack_bytes'],
        )
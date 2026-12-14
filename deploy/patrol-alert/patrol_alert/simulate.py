"""本机回环与故障注入：一条链路 = 一个单向队列 + 可选的反向故障。

只模拟三件会影响决策的事：传播时延、串行化（有效吞吐）、丢包；外加"本机写失败"
与"反向 ACK 不通"。不模拟射频、调制或距离，避免把某次外场实验拟合进来。
"""
from __future__ import annotations

import heapq
import random
from dataclasses import dataclass, field


@dataclass
class Profile:
    up: bool = True
    delay_s: float = 0.05
    jitter_s: float = 0.0
    loss: float = 0.0
    bandwidth_bps: float = 200_000.0
    local_error: bool = False
    ack_up: bool = True
    ack_loss: float = 0.0


@dataclass
class SimNetwork:
    clock: object
    seed: int = 20261214
    profiles: dict = field(default_factory=dict)

    def __post_init__(self):
        self.queue = []
        self.counter = 0
        self.busy_up = {}
        self.busy_down = {}
        self.bytes_up = {}
        self.bytes_down = {}
        self.dropped = 0
        self.local_errors = 0
        if not self.profiles:
            self.profiles = {
                'wifi': Profile(delay_s=0.025, jitter_s=0.005, bandwidth_bps=2_000_000),
                '4g': Profile(delay_s=0.08, jitter_s=0.02, bandwidth_bps=300_000),
                'lora': Profile(delay_s=0.18, jitter_s=0.02, bandwidth_bps=960),
            }

    # ------------------------------------------------------------------ 注入
    def configure(self, link, **changes):
        profile = self.profiles[link]
        for key, value in changes.items():
            if not hasattr(profile, key):
                raise KeyError(key)
            setattr(profile, key, value)

    def profile(self, link):
        return self.profiles[link]

    # ------------------------------------------------------------------ 发送
    def send(self, link, data):
        profile = self.profiles[link]
        if not profile.up:
            self.dropped += 1
            return False
        if profile.local_error:
            self.local_errors += 1
            return False
        self.bytes_up[link] = self.bytes_up.get(link, 0) + len(data)
        self._schedule(link, data, profile, direction='up')
        return True

    def send_back(self, link, data):
        profile = self.profiles[link]
        if not profile.up or not profile.ack_up:
            self.dropped += 1
            return False
        if profile.local_error:
            self.local_errors += 1
            return False
        self.bytes_down[link] = self.bytes_down.get(link, 0) + len(data)
        self._schedule(link, data, profile, direction='down')
        return True

    def _schedule(self, link, data, profile, direction):
        now = self.clock.monotonic()
        if direction == 'up':
            if not profile.up:
                self.dropped += 1
                return
            loss, busy = profile.loss, self.busy_up
        else:
            if not profile.up or not profile.ack_up:
                self.dropped += 1
                return
            loss, busy = profile.ack_loss, self.busy_down
        # 丢包/抖动由 seed + 链路 + 方向 + 时间决定，不依赖某个策略发了多少包。
        # 这样同一时刻的外部故障轨迹对所有策略一致，策略差异只来自决策。
        fault = random.Random(f'{self.seed}|{link}|{direction}|{now:.6f}')
        if fault.random() < loss:
            self.dropped += 1
            return
        start = max(now, busy.get(link, now))
        serial = len(data) * 8 / max(1.0, profile.bandwidth_bps)
        finish = start + profile.delay_s + serial
        if profile.jitter_s:
            finish += fault.uniform(0, profile.jitter_s)
        busy[link] = finish
        self.counter += 1
        heapq.heappush(self.queue, (finish, self.counter, direction, link, data))

    # ------------------------------------------------------------------ 收取
    def poll(self, now=None):
        now = self.clock.monotonic() if now is None else now
        ready = []
        while self.queue and self.queue[0][0] <= now:
            finish, _, direction, link, data = heapq.heappop(self.queue)
            ready.append(dict(direction=direction, link=link, data=data, at=finish))
        return ready

    def pending(self):
        return len(self.queue)

    def stats(self):
        return dict(bytes_up=dict(self.bytes_up), bytes_down=dict(self.bytes_down),
                    dropped=self.dropped, local_errors=self.local_errors,
                    pending=len(self.queue))
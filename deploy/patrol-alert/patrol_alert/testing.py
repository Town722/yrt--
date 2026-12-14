"""测试与演示共用的小工具：统一事件构造、推进和统计口径。"""
from __future__ import annotations

import os

from .clock import SimClock
from .config import DEFAULTS
from .event import AlertEvent
from .loopback import Loopback


class Harness:
    def __init__(self, root, *, seed=20261214, policy=DEFAULTS, fsync=False,
                 profiles=None, clock=None):
        self.root = root
        self.clock = clock or SimClock()
        self.world = Loopback(root, self.clock, policy, seed=seed, profiles=profiles,
                              fsync=fsync)
        self.event_id = 0x5A5A000000000001
        self.version = 0
        self.actions = []
        self.steps = 0

    @property
    def sender(self):
        return self.world.sender

    @property
    def receiver(self):
        return self.world.receiver

    @property
    def net(self):
        return self.world.net

    def emit(self, state, *, version=None, location=True, media=False, **changes):
        self.version = (self.version + 1) if version is None else version
        event = AlertEvent(
            device_id=changes.pop('device_id', 'yrt-01'),
            event_id=changes.pop('event_id', self.event_id),
            version=self.version,
            state=state,
            sampled_at_ns=changes.pop('sampled_at_ns', self.clock.wall_ns()),
            location_valid=location,
            lat=changes.pop('lat', 36.0671 if location else None),
            lon=changes.pop('lon', 120.3826 if location else None),
            bearing_deg=changes.pop('bearing_deg', 45.0 if location else None),
            smoke_pct=changes.pop('smoke_pct', 72),
            temp_c=changes.pop('temp_c', 38),
            confidence_pct=changes.pop('confidence_pct', 80),
            media_ref=changes.pop('media_ref', 'cam1/synthetic.jpg' if media else None),
            **changes)
        result = self.sender.submit(event)
        return event, result

    def tick(self):
        actions = self.world.tick()
        self.actions.extend(actions)
        self.steps += 1
        return actions

    def run(self, seconds, step=0.05):
        end = self.clock.monotonic() + seconds
        batch = []
        while self.clock.monotonic() + 1e-9 < end:
            batch.extend(self.tick())
            self.clock.advance(min(step, end - self.clock.monotonic()))
        self.world.pump()
        return batch

    def confirmations(self):
        return self.sender.confirmations()

    def latency(self, version):
        for row in self.confirmations():
            if row['version'] == version:
                return row['latency_s']
        return None

    def display(self):
        return self.receiver.display()

    def received_bytes(self, link):
        return self.net.stats()['bytes_up'].get(link, 0)

    def close(self):
        self.world.close()


def make_root(base, name):
    path = os.path.join(base, name)
    os.makedirs(path, exist_ok=True)
    return path
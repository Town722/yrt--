"""本机回环世界：发送端、注入网络、地面站三者用同一个 SimClock 推进。"""
from __future__ import annotations

import os

from .config import DEFAULTS
from .receiver import GroundReceiver
from .sender import AlertSender
from .simulate import SimNetwork


class Loopback:
    def __init__(self, root, clock, policy=DEFAULTS, *, seed=20261214, profiles=None,
                 fsync=True, vehicle_root=None, ground_root=None):
        self.root = root
        self.clock = clock
        self.policy = policy
        self.net = SimNetwork(clock, seed=seed, profiles=profiles or {})
        self.receiver = GroundReceiver(ground_root or os.path.join(root, 'ground'),
                                       policy, fsync=fsync)
        self.sender = AlertSender(vehicle_root or os.path.join(root, 'vehicle'),
                                  clock, self.net, policy, fsync=fsync)
        self.acks = 0
        self.ground_packets = 0

    def pump(self):
        now = self.clock.monotonic()
        for packet in self.net.poll(now):
            if packet['direction'] == 'up':
                self.ground_packets += 1
                answer = self.receiver.receive(packet['link'], packet['data'], packet['at'])
                if answer:
                    self.net.send_back(packet['link'], answer)
            else:
                self.acks += 1
                self.sender.on_packet(packet['link'], packet['data'], packet['at'])

    def tick(self):
        self.pump()
        actions = self.sender.tick(self.clock.monotonic())
        self.pump()
        return actions

    def advance(self, seconds, step=0.1, on_tick=None):
        end = self.clock.monotonic() + seconds
        steps = []
        while self.clock.monotonic() + 1e-9 < end:
            actions = self.tick()
            steps.append(actions)
            if on_tick:
                on_tick(self.clock.monotonic(), actions)
            self.clock.advance(min(step, end - self.clock.monotonic()))
        self.pump()
        return steps

    def close(self):
        self.sender.close()
        self.receiver.close()
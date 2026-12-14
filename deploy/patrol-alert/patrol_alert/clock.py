"""可注入时钟。业务里所有超时都用单调时钟；只有跨重启的年龄估算才用墙钟。"""
from __future__ import annotations

import os
import secrets
import time


class Clock:
    """时钟接口。测试与演示换成 SimClock，不依赖真实等待。"""

    def monotonic(self) -> float:
        raise NotImplementedError

    def wall_ns(self) -> int:
        raise NotImplementedError

    @property
    def boot_id(self) -> str:
        raise NotImplementedError


class SystemClock(Clock):
    """真实时钟。boot_id 是进程级随机串：进程重启即换，用来重建计时与区分事件 ID。"""

    def __init__(self):
        self._boot = secrets.token_hex(8)
        self._offset = 0.0

    def monotonic(self) -> float:
        return time.monotonic() + self._offset

    def wall_ns(self) -> int:
        return time.time_ns()

    @property
    def boot_id(self):
        return self._boot


class SimClock(Clock):
    """确定性时钟。所有测试与演示用它，时间只随 advance() 前进。"""

    def __init__(self, start: float = 0.0, wall_ns: int = 1_800_000_000_000_000_000,
                 boot_id: str = 'sim-boot-1'):
        self._mono = float(start)
        self._wall = int(wall_ns)
        self._boot = boot_id
        self._origin_wall = int(wall_ns)

    def monotonic(self) -> float:
        return self._mono

    def wall_ns(self) -> int:
        return self._wall

    @property
    def boot_id(self):
        return self._boot

    def advance(self, seconds: float):
        if seconds < 0:
            raise ValueError('时间不能倒流')
        self._mono += seconds
        self._wall += int(seconds * 1e9)
        return self._mono

    def restart(self, boot_id: str | None = None):
        """模拟进程重启：单调时钟归零，墙钟继续走。"""
        self._mono = 0.0
        self._boot = boot_id or ('sim-boot-' + secrets.token_hex(3))


def boot_marker():
    """Linux 上优先用内核 boot_id；其它平台退回进程随机串。"""
    try:
        with open('/proc/sys/kernel/random/boot_id', encoding='ascii') as stream:
            return stream.read().strip()
    except OSError:
        return os.urandom(8).hex()
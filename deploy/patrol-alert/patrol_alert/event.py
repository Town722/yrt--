"""告警事件模型、事件 ID 分配、幂等状态簿。"""
from __future__ import annotations

import json
import os
import secrets
from dataclasses import dataclass, replace

STATES = ('suspected', 'review', 'escalate', 'cleared')
STATE_ORDER = {name: index for index, name in enumerate(STATES, start=1)}
STATE_LABEL = {'suspected': '疑似', 'review': '复核', 'escalate': '升级', 'cleared': '解除'}


class StorageError(OSError):
    """持久化失败，必须显式告警，不能静默降级。"""


@dataclass(frozen=True)
class AlertEvent:
    device_id: str
    event_id: int
    version: int
    state: str
    sampled_at_ns: int
    location_valid: bool
    lat: float | None = None
    lon: float | None = None
    bearing_deg: float | None = None
    smoke_pct: int = 0
    temp_c: int = 0
    confidence_pct: int = 0
    media_ref: str | None = None

    def __post_init__(self):
        if not self.device_id or len(self.device_id.encode('ascii', 'strict')) > 16:
            raise ValueError('device_id 必须是 1–16 字节 ASCII')
        if not 0 < self.event_id < 2 ** 64:
            raise ValueError('event_id 必须是 64 位正整数')
        if not 1 <= self.version <= 0xFFFF:
            raise ValueError('version 必须在 1–65535')
        if self.state not in STATE_ORDER:
            raise ValueError(f'未知状态: {self.state}')
        if self.sampled_at_ns <= 0:
            raise ValueError('sampled_at_ns 必须是正数')
        if not 0 <= self.smoke_pct <= 100 or not 0 <= self.confidence_pct <= 100:
            raise ValueError('百分比必须在 0–100')
        if not -128 <= self.temp_c <= 127:
            raise ValueError('温度按 int8 编码，必须在 -128–127 ℃')
        if self.location_valid:
            if self.lat is None or self.lon is None:
                raise ValueError('位置有效时必须给经纬度')
            if not -90 <= self.lat <= 90 or not -180 <= self.lon <= 180:
                raise ValueError('经纬度越界')
        if self.bearing_deg is not None and not 0 <= self.bearing_deg < 360:
            raise ValueError('方位角必须在 0–360 度')
        if self.media_ref is not None and len(self.media_ref.encode('utf-8')) > 120:
            raise ValueError('媒体引用过长')

    @property
    def key(self):
        return self.device_id, self.event_id

    def next(self, state, **changes):
        """生成同一事件的下一版本；版本号由调用方推进，状态只能前进。"""
        if STATE_ORDER[state] < STATE_ORDER[self.state]:
            raise ValueError('状态不能回退')
        return replace(self, version=self.version + 1, state=state, **changes)

    def record(self):
        return dict(device_id=self.device_id, event_id=self.event_id, version=self.version,
                    state=self.state, sampled_at_ns=self.sampled_at_ns,
                    location_valid=self.location_valid, lat=self.lat, lon=self.lon,
                    bearing_deg=self.bearing_deg, smoke_pct=self.smoke_pct,
                    temp_c=self.temp_c, confidence_pct=self.confidence_pct,
                    media_ref=self.media_ref)

    @classmethod
    def from_record(cls, row):
        return cls(**{k: row[k] for k in (
            'device_id', 'event_id', 'version', 'state', 'sampled_at_ns', 'location_valid',
            'lat', 'lon', 'bearing_deg', 'smoke_pct', 'temp_c', 'confidence_pct', 'media_ref')})

    def summary(self):
        place = ('%.6f,%.6f' % (self.lat, self.lon)) if self.location_valid else '无定位'
        return (f'{self.device_id} 事件{self.event_id:016x} v{self.version} '
                f'{STATE_LABEL[self.state]} 采样{self.sampled_at_ns} 车辆{place} '
                f'烟{self.smoke_pct}% 温{self.temp_c}℃ 置信{self.confidence_pct}%')


class EventIdAllocator:
    """跨重启唯一：4 B 秒级时间 + 2 B 持久计数 + 2 B 进程盐。

    计数落盘且 fsync；计数文件损坏或写失败时退化为随机 16 位并显式告警，
    宁可牺牲"严格递增"也不阻塞报警。
    """

    def __init__(self, directory, clock, *, on_error=None):
        self.path = os.path.join(directory, 'event-counter.json')
        self.clock = clock
        self.salt = secrets.randbits(16)
        self.counter = 0
        self.on_error = on_error
        os.makedirs(directory, exist_ok=True)
        try:
            with open(self.path, encoding='utf-8') as stream:
                payload = json.load(stream)
            self.counter = int(payload.get('counter', 0))
        except (OSError, ValueError, TypeError):
            self.counter = 0

    def _persist(self):
        temporary = self.path + '.tmp'
        with open(temporary, 'w', encoding='utf-8') as stream:
            json.dump({'counter': self.counter}, stream)
            stream.flush()
            os.fsync(stream.fileno())
        os.replace(temporary, self.path)
        try:
            handle = os.open(os.path.dirname(self.path) or '.', os.O_RDONLY)
            try:
                os.fsync(handle)
            finally:
                os.close(handle)
        except OSError:
            pass

    def next(self, wall_ns=None):
        seconds = int((wall_ns if wall_ns is not None else self.clock.wall_ns()) // 1_000_000_000)
        salt = self.salt
        self.counter += 1
        try:
            self._persist()
        except OSError as error:
            salt = secrets.randbits(16)
            if self.on_error:
                self.on_error(f'事件计数落盘失败，改用随机盐: {error}')
        value = ((seconds & 0xFFFFFFFF) << 32) | ((self.counter & 0xFFFF) << 16) | salt
        if not value:
            value = 1
        return value


class EventBook:
    """地面站/车辆共用的"最新状态"簿：幂等、不回退、解除后不可复活。"""

    def __init__(self):
        self.latest = {}
        self.rejected = {'stale_version': 0, 'state_regression': 0,
                         'reactivation': 0, 'version_conflict': 0, 'duplicate': 0}

    def get(self, key):
        return self.latest.get(key)

    def accept(self, event: AlertEvent):
        """返回 (是否更新, 原因)。原因取值：new / newer / duplicate / 各类拒绝。"""
        current = self.latest.get(event.key)
        if current is None:
            if event.version != 1:
                # 允许中途接入时从任意版本开始，但记一笔，便于排查丢档。
                self.latest[event.key] = event
                return True, 'new_late_join'
            self.latest[event.key] = event
            return True, 'new'
        if event.version < current.version:
            self.rejected['stale_version'] += 1
            return False, 'stale_version'
        if event.version == current.version:
            if event.record() == current.record():
                self.rejected['duplicate'] += 1
                return False, 'duplicate'
            self.rejected['version_conflict'] += 1
            return False, 'version_conflict'
        if current.state == 'cleared':
            self.rejected['reactivation'] += 1
            return False, 'reactivation'
        if STATE_ORDER[event.state] < STATE_ORDER[current.state]:
            self.rejected['state_regression'] += 1
            return False, 'state_regression'
        self.latest[event.key] = event
        return True, 'newer'

    def snapshot(self):
        return sorted(self.latest.values(), key=lambda e: (e.device_id, e.event_id))
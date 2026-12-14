"""告警融合通信的线格式：固定二进制头 + CRC32。

三种载荷：
- SUMMARY 60 B：三链路都能装下（LoRa 单帧上限 96 B），任何告警至少走这一种。
- DETAIL 40+len：桥/4G 上的补充说明（传感器原文、媒体引用），LoRa 不发。
- MEDIA 46+len：媒体分块，只在宽带链路，LoRa 由策略层硬性禁止。

ACK 是 39 B，携带 device/event/version、被确认的载荷类型，以及被确认帧的发送序号
（seq）。版本号原样回显，seq 让发送端能把确认精确关联到某一次发送；旧 ACK 既
不能确认新版本，也不能用旧 RTT 去更新新一次重试的估计。
"""
from __future__ import annotations

import json
import struct
import zlib

from .event import STATE_ORDER

MAGIC = b'PA'
KIND_SUMMARY = 1
KIND_DETAIL = 2
KIND_MEDIA = 3
KIND_ACK = 9
KIND_MEDIA_ACK = 10
KIND_NAMES = {KIND_SUMMARY: 'summary', KIND_DETAIL: 'detail',
              KIND_MEDIA: 'media', KIND_ACK: 'ack', KIND_MEDIA_ACK: 'media_ack'}

FLAG_LOCATION = 0x01
FLAG_BACKFILL = 0x02
FLAG_HAS_MEDIA = 0x04
FLAG_ESCALATED = 0x08
FLAG_PERSISTED = 0x01

INVALID_LAT = -(2 ** 31)
INVALID_BEARING = 0xFFFF
MAX_DETAIL = 900
MAX_MEDIA_CHUNK = 1200

_SUMMARY = struct.Struct('!2sBBI16sQHBQiiHbBB')       # 56 + CRC
_DETAIL_HEAD = struct.Struct('!2sBBI16sQHH')          # 36 + payload + CRC
_ACK = struct.Struct('!2sBB16sQHBI')                   # 35 + CRC
_MEDIA_HEAD = struct.Struct('!2sBBI16sQHHHHH')         # 42 + payload + CRC
_MEDIA_ACK = struct.Struct('!2sBB16sQHHHI')             # 38 + CRC

SIZE_SUMMARY = _SUMMARY.size + 4
SIZE_ACK = _ACK.size + 4
SIZE_MEDIA_ACK = _MEDIA_ACK.size + 4


def _crc(payload):
    return zlib.crc32(payload) & 0xFFFFFFFF


def _device_bytes(device_id):
    raw = device_id.encode('ascii')
    if not 1 <= len(raw) <= 16:
        raise ValueError('device_id 长度必须是 1–16 字节')
    return raw.ljust(16, b'\0')


def _device_text(raw):
    return raw.rstrip(b'\0').decode('ascii', errors='replace')


def _seal(body):
    return body + struct.pack('!I', _crc(body))


def encode_summary(event, seq, *, backfill=False):
    flags = 0
    if event.location_valid:
        flags |= FLAG_LOCATION
    if backfill:
        flags |= FLAG_BACKFILL
    if event.media_ref:
        flags |= FLAG_HAS_MEDIA
    if event.state == 'escalate':
        flags |= FLAG_ESCALATED
    lat = round(event.lat * 1e7) if event.location_valid else INVALID_LAT
    lon = round(event.lon * 1e7) if event.location_valid else INVALID_LAT
    bearing = (round(event.bearing_deg * 100) % 36000
               if event.bearing_deg is not None else INVALID_BEARING)
    body = _SUMMARY.pack(MAGIC, KIND_SUMMARY, flags, seq & 0xFFFFFFFF,
                         _device_bytes(event.device_id), event.event_id, event.version,
                         STATE_ORDER[event.state], event.sampled_at_ns, lat, lon,
                         bearing, event.temp_c, event.smoke_pct, event.confidence_pct)
    return _seal(body)


def encode_detail(event, seq, payload, *, backfill=False):
    raw = json.dumps(payload, ensure_ascii=False, separators=(',', ':')).encode('utf-8')
    if len(raw) > MAX_DETAIL:
        raise ValueError(f'详情超过 {MAX_DETAIL} 字节')
    flags = FLAG_BACKFILL if backfill else 0
    head = _DETAIL_HEAD.pack(MAGIC, KIND_DETAIL, flags, seq & 0xFFFFFFFF,
                             _device_bytes(event.device_id), event.event_id,
                             event.version, len(raw))
    return _seal(head + raw)


def encode_ack(event, seq, *, persisted=True, backfill=False, acked_kind=KIND_SUMMARY):
    flags = (FLAG_PERSISTED if persisted else 0) | (FLAG_BACKFILL if backfill else 0)
    body = _ACK.pack(MAGIC, KIND_ACK, flags, _device_bytes(event.device_id),
                     event.event_id, event.version, acked_kind, seq & 0xFFFFFFFF)
    return _seal(body)


def encode_media(event, seq, media_seq, chunk_index, total, data, *, last=False, backfill=False):
    if not 0 < len(data) <= MAX_MEDIA_CHUNK:
        raise ValueError('媒体分块长度非法')
    if not (0 <= chunk_index < total):
        raise ValueError('媒体分块序号越界')
    flags = 0x01 if last else 0
    if backfill:
        flags |= FLAG_BACKFILL
    head = _MEDIA_HEAD.pack(MAGIC, KIND_MEDIA, flags, seq & 0xFFFFFFFF,
                            _device_bytes(event.device_id), event.event_id, event.version,
                            media_seq, chunk_index, total, len(data))
    return _seal(head + data)


def encode_media_ack(event, media_seq, chunk_index, seq, *, persisted=True, backfill=False):
    flags = (FLAG_PERSISTED if persisted else 0) | (FLAG_BACKFILL if backfill else 0)
    body = _MEDIA_ACK.pack(MAGIC, KIND_MEDIA_ACK, flags, _device_bytes(event.device_id),
                           event.event_id, event.version, media_seq, chunk_index,
                           seq & 0xFFFFFFFF)
    return _seal(body)


def _unpack(header, data):
    if len(data) != header.size + 4:
        return None
    body, crc = data[:-4], struct.unpack('!I', data[-4:])[0]
    if _crc(body) != crc:
        return None
    try:
        return header.unpack(body)
    except struct.error:
        return None


def decode(data):
    """返回 dict 或 None。None 表示长度、魔数或 CRC 不合法。"""
    if len(data) < 6 or data[:2] != MAGIC:
        return None
    kind = data[2]
    if kind == KIND_SUMMARY:
        fields = _unpack(_SUMMARY, data)
        if not fields:
            return None
        (_, _, flags, seq, device, event_id, version, state_code,
         sampled_at_ns, lat, lon, bearing, temp, smoke, confidence) = fields
        if state_code not in (1, 2, 3, 4):
            return None
        location_valid = bool(flags & FLAG_LOCATION)
        if location_valid and (lat == INVALID_LAT or lon == INVALID_LAT):
            return None
        return dict(kind='summary', flags=flags, seq=seq, device_id=_device_text(device),
                    event_id=event_id, version=version,
                    state=('suspected', 'review', 'escalate', 'cleared')[state_code - 1],
                    sampled_at_ns=sampled_at_ns, location_valid=location_valid,
                    lat=None if not location_valid else lat / 1e7,
                    lon=None if not location_valid else lon / 1e7,
                    bearing_deg=None if bearing == INVALID_BEARING else bearing / 100,
                    temp_c=temp, smoke_pct=smoke, confidence_pct=confidence,
                    backfill=bool(flags & FLAG_BACKFILL),
                    has_media=bool(flags & FLAG_HAS_MEDIA))
    if kind == KIND_DETAIL:
        if len(data) < _DETAIL_HEAD.size + 4:
            return None
        body, crc = data[:-4], struct.unpack('!I', data[-4:])[0]
        if _crc(body) != crc:
            return None
        header = body[:_DETAIL_HEAD.size]
        try:
            _, _, flags, seq, device, event_id, version, length = _DETAIL_HEAD.unpack(header)
        except struct.error:
            return None
        raw = body[_DETAIL_HEAD.size:]
        if len(raw) != length or length > MAX_DETAIL:
            return None
        try:
            payload = json.loads(raw.decode('utf-8'))
        except (UnicodeDecodeError, ValueError):
            return None
        return dict(kind='detail', flags=flags, seq=seq, device_id=_device_text(device),
                    event_id=event_id, version=version, payload=payload,
                    backfill=bool(flags & FLAG_BACKFILL))
    if kind == KIND_MEDIA:
        if len(data) < _MEDIA_HEAD.size + 5:
            return None
        body, crc = data[:-4], struct.unpack('!I', data[-4:])[0]
        if _crc(body) != crc:
            return None
        try:
            (_, _, flags, seq, device, event_id, version, media_seq,
             chunk_index, total, length) = _MEDIA_HEAD.unpack(body[:_MEDIA_HEAD.size])
        except struct.error:
            return None
        raw = body[_MEDIA_HEAD.size:]
        if len(raw) != length or length > MAX_MEDIA_CHUNK or not 0 <= chunk_index < total:
            return None
        return dict(kind='media', flags=flags, seq=seq, device_id=_device_text(device),
                    event_id=event_id, version=version, media_seq=media_seq,
                    chunk_index=chunk_index, total=total, data=raw,
                    last=bool(flags & 0x01), backfill=bool(flags & FLAG_BACKFILL))
    if kind == KIND_ACK:
        fields = _unpack(_ACK, data)
        if not fields:
            return None
        _, _, flags, device, event_id, version, acked_kind, seq = fields
        return dict(kind='ack', flags=flags, seq=seq, device_id=_device_text(device),
                    event_id=event_id, version=version, acked_kind=acked_kind,
                    persisted=bool(flags & FLAG_PERSISTED),
                    backfill=bool(flags & FLAG_BACKFILL))
    if kind == KIND_MEDIA_ACK:
        fields = _unpack(_MEDIA_ACK, data)
        if not fields:
            return None
        _, _, flags, device, event_id, version, media_seq, chunk_index, seq = fields
        return dict(kind='media_ack', flags=flags, seq=seq, device_id=_device_text(device),
                    event_id=event_id, version=version, media_seq=media_seq,
                    chunk_index=chunk_index, persisted=bool(flags & FLAG_PERSISTED),
                    backfill=bool(flags & FLAG_BACKFILL))
    return None


def kind_name(kind):
    return KIND_NAMES.get(kind, 'unknown')
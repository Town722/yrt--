"""Authenticated packet, file and LoRa control messages for the ground station."""

import hashlib
import hmac
import json
import os
from pathlib import Path
import secrets
import socket
import struct
import tempfile
import threading
import time


MAGIC = b'YD'
HEADER = struct.Struct('!2sHBQI')
TAG_SIZE = 12
MAX_PAYLOAD = 32768
CHUNK_SIZE = {'lora': 192, 'wifi': 1200, '4g': MAX_PAYLOAD}
LORA_MAX_PAYLOAD = 210
MAX_FILE = 64 * 1024 * 1024
MAX_PACKET = 4096
MAX_NAME = 180
FILE_SIZE = struct.Struct('!I')
CONTROL_SAMPLE = struct.Struct('!8sB4h2B')
CONTROL_MAX_AGE = 0.35
HELLO_PIPELINED = b'2'     # HELLO 载荷带版本字节即为新协议；空载荷保持老协议
COMPACT = struct.Struct('!2sB3s4s11s')      # YD + 'I' + 序号3B + 凭证4B + 输入11B = 21 字节
COMPACT_MARKER = ord('I')


def input_token(key, transfer, sequence):
    """控制帧的通行凭证：双方用配对密钥按 (transfer, sequence) 现场推导，不用交换。"""
    message = b'lora-input' + transfer.to_bytes(8, 'big') + sequence.to_bytes(4, 'big')
    return hmac.digest(key, message, 'sha256')


def encode_compact(key, transfer, sequence, payload):
    """输入帧的瘦身版：21 字节，比完整帧省一半空口时间。"""
    return COMPACT.pack(MAGIC, COMPACT_MARKER, sequence.to_bytes(3, 'big'),
                        input_token(key, transfer, sequence)[:4], payload)

CONTROL_SOCKET = '/run/yrt-remote-control/lora.sock'
START, BLOCK, FINISH, ABORT, ACK = range(1, 6)
HELLO, INPUT, CONTROL_ACK = range(6, 9)


def key_path():
    if os.name == 'nt':
        return Path(os.environ['LOCALAPPDATA']) / 'YRT' / 'data-link.key'
    return Path.home() / '.config' / 'yrt' / 'data-link.key'


def load_key():
    try:
        key = key_path().read_bytes()
    except FileNotFoundError as error:
        raise OSError('请先为电脑和 RK3588 安装地面站数据链路配对密钥。') from error
    if len(key) != 32:
        raise OSError('数据链路配对密钥格式错误。')
    return key


def encode(key, kind, transfer, sequence, payload=b''):
    if len(payload) > MAX_PAYLOAD:
        raise ValueError('数据包超过协议长度限制。')
    body = HEADER.pack(MAGIC, len(payload), kind, transfer, sequence) + payload
    return body + hmac.digest(key, body, 'sha256')[:TAG_SIZE]


def decode(key, wire, maximum=MAX_PAYLOAD):
    if len(wire) < HEADER.size + TAG_SIZE:
        return None
    magic, length, kind, transfer, sequence = HEADER.unpack_from(wire)
    if magic != MAGIC or length > maximum or len(wire) != HEADER.size + length + TAG_SIZE:
        return None
    body = wire[:-TAG_SIZE]
    if not hmac.compare_digest(wire[-TAG_SIZE:], hmac.digest(key, body, 'sha256')[:TAG_SIZE]):
        return None
    return kind, transfer, sequence, body[HEADER.size:]


def take(buffer, key, maximum):
    """Consume one candidate frame. An incomplete frame stays in the buffer."""
    if len(buffer) >= 3 and bytes(buffer[:2]) == MAGIC and buffer[2] == COMPACT_MARKER:
        if len(buffer) < COMPACT.size:
            return False, None
        _, _, sequence, token, body = COMPACT.unpack_from(buffer)
        del buffer[:COMPACT.size]
        return True, (INPUT, None, int.from_bytes(sequence, 'big'), token + body)
    if len(buffer) < HEADER.size:
        return False, None
    length = HEADER.unpack_from(buffer)[1]
    if length > maximum:
        del buffer[:1]
        return True, None
    size = HEADER.size + length + TAG_SIZE
    if len(buffer) < size:
        return False, None
    message = decode(key, buffer[:size], maximum)
    del buffer[:size if message is not None else 1]
    return True, message

class ReplyChannel:
    def __init__(self, conn, link, key):
        self.conn, self.link, self.key = conn, link, key
        self.buffer = bytearray()
        if link == 'lora':
            conn.timeout = 0.035
        else:
            conn.settimeout(0.2)

    def send(self, wire):
        if self.link == 'lora':
            if self.conn.write(wire) != len(wire):
                raise OSError('LoRa 串口写入不完整。')
            self.conn.flush()
        else:
            self.conn.sendall(wire)

    def replies(self):
        try:
            if self.link == 'lora':
                data = self.conn.read(self.conn.in_waiting or 1)
            else:
                data = self.conn.recv(65536)
                if not data:
                    raise OSError('车端数据连接已关闭。')
        except socket.timeout:
            return
        if self.link == 'wifi':
            message = decode(self.key, data, CHUNK_SIZE[self.link])
            if message:
                yield message
            return
        self.buffer.extend(data)
        while self.buffer:
            offset = self.buffer.find(MAGIC)
            if offset < 0:
                del self.buffer[:len(self.buffer) - int(self.buffer[-1:] == MAGIC[:1])]
                return
            del self.buffer[:offset]
            maximum = LORA_MAX_PAYLOAD if self.link == 'lora' else MAX_PAYLOAD
            complete, message = take(self.buffer, self.key, maximum)
            if not complete:
                return
            if message:
                yield message

    def exchange(self, kind, transfer, sequence, payload, reply_kind, stop,
                 timeout=1.5, attempts=4):
        wire = encode(self.key, kind, transfer, sequence, payload)
        for _ in range(attempts):
            if stop.is_set():
                raise InterruptedError('已取消。')
            self.send(wire)
            deadline = time.monotonic() + timeout
            while time.monotonic() < deadline and not stop.is_set():
                for message in self.replies():
                    if message[:3] == (reply_kind, transfer, sequence):
                        if reply_kind == ACK and message[3][:1] != b'\x00':
                            raise OSError(message[3][1:].decode('utf-8', 'replace'))
                        return message[3]
        if stop.is_set():
            raise InterruptedError('已取消。')
        raise TimeoutError('等待车端确认超时。')


def upload(channel, source, size, name, packet, stop, progress):
    limit = MAX_PACKET if packet else MAX_FILE
    if not 0 <= size <= limit or (packet and not size):
        raise ValueError(f'数据长度须在允许范围内（最多 {limit:,} 字节）。')
    filename = name.encode('utf-8')
    if not packet and not 0 < len(filename) <= MAX_NAME:
        raise ValueError('文件名太长，请缩短后重新选择。')
    transfer = secrets.randbits(64)
    sequence = 0
    digest = hashlib.sha256()
    try:
        channel.exchange(START, transfer, sequence, bytes([packet]) + FILE_SIZE.pack(size) + filename, ACK, stop)
        sent = 0
        while sent < size:
            chunk = source.read(min(size - sent, CHUNK_SIZE[channel.link]))
            if not chunk:
                raise OSError('文件长度在传输期间发生变化。')
            digest.update(chunk)
            sequence += 1
            channel.exchange(BLOCK, transfer, sequence, chunk, ACK, stop)
            sent += len(chunk)
            progress(sent, size)
        if source.read(1):
            raise OSError('文件长度在传输期间发生变化。')
        response = channel.exchange(FINISH, transfer, sequence + 1, digest.digest(), ACK, stop)
        return response[1:].decode('utf-8')
    except (OSError, ValueError):
        try:
            channel.send(encode(channel.key, ABORT, transfer, sequence + 1))
        except OSError:
            pass
        raise


class Incoming:
    def __init__(self, directory):
        self.directory = Path(directory)
        self.active = {}
        self.replies = {}
        self.lock = threading.Lock()

    def discard(self, identity):
        item = self.active.pop(identity, None)
        if item:
            item['file'].close()

    def prune(self):
        with self.lock:
            cutoff = time.monotonic() - 60
            for identity, item in list(self.active.items()):
                if item['last'] < cutoff:
                    self.discard(identity)
            self.replies = {identity: reply for identity, reply in self.replies.items() if reply[0] >= cutoff}

    def handle(self, link, kind, transfer, sequence, payload):
        identity = link, transfer
        with self.lock:
            previous = self.replies.get(identity)
            if previous and previous[1:3] == (kind, sequence):
                return previous[3]
            try:
                response = b'\x00' + self.process(identity, kind, sequence, payload)
            except (OSError, ValueError) as error:
                self.discard(identity)
                response = b'\x01' + str(error).encode('utf-8')[:120]
            if len(self.replies) >= 128:
                del self.replies[next(iter(self.replies))]
            self.replies[identity] = time.monotonic(), kind, sequence, response
            return response

    def process(self, identity, kind, sequence, payload):
        if kind == ABORT:
            self.discard(identity)
            return b''
        if kind == START:
            if sequence or len(payload) < 5 or payload[0] not in (0, 1):
                raise ValueError('Invalid transfer header')
            packet = payload[0]
            size = FILE_SIZE.unpack_from(payload, 1)[0]
            if size > (MAX_PACKET if packet else MAX_FILE) or (packet and (not size or len(payload) != 5)):
                raise ValueError('Invalid transfer size')
            name = payload[5:].decode('utf-8') if not packet else 'packet.bin'
            if (not 0 < len(name.encode('utf-8')) <= MAX_NAME or name in ('.', '..')
                    or '/' in name or '\\' in name or any(ord(char) < 32 for char in name)):
                raise ValueError('Invalid filename')
            self.discard(identity)
            if len(self.active) >= 4:
                raise ValueError('Receiver is busy')
            self.directory.mkdir(parents=True, exist_ok=True)
            stream = tempfile.TemporaryFile(dir=self.directory)
            self.active[identity] = dict(file=stream, limit=size, size=0, sequence=0,
                                         name=name, digest=hashlib.sha256(), last=time.monotonic())
            return b''
        item = self.active.get(identity)
        if item and kind == BLOCK and 0 < sequence <= item['sequence']:
            return b''
        if not item or sequence != item['sequence'] + 1:
            raise ValueError('Transfer missing or out of order')
        if kind == BLOCK:
            if not payload or item['size'] + len(payload) > item['limit']:
                raise ValueError('Invalid chunk size')
            item['file'].write(payload)
            item['digest'].update(payload)
            item.update(size=item['size'] + len(payload), sequence=sequence, last=time.monotonic())
            return b''
        if kind != FINISH or item['size'] != item['limit'] or item['digest'].digest() != payload:
            raise ValueError('File integrity check failed')
        target = self.directory / f'{identity[1]:016x}-{identity[0]}-{item["name"]}'
        fd, temporary = tempfile.mkstemp(dir=self.directory, prefix='.received-')
        try:
            with os.fdopen(fd, 'wb') as output:
                item['file'].seek(0)
                while True:
                    chunk = item['file'].read(65536)
                    if not chunk:
                        break
                    output.write(chunk)
            os.link(temporary, target)
        finally:
            os.unlink(temporary)
        self.discard(identity)
        return target.name.encode('utf-8')


class LoRaControl:
    """Validate control frames before forwarding them to the local control service.

    老协议（空载荷 HELLO，v57 及以前）：一问一答，每帧带上一回执的随机挑战、序号 +1。
    半双工电台一个来回 170 ms，摇杆只有 6~9 Hz 采样。

    新协议（HELLO 载荷 b'2'）：凭证由配对密钥按 (transfer, sequence) 现场推导，
    地面站单向连发、不等回执；序号严格递增，旧帧重放一律被丢。
    回执负载：b'2' + 数量(1B，恒为 0) + 车端已接受序号(4B) + 状态 ascii
    """

    def __init__(self, key=None):
        self.key = key
        self.transfer = None
        self.session = None
        self.sequence = 0
        self.challenge = b''
        self.issued = 0.0
        self.pipelined = False

    def reply(self, state):
        return (HELLO_PIPELINED + b'\x00' + struct.pack('!I', self.sequence)
                + state.encode('ascii'))

    def report(self, frame, now):
        try:
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as connection:
                connection.settimeout(0.06)
                connection.connect(CONTROL_SOCKET)
                request = {'deadline': now + CONTROL_MAX_AGE, 'frame': frame}
                connection.sendall(json.dumps(request).encode('ascii') + b'\n')
                with connection.makefile('rb') as stream:
                    return json.loads(stream.readline(256))['state']
        except (OSError, ValueError, KeyError):
            return 'offline'

    def handle(self, kind, transfer, sequence, payload):
        now = time.monotonic()
        if kind == HELLO and not sequence and payload in (b'', HELLO_PIPELINED):
            if transfer != self.transfer:
                self.session = secrets.token_hex(16)
                self.sequence = 0
                self.transfer = transfer
            self.pipelined = payload == HELLO_PIPELINED
            self.challenge = b''
            state = self.report(None, now)
            if self.pipelined:
                return self.reply(state)
            self.challenge = secrets.token_bytes(8)
            self.issued = time.monotonic()
            return self.challenge + state.encode('ascii')
        if kind != INPUT:
            return None
        if transfer is not None and transfer != self.transfer:
            return None
        if self.pipelined:
            if len(payload) == CONTROL_SAMPLE.size:
                token, body = payload[:8], payload[8:]
            elif len(payload) == 15:
                token, body = payload[:4], payload[4:]
            else:
                return None
        else:
            token, body = payload[:8], payload[8:]
            if len(body) != CONTROL_SAMPLE.size - 8:
                return None
        if sequence <= self.sequence:
            return None
        challenge, flags, *values = CONTROL_SAMPLE.unpack(token.ljust(8, b'\x00') + body)
        if flags > 3:
            return None
        if self.pipelined:
            if self.key is None:
                return None
            expected = input_token(self.key, self.transfer, sequence)[:len(token)]
            if not hmac.compare_digest(token, expected):
                return None
        elif not (sequence == self.sequence + 1 and now < self.issued + CONTROL_MAX_AGE
                  and hmac.compare_digest(token, self.challenge)):
            return None
        self.sequence = sequence
        self.challenge = b''
        state = self.report({'session': self.session, 'seq': sequence,
                             'connected': bool(flags & 1), 'unlock': bool(flags & 2),
                             'input': values}, now)
        if self.pipelined:
            return None           # 连发期间不回执，避免半双工互撞；状态靠地面定期查询
        self.challenge = secrets.token_bytes(8)
        self.issued = time.monotonic()
        return self.challenge + state.encode('ascii')

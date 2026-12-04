"""Authenticated continuous H.264 relay with a bounded live buffer."""

from collections import deque
import threading
import time

from video_transport import KEEPALIVE, video_frames, video_packet


PREFIX = '/api/v1/video/h264/'
STREAM_TYPE = 'application/octet-stream'
CONDITION = threading.Condition()
PUBLISHER = threading.Lock()
FRAMES = deque(maxlen=16)
SEQUENCE = 0
VIEWERS = 0
# 一次最多补发多少帧：连续帧按顺序发出，避免为了等关键帧把画面停半秒。
BURST_FRAMES = 4


class ChunkedBody:
    def __init__(self, stream):
        self.stream = stream
        self.remaining = 0
        self.finished = False

    def read(self, size):
        result = bytearray()
        while len(result) < size and not self.finished:
            if not self.remaining:
                line = self.stream.readline(64)
                if not line.endswith(b'\r\n'):
                    raise OSError('invalid video chunk header')
                self.remaining = int(line.split(b';', 1)[0], 16)
                if not 0 <= self.remaining <= 1024 * 1024:
                    raise OSError('invalid video chunk size')
                if not self.remaining:
                    self.finished = True
                    break
            wanted = min(size - len(result), self.remaining)
            part = self.stream.read(wanted)
            if len(part) != wanted:
                raise OSError('incomplete video upload')
            result.extend(part)
            self.remaining -= wanted
            if not self.remaining and self.stream.read(2) != b'\r\n':
                raise OSError('invalid video chunk boundary')
        return bytes(result)


def ingest(handler):
    global SEQUENCE
    if (handler.headers.get('Transfer-Encoding', '').lower() != 'chunked' or
            handler.headers.get_content_type() != STREAM_TYPE):
        return handler.send_video(400)
    if not PUBLISHER.acquire(blocking=False):
        return handler.send_video(409)
    try:
        handler.connection.settimeout(3)
        try:
            for payload, stamp, key in video_frames(ChunkedBody(handler.rfile)):
                if not payload:
                    continue
                packet = video_packet(payload, stamp, key)
                with CONDITION:
                    if not VIEWERS:
                        break
                    SEQUENCE += 1
                    FRAMES.append((SEQUENCE, time.monotonic(), key, packet))
                    CONDITION.notify_all()
        except (OSError, ValueError):
            pass
    finally:
        PUBLISHER.release()
    return handler.send_video(204)


def watch(handler):
    global VIEWERS
    with CONDITION:
        if VIEWERS >= 4:
            return handler.send_video(429)
        VIEWERS += 1
        cursor = SEQUENCE
    try:
        handler.connection.settimeout(1)
        handler.send_response(200)
        handler.send_header('Content-Type', STREAM_TYPE)
        handler.send_header('Cache-Control', 'no-store')
        handler.send_header('X-Accel-Buffering', 'no')
        handler.send_header('Connection', 'close')
        handler.end_headers()
        need_key = True
        while True:
            with CONDITION:
                CONDITION.wait_for(lambda: SEQUENCE > cursor, timeout=.65)
                if SEQUENCE - cursor > 6:
                    need_key = True
                now = time.monotonic()
                packets = []
                stale = False
                # H.264 只要求帧序连贯，不要求一次只发一帧。旧逻辑一旦发现下一帧
                # 不是 cursor+1 就整段跳到关键帧，20fps/GOP10 下每次要空等 0.5 秒，
                # 画面上就是“蹦两帧、停半秒”。这里按序一次发完连续的几帧。
                while len(packets) < BURST_FRAMES:
                    candidate = next((f for f in FRAMES if f[0] == cursor + 1), None)
                    if candidate is None:
                        break
                    if now - candidate[1] > .28:
                        # 太旧了，继续补发只会加延迟：跳到最新，重新等关键帧。
                        cursor, need_key, stale = SEQUENCE, True, True
                        break
                    if need_key and not candidate[2]:
                        cursor = candidate[0]
                        continue
                    need_key = False
                    cursor = candidate[0]
                    packets.append(candidate[3])
                if stale or not packets:
                    packets = [KEEPALIVE]
            for packet in packets:
                handler.wfile.write(packet)
            handler.wfile.flush()
    except OSError:
        pass
    finally:
        with CONDITION:
            VIEWERS -= 1
            if not VIEWERS:
                FRAMES.clear()


def handle_h264(handler, route, authorized, method):
    name = route.path[len(PREFIX):]
    if name == 'watch' and method == 'GET':
        return watch(handler) if authorized(handler, 'pc') else handler.send_video(401)
    if name == 'demand' and method == 'GET':
        if not authorized(handler, 'vehicle'):
            return handler.send_video(401)
        with CONDITION:
            active = bool(VIEWERS)
        return handler.send_video(200 if active else 204)
    if name == 'push' and method == 'POST':
        return ingest(handler) if authorized(handler, 'vehicle') else handler.send_video(401)
    return handler.send_video(404)

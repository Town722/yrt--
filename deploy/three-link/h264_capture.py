"""RK3588 hardware H.264 on a continuous HTTPS upload."""

from collections import deque
from contextlib import contextmanager
import fcntl
import os
import select
import socket
import struct
import threading
import time

from video_transport import VideoHTTPS, jpeg_frames, video_packet


# CBR ladder for the LTE uplink, best first. Measured on the live rig: the
# vehicle can push ~5.9 Mbit/s to the ECS, but the gateway's public bandwidth
# (ECS -> ground station) tops out around 1.8 Mbit/s, so anything above that
# just fills the socket queue and ages frames past the gateway's 280 ms cutoff.
BITRATE_LADDER = (1_800_000, 1_500_000, 1_200_000, 1_000_000, 700_000)
INITIAL_INDEX = 3
FIXED_BITRATE = int(os.environ.get('YRT_VIDEO_FIXED_BPS', '0') or 0)
NX_WIDTH, NX_HEIGHT, NX_FPS = 1280, 720, 20
GOP_FRAMES = 5
DIRECT_BITRATE = 700_000
MAX_FRAME_AGE_NS = 200_000_000
WINDOW_SECONDS = 2.0
CONGESTED_STALL_RATIO = 0.25
CONGESTED_DROP_RATIO = 0.15
CLEAN_STALL_RATIO = 0.05
# 丢帧比例本身就是拥塞信号：队列低但持续丢帧，说明码率已经高于链路可持续吞吐，
# 这时不降档就会一直“每两秒丢五六帧”，画面一顿一顿。
UNHEALTHY_DROP_RATIO = 0.06
CLEAN_DROP_RATIO = 0.02
# 爬档必须有代价：升上去立刻失败就退回来，抖动本身就是卡顿来源。
SETTLE_SECONDS = 3.0        # 任何一次改档后先静观 3 秒
CLIMB_COOLDOWN = 25.0       # 降档后至少 25 秒才允许再爬
CLIMB_SETTLE = 20.0         # 爬档后撑住 20 秒才算成功
CLIMB_MAX_WAIT = 300.0      # 连续失败时最久等 5 分钟再试
CLEAN_WINDOWS = 4           # 连续 8 秒干净才爬一档
QUEUE_HIGH_BYTES = 32 * 1024
QUEUE_LOW_BYTES = 8 * 1024
QUEUE_DROP_BYTES = 32 * 1024
TIOCOUTQ = 0x5411
# The gateway holds the viewer demand as a short lease (~1.5 s). Watching it
# from the vehicle turns "viewer vanished" into "hang up the push", which is
# also the only way to clear a stream session the gateway left behind when a
# station process was killed: the next viewer then gets a brand new push
# instead of feeding a stale one.
DEMAND_CHECK_SECONDS = 1.0


def send_queue(sock):
    """Bytes still queued in the kernel for this socket."""
    try:
        return struct.unpack('i', fcntl.ioctl(sock.fileno(), TIOCOUTQ, b'\0\0\0\0'))[0]
    except OSError:
        return -1


def close_quietly(link):
    if link is not None:
        try:
            link.close()
        except OSError:
            pass
    return None


def pipeline_description(device, source_fd=None, *, bitrate=None, reduced_bitrate=False):
    raw_video = 'video/x-raw,format=NV12'
    if source_fd is None:
        escaped_device = device.replace('\\', '\\\\').replace('"', '\\"')
        source = (f'v4l2src device="{escaped_device}" io-mode=2 ! '
                  'image/jpeg,width=640,height=480,framerate=30/1 ! ')
        target = bitrate or DIRECT_BITRATE
        width, height, fps, gop = 854, 480, 15, 5
    else:
        source = (f'appsrc name=nx_input is-live=true format=time do-timestamp=true '
                  f'caps=image/jpeg,width={NX_WIDTH},height={NX_HEIGHT},framerate=30/1 ! '
                  'queue leaky=downstream max-size-buffers=1 max-size-bytes=0 max-size-time=0 ! ')
        # GOP 5：网关在跳帧后必须等一个关键帧才能重新对齐，20fps 下 GOP 10 要等
        # 0.5 秒，这就是画面上“一卡半秒”的来源；缩到 5 把等待砍到 0.25 秒。
        width, height, fps, gop = NX_WIDTH, NX_HEIGHT, NX_FPS, GOP_FRAMES
        target = bitrate or FIXED_BITRATE or BITRATE_LADDER[INITIAL_INDEX]
        if reduced_bitrate:
            width, height = 960, 540
    maximum = int(target * 1.25)
    # RK3588 ships a hardware JPEG decoder; software jpegdec at 720p/20 keeps a
    # whole core busy. The hardware block emits NV12 straight into the encoder,
    # so it needs no colour convert; anything else keeps the generic path.
    decoder = os.environ.get('YRT_VIDEO_DECODER', 'jpegdec') if source_fd is not None else 'jpegdec'
    hardware_jpeg = decoder == 'mppjpegdec'
    if source_fd is not None and hardware_jpeg and (width, height) == (NX_WIDTH, NX_HEIGHT):
        bridge = ''
    elif source_fd is not None and hardware_jpeg:
        bridge = 'videoscale ! '
    elif source_fd is None:
        bridge = 'videoconvert ! videoscale ! '
    else:
        bridge = 'videoconvert ! ' + ('' if (width, height) == (NX_WIDTH, NX_HEIGHT) else 'videoscale ! ')
    return (
        source + f'{decoder}{" idct-method=1" if decoder == "jpegdec" else ""} ! ' +
        f'{bridge}{raw_video},width={width},height={height} ! '
        'videorate drop-only=true ! '
        f'video/x-raw,framerate={fps}/1 ! queue leaky=downstream max-size-buffers=1 '
        'max-size-bytes=0 max-size-time=0 ! '
        f'mpph264enc name=encoder rc-mode=cbr bps={target} bps-max={maximum} '
        f'gop={gop} max-pending=1 max-reenc=0 profile=baseline header-mode=each-idr ! '
        'h264parse config-interval=-1 ! video/x-h264,stream-format=byte-stream,alignment=au ! '
        'appsink name=out sync=false max-buffers=2 drop=false'
    )


def feed_nx_frames(source_fd, source, stop, gst):
    class JpegPipe:
        def read(self, size):
            while not stop.is_set():
                if select.select([source_fd], [], [], 0.1)[0]:
                    return os.read(source_fd, size)
            return b''

    try:
        for jpeg in jpeg_frames(JpegPipe()):
            if stop.is_set():
                return
            # One complete image per buffer. A busy encoder must never queue
            # an unbounded sequence of older images.
            if source.get_property('current-level-bytes'):
                continue
            if source.emit('push-buffer', gst.Buffer.new_wrapped(jpeg)) != gst.FlowReturn.OK:
                return
    except OSError as error:
        print(f'NX MJPEG pipe: {error}', flush=True)
    finally:
        if not stop.is_set():
            source.emit('end-of-stream')


@contextmanager
def hardware_encoder(device, source_fd=None, *, bitrate=None, reduced_bitrate=False):
    import gi
    gi.require_version('Gst', '1.0')
    gi.require_version('GstApp', '1.0')
    from gi.repository import Gst, GstApp

    Gst.init(None)
    pipeline = Gst.parse_launch(pipeline_description(
        device, source_fd, bitrate=bitrate, reduced_bitrate=reduced_bitrate))
    sink = pipeline.get_by_name('out')
    encoder = pipeline.get_by_name('encoder')
    bus = pipeline.get_bus()
    if pipeline.set_state(Gst.State.PLAYING) == Gst.StateChangeReturn.FAILURE:
        pipeline.set_state(Gst.State.NULL)
        raise OSError('无法启动 RK3588 H.264 硬件编码器')

    def read():
        sample = GstApp.AppSink.try_pull_sample(sink, 250 * Gst.MSECOND)
        if sample is None:
            event = bus.pop_filtered(Gst.MessageType.ERROR | Gst.MessageType.EOS)
            if event:
                if event.type == Gst.MessageType.ERROR:
                    raise OSError(str(event.parse_error()[0]))
                raise OSError('摄像头停止输出')
            return None
        buffer = sample.get_buffer()
        key = not buffer.has_flags(Gst.BufferFlags.DELTA_UNIT)
        age = pipeline.get_clock().get_time() - pipeline.get_base_time() - buffer.pts
        stamp = time.time_ns() - max(0, age) if age < 10 * Gst.SECOND else time.time_ns()
        return buffer.extract_dup(0, buffer.get_size()), stamp, key

    feeder_stop = threading.Event()
    feeder = None
    try:
        if source_fd is not None:
            source = pipeline.get_by_name('nx_input')
            feeder = threading.Thread(target=feed_nx_frames,
                                      args=(source_fd, source, feeder_stop, Gst), daemon=True)
            feeder.start()
        yield read, encoder
    finally:
        feeder_stop.set()
        pipeline.set_state(Gst.State.NULL)
        if feeder is not None:
            feeder.join()


@contextmanager
def fresh_packets(read):
    # Drain the encoder even while TLS is writing. After a discontinuity
    # every consumer starts from a complete IDR, including its headers.
    pending = deque()
    change = threading.Condition()
    done = threading.Event()
    errors = []
    skipped = 0

    def collect():
        nonlocal skipped
        wait_key = True
        try:
            while not done.is_set():
                sample = read()
                if sample is None:
                    continue
                with change:
                    if (len(pending) >= 4 or
                            (sample[2] and len(pending) >= 2)):
                        skipped += len(pending)
                        pending.clear()
                        wait_key = True
                    if wait_key and not sample[2]:
                        skipped += 1
                        continue
                    wait_key = False
                    pending.append(sample)
                    change.notify()
        except Exception as error:
            with change:
                errors.append(error)
                change.notify()

    def take():
        nonlocal skipped
        with change:
            change.wait_for(lambda: pending or errors, timeout=0.25)
            if errors:
                raise errors[0]
            count, skipped = skipped, 0
            return pending.popleft() if pending else None, count

    worker = threading.Thread(target=collect, daemon=True)
    worker.start()
    try:
        yield take
    finally:
        done.set()
        worker.join()


class BitrateControl:
    """Queue-delay based AIMD walk over BITRATE_LADDER.

    Blocking send() time is nearly useless here: SO_SNDBUF plus the kernel's
    send queue absorb the burst, so send() returns in milliseconds while the
    bytes pile up and every frame lands late at the gateway. The honest signal
    is TIOCOUTQ - the number of bytes the kernel still owes the wire. Keeping
    that queue short keeps glass-to-glass latency short.
    """

    def __init__(self, encoder):
        self.encoder = encoder
        self.index = INITIAL_INDEX
        self.clean = 0
        self.warm = False
        self.settle_until = 0.0
        self.climb_until = 0.0
        self.climb_pending = False
        self.climb_at = 0.0
        self.climb_wait = CLIMB_COOLDOWN
        self.fail_streak = 0
        self.stall = 0.0
        self.sent = 0
        self.dropped = 0
        self.bytes = 0
        self.max_block = 0.0
        self.queues = []
        self.window_started = time.monotonic()

    @property
    def bitrate(self):
        return FIXED_BITRATE or BITRATE_LADDER[self.index]

    def apply(self, index):
        self.index = max(0, min(len(BITRATE_LADDER) - 1, index))
        target = BITRATE_LADDER[self.index]
        self.encoder.set_property('bps', target)
        self.encoder.set_property('bps-max', int(target * 1.25))
        print(f'4G video bitrate -> {target} bps', flush=True)
        return target

    def account(self, send_seconds, dropped, nbytes=0):
        self.stall += send_seconds
        self.max_block = max(self.max_block, send_seconds)
        self.dropped += dropped
        self.bytes += nbytes
        if nbytes:
            self.sent += 1

    def sample_queue(self, sock):
        queued = send_queue(sock)
        self.queues.append(queued)
        if len(self.queues) > 240:
            del self.queues[:120]

    def queue_avg(self):
        return sum(self.queues) / len(self.queues) if self.queues else 0

    def maybe_adjust(self, now):
        elapsed = now - self.window_started
        if elapsed < WINDOW_SECONDS:
            return None
        avg_queue = self.queue_avg()
        mbps = self.bytes * 8 / elapsed / 1e6
        frames = max(1, self.sent + self.dropped)
        stall_ratio = self.stall / elapsed
        change = None
        drop_ratio = self.dropped / frames
        warmed, self.warm = self.warm, True
        if self.climb_pending and now - self.climb_at >= CLIMB_SETTLE:
            # 爬上去撑住了，失败惩罚清零
            self.climb_pending = False
            self.fail_streak = 0
            self.climb_wait = CLIMB_COOLDOWN
        congested = avg_queue >= QUEUE_HIGH_BYTES or drop_ratio >= UNHEALTHY_DROP_RATIO
        if FIXED_BITRATE or not warmed or now < self.settle_until:
            self.clean = 0         # 第一段窗口是启动瞬态，丢掉；改档后先静观
        elif congested and self.index < len(BITRATE_LADDER) - 1:
            self.clean = 0
            if self.climb_pending:
                self.fail_streak = min(self.fail_streak + 1, 6)
                self.climb_wait = min(CLIMB_COOLDOWN * (2 ** (self.fail_streak - 1)), CLIMB_MAX_WAIT)
                self.climb_pending = False
            self.climb_until = now + self.climb_wait
            self.settle_until = now + SETTLE_SECONDS
            change = self.apply(self.index + 1)
        elif (avg_queue <= QUEUE_LOW_BYTES and stall_ratio <= CLEAN_STALL_RATIO
              and drop_ratio <= CLEAN_DROP_RATIO and self.index > 0):
            self.clean += 1
            if self.clean >= CLEAN_WINDOWS and now >= self.climb_until:
                self.clean = 0
                self.climb_pending = True
                self.climb_at = now
                self.settle_until = now + SETTLE_SECONDS
                change = self.apply(self.index - 1)
        else:
            self.clean = 0
        summary = (f'sent={self.sent} dropped={self.dropped} drop={drop_ratio * 100:.0f}% mbps={mbps:.2f} '
                   f'avg_frame={self.bytes // frames}B stall={stall_ratio * 100:.0f}% '
                   f'max_block_ms={self.max_block * 1000:.0f} '
                   f'queue_avg_kb={avg_queue / 1024:.0f} queue_max_kb={max(self.queues or [0]) / 1024:.0f} '
                   f'bitrate={self.bitrate} climb_wait={self.climb_wait:.0f}s')
        if change is not None:
            summary += ' (adjusted)'
        print(f'4G video window: {summary}', flush=True)
        self.stall = 0.0
        self.max_block = 0.0
        self.bytes = 0
        self.queues = []
        self.sent = self.dropped = 0
        self.window_started = now
        return change


def stream(base, token, connection, device, stop, yield_camera=None, source_fd=None, *, reduced_bitrate=False):
    link = VideoHTTPS(base, token, connection)
    conn = link.conn
    viewer_gone = threading.Event()

    def watch_demand():
        # Poll on its own connection so a round trip never stalls the sender.
        probe = None
        try:
            while not stopping.is_set():
                try:
                    if probe is None:
                        probe = VideoHTTPS(base, token, connection)
                    if probe.request('GET', 'h264/demand')[0] != 200:
                        viewer_gone.set()
                        return
                except OSError as error:
                    if 'HTTP 404' in str(error):
                        return          # gateway without the demand gate
                    probe = close_quietly(probe)
                stopping.wait(DEMAND_CHECK_SECONDS)
        finally:
            close_quietly(probe)

    stopping = threading.Event()
    watcher = threading.Thread(target=watch_demand, daemon=True)
    try:
        conn.putrequest('POST', link.path + 'h264/push')
        conn.putheader('Authorization', link.authorization)
        conn.putheader('Content-Type', 'application/octet-stream')
        conn.putheader('Transfer-Encoding', 'chunked')
        conn.endheaders()
        conn.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        conn.sock.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, 98304)
        conn.sock.settimeout(1.6)
        with hardware_encoder(device, source_fd, reduced_bitrate=reduced_bitrate) as (read, encoder), \
                fresh_packets(read) as take:
            control = BitrateControl(encoder)
            last_fresh = time.monotonic()
            need_keyframe = True
            watcher.start()
            while not stop.is_set():
                if viewer_gone.is_set() or (yield_camera is not None and yield_camera()):
                    return
                sample, skipped = take()
                control.account(0.0, skipped)
                if time.monotonic() - last_fresh > 3:
                    raise TimeoutError('4G 图传超过 3 秒没有发出新画面')
                if sample is not None and time.time_ns() - sample[1] > MAX_FRAME_AGE_NS:
                    control.account(0.0, 1)
                    need_keyframe = True
                    sample = None
                if sample is not None and need_keyframe and not sample[2]:
                    control.account(0.0, 1)
                    sample = None
                if sample is not None and send_queue(conn.sock) > QUEUE_DROP_BYTES:
                    # The wire is behind: spending another frame would only add
                    # latency, every byte already queued is stale by the time it
                    # lands. Drop and wait for the queue to breathe.
                    control.account(0.0, 1)
                    if sample[2]:
                        need_keyframe = True
                    sample = None
                if sample is not None:
                    packet = video_packet(*sample)
                    send_started = time.monotonic()
                    conn.send(f'{len(packet):x}\r\n'.encode() + packet + b'\r\n')
                    control.account(time.monotonic() - send_started, 0, len(packet))
                    control.sample_queue(conn.sock)
                    last_fresh = time.monotonic()
                    need_keyframe = False
                control.maybe_adjust(time.monotonic())
    finally:
        stopping.set()
        link.close()

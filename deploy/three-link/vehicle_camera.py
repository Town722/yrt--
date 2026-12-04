"""RK3588 USB camera capture for the bridge and LTE viewer."""

import argparse
from contextlib import ExitStack, contextmanager
import fcntl
import http.client
import os
from pathlib import Path
import signal
import socket
import subprocess
import sys
import threading
import time

from video_transport import VideoHTTPS, jpeg_frames
import h264_capture


STOP = threading.Event()


def camera_device():
    configured = os.environ.get('YRT_CAMERA_DEVICE')
    if configured:
        return configured
    candidates = sorted(Path('/dev/v4l/by-id').glob('*-video-index0'))
    astra = [path for path in candidates if 'Astra_Pro_HD_Camera' in path.name]
    if len(astra or candidates) != 1:
        raise OSError('未找到唯一的 USB 摄像头，请检查连接或设置 YRT_CAMERA_DEVICE')
    return str((astra or candidates)[0])


def nx_camera_command():
    config = Path.home() / '.config' / 'yrt'
    key = config / 'nx-camera.key'
    known_hosts = config / 'nx-camera.known_hosts'
    if not key.is_file() or not known_hosts.is_file():
        return None
    return ['/usr/bin/ssh', '-T', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes',
            '-o', 'StrictHostKeyChecking=yes', '-o', 'UserKnownHostsFile=' + str(known_hosts),
            '-o', 'ConnectTimeout=3', '-o', 'ServerAliveInterval=2', '-o', 'ServerAliveCountMax=2',
            '-i', str(key), 'nx36680001@192.168.138.2', 'yrt-video']


@contextmanager
def capture_process(command, *, remote=False):
    with subprocess.Popen(command, stdout=subprocess.PIPE,
                          stdin=subprocess.PIPE if remote else subprocess.DEVNULL) as process:
        try:
            yield process
        finally:
            if remote:
                process.stdin.close()
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    process.kill()


@contextmanager
def camera_lock():
    cache = Path.home() / '.cache' / 'yrt-camera'
    cache.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (cache / 'camera.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise OSError('摄像头正被另一路图传占用，请重试') from error
        yield


@contextmanager
def bridge_priority():
    """Signal LTE capture to yield while a bridge viewer owns this lease."""
    cache = Path.home() / '.cache' / 'yrt-camera'
    cache.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (cache / 'bridge.lock').open('a') as lease:
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise OSError('已有网桥图传正在使用摄像头') from error
        yield


def bridge_requested():
    cache = Path.home() / '.cache' / 'yrt-camera'
    cache.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (cache / 'bridge.lock').open('a') as lease:
        try:
            fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            return True
        return False


@contextmanager
def capture(width, height):
    with camera_lock():
        nx = nx_camera_command()
        command = nx or ['v4l2-ctl', '--silent', '--device', camera_device(),
                         f'--set-fmt-video=width={width},height={height},pixelformat=MJPG', '--set-parm=15',
                         '--stream-mmap=3', '--stream-to=-']
        with capture_process(command, remote=nx is not None) as process:
            yield process


def bridge():
    def close_on_ssh_exit():
        os.read(0, 1)
        STOP.set()

    threading.Thread(target=close_on_ssh_exit, daemon=True).start()
    with bridge_priority():
        bridge_capture()


def bridge_capture():
    # Hold the priority lease while retrying so the LTE publisher can yield.
    deadline = time.monotonic() + 3
    while True:
        try:
            with capture(640, 480) as process:
                def stop_capture():
                    STOP.wait()
                    if process.poll() is None:
                        process.terminate()

                threading.Thread(target=stop_capture, daemon=True).start()
                bridge_frames(process)
            return
        except OSError as error:
            if '摄像头正被另一路图传占用' not in str(error) or time.monotonic() >= deadline:
                raise
            STOP.wait(.05)
            if STOP.is_set():
                return


def bridge_frames(process):
    for frame in jpeg_frames(process.stdout):
        if STOP.is_set():
            return
        sys.stdout.buffer.write(frame)
        sys.stdout.buffer.flush()
    if not STOP.is_set():
        raise OSError('摄像头已断开或未输出 MJPEG')


def publish(link):
    latest = None
    with capture(320, 240) as process:
        capture_started = time.monotonic()
        def keep_latest():
            nonlocal latest
            for frame in jpeg_frames(process.stdout):
                latest = time.monotonic(), frame

        reader = threading.Thread(target=keep_latest, daemon=True)
        reader.start()
        next_demand = next_upload = last_timestamp = 0
        try:
            while not STOP.is_set() and reader.is_alive():
                if bridge_requested():
                    return
                now = time.monotonic()
                if now >= next_demand:
                    if link.request('GET', 'demand')[0] != 200:
                        return
                    next_demand = now + 1
                sample = latest
                if sample is not None and sample[0] != last_timestamp and now >= next_upload:
                    last_timestamp, jpeg = sample
                    # About 1 Mbit/s at most, with up to five new frames per second.
                    next_upload = now + max(0.20, len(jpeg) / 120_000)
                    if link.request('POST', 'frame', jpeg, 'image/jpeg')[0] == 409:
                        return
                if now - (sample[0] if sample else capture_started) > 4:
                    raise OSError('摄像头超过 4 秒没有输出新帧')
                STOP.wait(.03)
        finally:
            if process.poll() is None:
                process.terminate()
            reader.join(timeout=2)
        if not STOP.is_set():
            raise OSError('摄像头已断开或未输出 MJPEG')


def lte_address(interface):
    """Current global IPv4 address on the LTE interface, None while it is down."""
    try:
        result = subprocess.run(['ip', '-4', '-o', 'addr', 'show', 'dev', interface, 'scope', 'global'],
                                capture_output=True, text=True, timeout=2)
    except (OSError, subprocess.SubprocessError):
        return None
    for token in result.stdout.split():
        if token[:1].isdigit() and '/' in token:
            return token.split('/')[0]
    return None


def wait_for_lte(interface, limit, stop):
    """Hold the reconnect off until the modem owns an address again.

    Hammering connect() while the PDP context is being rebuilt only burns
    handshakes; every attempt makes the encoder wait for a fresh IDR, which is
    why an outage looks like a minute of 90% dropped frames.
    """
    started = time.monotonic()
    while not stop.is_set():
        address = lte_address(interface)
        if address:
            return address
        if time.monotonic() - started >= limit:
            return None
        stop.wait(0.5)
    return None


def lte():
    sys.path.insert(0, '/opt/yrt-mobile-gateway')
    import vehicle_agent

    vehicle = vehicle_agent.Agent()
    if not vehicle_agent.LTE_INTERFACE:
        raise ValueError('车端 4G 网口尚未配置')

    class CameraHTTPSConnection(vehicle_agent.BoundHTTPSConnection):
        def connect(self):
            super().connect()
            self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

    link = VideoHTTPS(vehicle.base, vehicle.token, CameraHTTPSConnection)
    last_error = ''
    h264_available = True
    check_again = 0.0
    reduced_bitrate_until = 0.0
    last_address = lte_address(vehicle_agent.LTE_INTERFACE)
    try:
        while not STOP.is_set():
            try:
                if bridge_requested():
                    STOP.wait(.1)
                    continue
                if h264_available or time.monotonic() >= check_again:
                    try:
                        h264 = link.request('GET', 'h264/demand')[0] == 200
                        h264_available = True
                    except OSError as error:
                        if 'HTTP 404' not in str(error):
                            raise
                        h264 = h264_available = False
                        check_again = time.monotonic() + 5
                    if h264:
                        reduced_bitrate = time.monotonic() < reduced_bitrate_until
                        with camera_lock(), ExitStack() as stack:
                            nx = nx_camera_command()
                            if nx is None:
                                device, source_fd = camera_device(), None
                            else:
                                source = stack.enter_context(capture_process(nx, remote=True))
                                device, source_fd = None, source.stdout.fileno()
                            try:
                                h264_capture.stream(
                                    vehicle.base, vehicle.token, CameraHTTPSConnection, device, STOP,
                                    yield_camera=bridge_requested, source_fd=source_fd,
                                    reduced_bitrate=reduced_bitrate)
                            except (socket.timeout, TimeoutError, ConnectionError):
                                # 只有在网口正常、地址没变时的超时才算“链路拥塞”，
                                # 掉线重连导致的超时不该把画质按到 960x540 30 秒。
                                if lte_address(vehicle_agent.LTE_INTERFACE) == last_address:
                                    reduced_bitrate_until = time.monotonic() + 15
                                raise
                        continue
                    if h264_available:
                        # Keep viewer startup responsive without polling the legacy JPEG route too.
                        STOP.wait(.2)
                        continue
                if link.request('GET', 'demand')[0] == 200:
                    publish(link)
                else:
                    STOP.wait(1)
                last_error = ''
            except (OSError, ValueError, http.client.HTTPException) as error:
                if str(error) != last_error:
                    print(f'4G 图传：{error}', file=sys.stderr, flush=True)
                    last_error = str(error)
                link.close()
                # 关掉 socket 等于把内核里积压的帧整队丢掉；接着等网口真正拿到
                # 地址再重连，避免拨号期间每 0.25 秒空转一次握手。
                address = wait_for_lte(vehicle_agent.LTE_INTERFACE, 8.0, STOP)
                if address and address != last_address:
                    print(f'4G 网口地址变化 {last_address} -> {address}', file=sys.stderr, flush=True)
                    reduced_bitrate_until = 0.0
                if address:
                    last_address = address
                STOP.wait(.25)
    finally:
        link.close()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('mode', choices=('bridge', 'lte'))
    args = parser.parse_args()
    signal.signal(signal.SIGINT, lambda *_: STOP.set())
    signal.signal(signal.SIGTERM, lambda *_: STOP.set())
    try:
        bridge() if args.mode == 'bridge' else lte()
    except (OSError, ValueError) as error:
        print(error, file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == '__main__':
    raise SystemExit(main())

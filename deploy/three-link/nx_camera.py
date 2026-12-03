"""Forward the camera's MJPEG frames without decoding or picture adjustments."""

import fcntl
import os
from pathlib import Path
import threading


def stream(device):
    import gi

    gi.require_version('Gst', '1.0')
    from gi.repository import Gst

    Gst.init(None)
    pipeline = Gst.parse_launch(
        'v4l2src name=camera io-mode=mmap ! image/jpeg,width=1280,height=720,framerate=30/1 ! '
        'queue leaky=downstream max-size-buffers=2 max-size-bytes=0 max-size-time=0 ! fdsink fd=1 sync=false'
    )
    source = pipeline.get_by_name('camera')
    source.set_property('device', device)
    bus = pipeline.get_bus()
    stop = threading.Event()

    def stop_on_disconnect():
        os.read(0, 1)
        stop.set()

    threading.Thread(target=stop_on_disconnect, daemon=True).start()
    try:
        if pipeline.set_state(Gst.State.PLAYING) == Gst.StateChangeReturn.FAILURE:
            raise OSError('无法启动 NX 摄像头')
        while not stop.is_set():
            event = bus.timed_pop_filtered(250 * Gst.MSECOND, Gst.MessageType.ERROR | Gst.MessageType.EOS)
            if event is not None:
                if event.type == Gst.MessageType.ERROR:
                    error, detail = event.parse_error()
                    raise OSError('{} ({})'.format(error.message, detail))
                raise OSError('NX 摄像头已停止输出')
    finally:
        pipeline.set_state(Gst.State.NULL)


def capture(device):
    cache = Path.home() / '.cache' / 'yrt-camera'
    cache.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (cache / 'camera.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise OSError('摄像头正被另一路图传占用')
        stream(device)

"""Collect a bounded UVC/OpenNI trial on NX using host arrival timestamps."""

import ctypes as c
from collections import deque
import json
from pathlib import Path
import sys
import threading
import time

import gi

gi.require_version('Gst', '1.0')
from gi.repository import Gst


class Frame(c.Structure):
    _fields_ = [('size', c.c_int), ('data', c.c_void_p), ('sensor', c.c_int),
                ('timestamp', c.c_uint64), ('index', c.c_int), ('width', c.c_int),
                ('height', c.c_int), ('mode', c.c_int * 4), ('crop', c.c_int),
                ('crop_x', c.c_int), ('crop_y', c.c_int), ('stride', c.c_int)]


def collect(device_path, output, on_pair=None, seconds=25, interval=0.25):
    sdk = c.CDLL('./libOpenNI2.so')
    sdk.oniGetExtendedError.restype = c.c_char_p

    def check(status, stage):
        if status:
            raise RuntimeError('{}: {}'.format(stage, sdk.oniGetExtendedError()))

    Gst.init(None)
    pipeline = Gst.parse_launch(
        'v4l2src name=camera io-mode=mmap ! '
        'image/jpeg,width=1280,height=720,framerate=30/1 ! '
        'appsink name=samples emit-signals=true max-buffers=2 drop=true sync=false')
    pipeline.get_by_name('camera').set_property('device', device_path)
    color = deque(maxlen=8)
    ready = threading.Condition()

    def receive(sink):
        stamp = time.monotonic()
        sample = sink.emit('pull-sample')
        if sample:
            buffer = sample.get_buffer()
            with ready:
                color.append((stamp, buffer.extract_dup(0, buffer.get_size())))
                ready.notify_all()
        return Gst.FlowReturn.OK

    pipeline.get_by_name('samples').connect('new-sample', receive)
    device, stream = c.c_void_p(), c.c_void_p()
    check(sdk.oniInitialize(2002), 'initialize')
    pairs = []
    delivered = 0
    try:
        check(sdk.oniDeviceOpen(None, c.byref(device)), 'open_depth_device')
        check(sdk.oniDeviceCreateStream(device, 3, c.byref(stream)), 'create_depth')
        check(sdk.oniDeviceSetImageRegistrationMode(device, 1), 'enable_registration')
        check(sdk.oniStreamStart(stream), 'start_depth')
        if pipeline.set_state(Gst.State.PLAYING) == Gst.StateChangeReturn.FAILURE:
            raise RuntimeError('Failed to start UVC color')
        streams = (c.c_void_p * 1)(stream.value)
        with ready:
            if not ready.wait_for(lambda: bool(color), timeout=3):
                raise RuntimeError('UVC color did not deliver a frame')
        start = time.monotonic()
        next_sample = start
        print('YRT_CAPTURE_READY', flush=True)
        while time.monotonic() - start < seconds:
            index = c.c_int()
            check(sdk.oniWaitForAnyStream(streams, 1, c.byref(index), 750), 'wait_depth')
            pointer = c.POINTER(Frame)()
            check(sdk.oniStreamReadFrame(stream, c.byref(pointer)), 'read_depth')
            stamp = time.monotonic()
            try:
                if stamp < next_sample:
                    continue
                next_sample = stamp + interval if interval > 0 else stamp
                error = pipeline.get_bus().pop_filtered(Gst.MessageType.ERROR)
                if error is not None:
                    raise RuntimeError(str(error.parse_error()))
                with ready:
                    ready.wait_for(lambda: bool(color) and color[-1][0] >= stamp, timeout=.025)
                    nearest = min(color, key=lambda p: abs(p[0] - stamp)) if color else None
                if nearest is None or abs(nearest[0] - stamp) > .020:
                    continue
                frame = pointer.contents
                if (frame.mode[0] != 100 or frame.width != 640 or frame.height != 480
                        or frame.crop or not frame.data or frame.stride < 1280
                        or frame.size < 479 * frame.stride + 1280):
                    raise RuntimeError('Expected 640x480 registered depth in millimeters')
                depth_bytes = b''.join(c.string_at(frame.data + row * frame.stride, 1280)
                                       for row in range(480))
            finally:
                sdk.oniFrameRelease(pointer)
            gap_ms = abs(stamp - nearest[0]) * 1000
            delivered += 1
            if on_pair is not None:
                on_pair(nearest[1], depth_bytes, gap_ms)
            else:
                stem = '{:05d}'.format(delivered)
                (output / (stem + '.raw')).write_bytes(depth_bytes)
                (output / (stem + '.jpg')).write_bytes(nearest[1])
                pairs.append({'id': stem, 'elapsed_s': round(stamp - start, 4),
                              'host_arrival_gap_ms': round(gap_ms, 3)})
    finally:
        pipeline.set_state(Gst.State.NULL)
        if stream:
            sdk.oniStreamDestroy(stream)
        if device:
            sdk.oniDeviceClose(device)
        sdk.oniShutdown()
    if not delivered:
        raise RuntimeError('No RGB-D pairs within 20 ms host arrival gap')
    if output is not None:
        (output / 'pairs.json').write_text(json.dumps(pairs), encoding='utf-8')
    print('captured_pairs={}'.format(delivered), flush=True)


if __name__ == '__main__':
    collect(sys.argv[1], Path(sys.argv[2]))

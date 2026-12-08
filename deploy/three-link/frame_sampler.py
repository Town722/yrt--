"""Save sparse samples from the ground station's decoded preview."""

from datetime import datetime
from pathlib import Path
import threading

from PIL import Image


class FrameSampler:
    def __init__(self, parent):
        self.directory = Path(parent) / datetime.now().strftime('YRT-frames-%Y%m%d-%H%M%S-%f')
        self.status = '等待预览画面'
        self._lock = threading.Lock()
        self._wake = threading.Event()
        self._stop = threading.Event()
        self._latest = None
        self._next = 0.0
        self._worker = threading.Thread(target=self._run, name='yrt-frame-sampler', daemon=True)
        self._worker.start()

    def offer(self, image, timestamp):
        if self._stop.is_set() or timestamp < self._next:
            return
        self._next = timestamp + 0.25
        if not self._lock.acquire(blocking=False):
            return
        try:
            if self._stop.is_set():
                return
            if self._latest is not None:
                self._latest[1].close()
                self._latest = None
            self._latest = timestamp, image.copy()
        finally:
            self._lock.release()
        self._wake.set()

    def close(self):
        self._stop.set()
        self._wake.set()

    def _take(self):
        with self._lock:
            sample, self._latest = self._latest, None
            self._wake.clear()
        return sample

    def _run(self):
        count = 0
        try:
            self.directory.mkdir()
            while not self._stop.is_set():
                self._wake.wait()
                sample = self._take()
                if sample is None:
                    continue
                timestamp, image = sample
                with image:
                    if self._stop.is_set():
                        break
                    image.thumbnail((640, 360), Image.Resampling.BILINEAR)
                    count += 1
                    target = self.directory / '{:06d}-{}.jpg'.format(count, round(timestamp * 1000))
                    temporary = target.with_suffix('.tmp')
                    try:
                        with image.convert('RGB') as rgb:
                            rgb.save(temporary, format='JPEG', quality=85)
                        temporary.replace(target)
                    finally:
                        temporary.unlink(missing_ok=True)
                    self.status = '已采集 {} 帧'.format(count)
        except (OSError, ValueError) as error:
            self.status = '旁路采集失败：{}'.format(error)
        finally:
            self._stop.set()
            leftover = self._take()
            if leftover is not None:
                leftover[1].close()

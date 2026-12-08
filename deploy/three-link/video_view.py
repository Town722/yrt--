"""Native ground-station video preview. Tk only runs on the UI thread."""

import http.client
from io import BytesIO
import shutil
import socket
import subprocess
from tempfile import TemporaryFile
import threading
import time
import tkinter as tk
from tkinter import filedialog, ttk

from PIL import Image, ImageOps, ImageTk

from frame_sampler import FrameSampler
from remote_control import RemoteControl
from video_transport import VideoHTTPS, jpeg_frames, video_frames


BRIDGE = 'Wi-Fi 网桥'
LTE = '4G 低延迟'
LORA = 'LoRa'
NX = 'NX 转发'


class Preview:
    def __init__(self, mode, config):
        self.mode = mode
        self.config = config.copy()
        self.stop = threading.Event()
        self.process = None
        self.link = None
        self.video_socket = None
        self.resource_lock = threading.Lock()
        self.close_started = False
        self.frame = None
        self.captured_ns = None
        self.status = '正在连接…'
        self.thread = threading.Thread(target=self.read, name='yrt-video', daemon=True)
        self.thread.start()

    def close(self):
        self.stop.set()
        with self.resource_lock:
            if self.close_started:
                return not self.thread.is_alive()
            self.close_started = True
            process, link, video_socket = self.process, self.link, self.video_socket
        if video_socket is not None:
            try:
                video_socket.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass
        if link is not None:
            try:
                link.close()
            except OSError:
                pass
        if process is not None and process.poll() is None:
            threading.Thread(target=self._stop_bridge, args=(process,), daemon=True).start()
        return not self.thread.is_alive()

    def _stop_bridge(self, process):
        if process.poll() is None:
            try:
                if process.stdin and not process.stdin.closed:
                    # EOF tells the RK3588 bridge capture to stop and release its lock.
                    process.stdin.close()
            except OSError:
                pass
            try:
                process.wait(timeout=0.15)
            except subprocess.TimeoutExpired:
                pass
            self._close_process(process)

    @staticmethod
    def _close_process(process):
        if process.poll() is None:
            try:
                process.terminate()
            except OSError:
                return
            try:
                process.wait(timeout=0.25)
            except subprocess.TimeoutExpired:
                try:
                    process.kill()
                except OSError:
                    pass

    def _track_process(self, process):
        with self.resource_lock:
            self.process = process
            stopping = self.stop.is_set()
        if stopping:
            self._close_process(process)

    def _release_process(self, process):
        with self.resource_lock:
            if self.process is process:
                self.process = None

    def _track_link(self, link):
        with self.resource_lock:
            self.link = link
            stopping = self.stop.is_set()
        if stopping:
            link.close()

    def _release_link(self, link):
        with self.resource_lock:
            if self.link is link:
                self.link = None
                self.video_socket = None

    def _track_socket(self, sock):
        with self.resource_lock:
            self.video_socket = sock
            stopping = self.stop.is_set()
        if stopping and sock is not None:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass

    def read(self):
        while not self.stop.is_set():
            occupied = False
            attempt = time.monotonic()
            try:
                if self.mode == BRIDGE:
                    self.bridge()
                else:
                    self.lte()
            except (OSError, ValueError, http.client.HTTPException) as error:
                occupied = '摄像头正被另一路图传占用' in str(error)
                self.status = '正在释放上一条图传…' if occupied else str(error)
            produced = self.frame is not None and self.frame[0] >= attempt
            if self.mode == LTE and not produced:
                # Nothing arrived: the gateway may still be fanning out to a
                # session that no longer exists. Stand down long enough for the
                # vehicle to see "no viewer" and rebuild its push, otherwise the
                # next watch would just attach to the same stale stream again.
                self.status = '画面中断，正在重建车端推流会话…'
                retry_delay = 2.6
            else:
                retry_delay = 0.2 if self.mode == LTE or occupied else 0.5
            if self.stop.wait(retry_delay):
                return

    def show(self, image, captured_ns=None):
        self.captured_ns = captured_ns
        self.frame = time.monotonic(), image
        self.status = '实时画面'

    def bridge(self):
        ssh = shutil.which('ssh.exe')
        if not ssh:
            raise OSError('Windows 未安装 OpenSSH 客户端')
        dest = 'ztl@' + self.config['wifi_peer']
        command = [ssh, '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=4', '-o',
                   'ServerAliveInterval=3', '-o', 'ServerAliveCountMax=2', dest,
                   'exec python3 "$HOME/.local/lib/yrt-camera/vehicle_camera.py" bridge']
        with TemporaryFile() as errors:
            with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=errors,
                                  creationflags=subprocess.CREATE_NO_WINDOW) as process:
                self._track_process(process)
                try:
                    for jpeg in jpeg_frames(process.stdout):
                        if self.stop.is_set():
                            return
                        self.show(jpeg)
                finally:
                    if process.stdin and not process.stdin.closed:
                        try:
                            process.stdin.close()
                        except OSError:
                            pass
                    self._close_process(process)
                    self._release_process(process)
            if not self.stop.is_set():
                errors.seek(0)
                detail = errors.read(4096).decode('utf-8', 'replace').strip().splitlines()
                raise OSError(detail[-1] if detail else '网桥画面已断开，正在重连')

    def lte(self):
        import av

        link = VideoHTTPS(self.config.get('gateway_url', ''), self.config.get('gateway_token', ''))
        self._track_link(link)
        decoder = None
        try:
            link.conn.request('GET', link.path + 'h264/watch', headers={'Authorization': link.authorization})
            # The HTTP response can take ownership of the socket; retain it so
            # cancellation interrupts a blocked stream read immediately.
            self._track_socket(link.conn.sock)
            with link.conn.getresponse() as response:
                if response.status != 200:
                    raise OSError(f'4G 视频连接失败（HTTP {response.status}）')
                self.status = '已连接 4G 网关，等待车端 H.264 画面…'
                waiting_since = time.monotonic()
                last_frame = waiting_since
                for payload, captured_ns, key in video_frames(response):
                    if self.stop.is_set():
                        return
                    now = time.monotonic()
                    if now - last_frame > 6:
                        # Keepalives still flow but no picture: the gateway is
                        # reading from a push session that went nowhere.
                        raise OSError('4G 画面中断，正在重建图传会话')
                    if not payload:
                        if now - waiting_since >= 3:
                            self.status = '4G 网关已连接，车端尚未上传视频帧'
                        continue
                    waiting_since = last_frame = now
                    if decoder is None:
                        if not key:
                            continue
                        decoder = av.CodecContext.create('h264', 'r')
                        decoder.thread_count = 1
                        decoder.options = {'flags': 'low_delay'}
                    try:
                        for picture in decoder.decode(av.Packet(payload)):
                            self.show(picture.to_image(), captured_ns)
                    except av.error.FFmpegError:
                        decoder = None
                        self.status = 'H.264 正在重新同步关键帧…'
                raise OSError('4G 图传已断开，正在重连')
        finally:
            link.close()
            self._release_link(link)


class VideoWindow(tk.Toplevel):
    def __init__(self, root, settings, palette, icon_path=None, *, lora_available=lambda: True):
        super().__init__(root)
        self.settings = settings
        self.lora_available = lora_available
        self.palette = palette
        self.title('车辆遥控')
        if icon_path:
            self.iconbitmap(default=str(icon_path))
        self.geometry('760x610')
        self.minsize(480, 360)
        self.configure(bg=palette['paper'])
        self.protocol('WM_DELETE_WINDOW', self.close)
        controls = ttk.Frame(self, padding=(14, 10))
        controls.pack(fill='x')
        ttk.Label(controls, text='视频链路').pack(side='left', padx=(0, 8))
        self.mode = tk.StringVar(value=BRIDGE)
        selector = ttk.Combobox(controls, textvariable=self.mode, values=(BRIDGE, LTE), width=15, state='readonly')
        selector.pack(side='left')
        selector.bind('<<ComboboxSelected>>', self.switch)
        # 四颗按钮固定同一尺寸：上下两排视觉对齐，不随文案/样式漂移。
        button_size = {'width': 10, 'padding': (12, 8)}
        self.start_button = ttk.Button(controls, text='开始预览', command=self.start,
                                       style='Primary.TButton', **button_size)
        self.start_button.pack(side='left', padx=(12, 6))
        self.stop_button = ttk.Button(controls, text='停止预览', command=self.stop, state='disabled',
                                      **button_size)
        self.stop_button.pack(side='left')
        self.frame_sampler = None
        self.sample_button = ttk.Button(controls, text='开始采集样本', command=self.toggle_sampling)
        self.sample_button.pack(side='left', padx=(10, 0))
        self.status = tk.StringVar(value='已停止')
        ttk.Label(self, textvariable=self.status, padding=(14, 8), wraplength=650).pack(side='bottom', fill='x')
        self.sample_status = tk.StringVar(value='')
        operator = ttk.Frame(self, padding=(14, 0, 14, 8))
        operator.pack(fill='x')
        ttk.Label(operator, text='遥控链路').pack(side='left', padx=(0, 8))
        self.control_mode = tk.StringVar(value=BRIDGE)
        self.control_selector = ttk.Combobox(
            operator, textvariable=self.control_mode, values=(BRIDGE, LTE, LORA, NX), width=15, state='readonly')
        self.control_selector.pack(side='left', padx=(0, 10))
        self.control_start = ttk.Button(operator, text='开始遥控', command=self.start_control,
                                        state='disabled', **button_size)
        self.control_start.pack(side='left')
        self.control_stop = ttk.Button(operator, text='停止遥控', command=self.stop_control,
                                       state='disabled', **button_size)
        self.control_stop.pack(side='left', padx=(6, 10))
        self.control_status = tk.StringVar(value='遥控已停止')
        ttk.Label(operator, textvariable=self.control_status, wraplength=335).pack(side='left', fill='x', expand=True)
        self.canvas = tk.Canvas(self, bg=palette['navy'], highlightthickness=0)
        self.canvas.pack(fill='both', expand=True, padx=14)
        ttk.Label(self, textvariable=self.sample_status, padding=(14, 2), wraplength=650).pack(fill='x')
        self.canvas.bind('<Configure>', self.resize)
        self.message = self.canvas.create_text(0, 0, text='选择视频链路后开始预览', fill=palette['soft_blue'])
        self.picture = self.canvas.create_image(0, 0)
        self.session = None
        self.closing_session = None
        self.start_generation = 0
        self.switch_after = None
        self.remote = None
        self.closing_remote = None
        self.photo = self.displayed = None
        self.timer = self.after(33, self.refresh)

    def resize(self, event):
        self.canvas.coords(self.message, event.width / 2, event.height / 2)
        self.canvas.coords(self.picture, event.width / 2, event.height / 2)
        self.displayed = None

    def switch(self, _):
        if self.session or self.closing_session:
            self.stop_sampling()
            self.start()

    def start(self):
        self.start_generation += 1
        generation = self.start_generation
        previous = self.session or self.closing_session
        self.session = None
        if previous:
            previous.close()
            self.closing_session = previous
            self.clear()
            self.status.set('正在释放上一条图传…')
            self.start_button.configure(state='disabled')
            self.stop_button.configure(state='normal')
            self._start_when_released(previous, generation, time.monotonic() + 6)
            return
        self._launch_preview(generation)

    def _start_when_released(self, previous, generation, deadline):
        self.switch_after = None
        if generation != self.start_generation:
            return
        if previous.thread.is_alive():
            if time.monotonic() >= deadline:
                self.status.set('上一条图传释放超时，请停止预览后重试')
                self.start_button.configure(state='normal')
                return
            self.switch_after = self.after(50, self._start_when_released, previous, generation, deadline)
            return
        if self.closing_session is previous:
            self.closing_session = None
        self._launch_preview(generation)

    def _launch_preview(self, generation):
        if generation != self.start_generation:
            return
        self.session = Preview(self.mode.get(), self.settings())
        self.start_button.configure(state='disabled')
        self.stop_button.configure(state='normal')

    def stop(self):
        self.stop_sampling()
        self.start_generation += 1
        previous = self.session or self.closing_session
        self.session = None
        if previous:
            previous.close()
            self.closing_session = previous if previous.thread.is_alive() else None
        self.clear()
        self.status.set('已停止')
        self.start_button.configure(state='normal')
        self.stop_button.configure(state='disabled')

    def toggle_sampling(self):
        if self.frame_sampler is not None:
            self.stop_sampling()
            return
        directory = filedialog.askdirectory(parent=self, title='选择样本保存目录', mustexist=True)
        if directory:
            self.frame_sampler = FrameSampler(directory)
            self.sample_button.configure(text='停止采集样本')

    def stop_sampling(self):
        sampler, self.frame_sampler = self.frame_sampler, None
        if sampler is not None:
            sampler.close()
            self.sample_button.configure(text='开始采集样本')
            self.sample_status.set('{} · {}'.format(sampler.status, sampler.directory))

    def has_live_picture(self):
        sample = self.session.frame if self.session else None
        limit = 0.55 if self.mode.get() == LTE else 1.0
        return bool(sample and time.monotonic() - sample[0] <= limit and self.photo is not None)

    def start_control(self):
        if self.remote is None:
            route = {BRIDGE: 'bridge', LTE: 'lte', LORA: 'lora', NX: 'nx'}[self.control_mode.get()]
            if route == 'lora' and not self.lora_available():
                self.control_status.set('请先结束发包实验或数据传输。')
                return
            self.remote = RemoteControl(route, self.settings())
            self.control_status.set(self.remote.status)
            self.control_start.configure(state='disabled')
            self.control_stop.configure(state='normal')
            self.control_selector.configure(state='disabled')

    def stop_control(self, message='遥控已停止'):
        if self.remote:
            self.remote.close()
            self.closing_remote = self.remote
            self.remote = None
        self.control_status.set('遥控正在停止…' if self.closing_remote and self.closing_remote.thread.is_alive()
                                else message)
        self.control_start.configure(state='disabled')
        self.control_stop.configure(state='disabled')
        self.control_selector.configure(state='disabled' if self.closing_remote and self.closing_remote.thread.is_alive()
                                        else 'readonly')

    def clear(self):
        self.canvas.itemconfigure(self.picture, image='')
        self.canvas.itemconfigure(self.message, state='normal')
        self.photo = self.displayed = None

    def refresh(self):
        started = time.monotonic()
        if self.session:
            state = self.session.status
            sample = self.session.frame
            expiry = .55 if self.mode.get() == LTE else 2.5
            if sample is None or time.monotonic() - sample[0] > expiry:
                if self.photo is not None:
                    self.clear()
                if state == '实时画面':
                    state = '画面中断，等待新帧…'
                self.canvas.itemconfigure(self.message, text=state)
            elif sample is not self.displayed:
                self.displayed = sample
                try:
                    value = sample[1]
                    with (value.copy() if isinstance(value, Image.Image) else Image.open(BytesIO(value), formats=('JPEG',))) as source:
                        if source.width > 1280 or source.height > 720:
                            raise ValueError('视频帧尺寸超出限制')
                        image = ImageOps.contain(
                            source,
                            (max(1, self.canvas.winfo_width()), max(1, self.canvas.winfo_height())),
                            method=Image.Resampling.BILINEAR)
                        self.photo = ImageTk.PhotoImage(image, master=self)
                        if image is not source:
                            image.close()
                        if self.frame_sampler is not None:
                            try:
                                self.frame_sampler.offer(source, sample[0])
                            except (OSError, ValueError) as error:
                                self.frame_sampler.status = '旁路采集失败：{}'.format(error)
                                self.stop_sampling()
                    self.canvas.itemconfigure(self.picture, image=self.photo)
                    self.canvas.itemconfigure(self.message, state='hidden')
                except (OSError, ValueError) as error:
                    state = str(error)
            self.status.set(state)
        else:
            self.canvas.itemconfigure(self.message, text='选择视频链路后开始预览')
        if self.frame_sampler is not None:
            self.sample_status.set(self.frame_sampler.status)
        if self.remote:
            if not self.remote.thread.is_alive():
                self.stop_control(self.remote.status)
            else:
                self.control_status.set(self.remote.status)
        if self.closing_remote and not self.closing_remote.thread.is_alive():
            self.closing_remote = None
            self.control_selector.configure(state='readonly')
            if self.control_status.get() == '遥控正在停止…':
                self.control_status.set('遥控已停止')
        self.control_start.configure(state='normal' if self.remote is None and self.closing_remote is None else 'disabled')
        elapsed_ms = (time.monotonic() - started) * 1000
        self.timer = self.after(max(1, int(1000 / 30 - elapsed_ms)), self.refresh)

    def close(self):
        self.after_cancel(self.timer)
        if self.switch_after is not None:
            self.after_cancel(self.switch_after)
        self.stop_control()
        self.stop()
        self.destroy()

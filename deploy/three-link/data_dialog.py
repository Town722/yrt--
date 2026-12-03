"""Send confirmed custom packets or files from the Windows ground station."""

from io import BytesIO
import os
from pathlib import Path
import queue
import subprocess
import threading
import time
import tkinter as tk
from tkinter import filedialog, ttk

import data_link
import fusion


class DataDialog(tk.Toplevel):
    def __init__(self, station, links, palette, *, file):
        super().__init__(station.root)
        self.station, self.links, self.file = station, links, file
        self.stop = threading.Event()
        self.messages = queue.Queue()
        self.worker = None
        self.title('传输文件' if file else '自定义发包')
        self.transient(station.root)
        self.minsize(480, 215)
        self.protocol('WM_DELETE_WINDOW', self.cancel)
        panel = ttk.Frame(self, padding=16)
        panel.pack(fill='both', expand=True)
        panel.columnconfigure(1, weight=1)
        self.link = tk.StringVar(value=links['wifi'])
        ttk.Label(panel, text='传输链路').grid(row=0, column=0, sticky='w', padx=(0, 12), pady=(0, 8))
        selector = ttk.Combobox(panel, textvariable=self.link, values=tuple(links.values()), state='readonly', width=16)
        selector.grid(row=0, column=1, sticky='w', pady=(0, 8))
        self.fields = [selector]
        if file:
            self.path = tk.StringVar()
            ttk.Label(panel, text='本地文件').grid(row=1, column=0, sticky='w')
            ttk.Entry(panel, textvariable=self.path, state='readonly').grid(row=1, column=1, sticky='ew')
            browse = ttk.Button(panel, text='选择文件', command=self.choose_file)
            browse.grid(row=1, column=2, padx=(8, 0))
            self.fields.append(browse)
        else:
            self.data_type = tk.StringVar(value='文字（UTF-8）')
            formats = ttk.Combobox(panel, textvariable=self.data_type, values=('文字（UTF-8）', '十六进制'),
                                   state='readonly', width=16)
            formats.grid(row=1, column=1, sticky='w')
            ttk.Label(panel, text='数据格式').grid(row=1, column=0, sticky='w')
            ttk.Label(panel, text='发送内容').grid(row=2, column=0, sticky='nw', pady=(8, 0))
            self.contents = tk.Text(panel, height=5, width=42, wrap='word', bg=palette['card'], fg=palette['ink'])
            self.contents.grid(row=2, column=1, columnspan=2, sticky='nsew', pady=8)
            panel.rowconfigure(2, weight=1)
            repeat = ttk.Frame(panel)
            repeat.grid(row=3, column=1, columnspan=2, sticky='w')
            self.fields.extend((formats, self.contents))
            self.count, self.frequency = tk.StringVar(value='1'), tk.StringVar(value='1')
            for label, variable in (('次数', self.count), ('频率上限 Hz', self.frequency)):
                ttk.Label(repeat, text=label).pack(side='left', padx=(0, 6))
                entry = ttk.Entry(repeat, textvariable=variable, width=6)
                entry.pack(side='left', padx=(0, 10))
                self.fields.append(entry)

        self.status = tk.StringVar(value='等待发送')
        ttk.Label(panel, textvariable=self.status, wraplength=450).grid(
            row=4, column=0, columnspan=3, sticky='ew', pady=8)
        self.progress = ttk.Progressbar(panel)
        self.progress.grid(row=5, column=0, columnspan=3, sticky='ew')
        actions = ttk.Frame(panel)
        actions.grid(row=6, column=0, columnspan=3, sticky='e', pady=(10, 0))
        self.cancel_button = ttk.Button(actions, text='关闭', command=self.cancel)
        self.cancel_button.pack(side='left', padx=(0, 8))
        self.send_button = ttk.Button(actions, text='发送', command=self.start, style='Primary.TButton')
        self.send_button.pack(side='left')

    def choose_file(self):
        selected = filedialog.askopenfilename(parent=self)
        if selected:
            self.path.set(selected)

    def active(self):
        return self.worker is not None and self.worker.is_alive()

    def cancel(self):
        if self.active():
            self.stop.set()
            self.status.set('正在取消…')
        else:
            self.destroy()

    def refresh(self):
        try:
            while True:
                progress, message = self.messages.get_nowait()
                self.progress.configure(value=progress)
                self.status.set(message)
        except queue.Empty:
            pass
        if self.active() or not self.messages.empty():
            self.after(80, self.refresh)
            return
        self.send_button.configure(state='normal')
        self.cancel_button.configure(text='关闭')
        for field in self.fields:
            field.configure(state='readonly' if isinstance(field, ttk.Combobox) else 'normal')

    def start(self):
        station = self.station
        if station.worker is not None:
            self.status.set('请先结束发包实验。')
            return
        route = next(key for key, label in self.links.items() if label == self.link.get())
        if route == 'lora' and station.lora_control_active():
            self.status.set('请先停止 LoRa 遥控。')
            return
        if route == '4g' and station.dial_worker is not None:
            self.status.set('请等待 4G 拨号完成。')
            return
        try:
            if self.file:
                source = Path(self.path.get())
                if not source.is_file():
                    raise ValueError('请先选择本地文件。')
                data, count, hz = None, 1, 1
            else:
                value = self.contents.get('1.0', 'end-1c')
                data = bytes.fromhex(value) if self.data_type.get() == '十六进制' else value.encode('utf-8')
                if not 1 <= len(data) <= data_link.MAX_PACKET:
                    raise ValueError(f'发送内容须为 1–{data_link.MAX_PACKET} 字节。')
                count, hz = int(self.count.get()), float(self.frequency.get())
                if not 1 <= count <= 5000 or not 0.1 <= hz <= 10:
                    raise ValueError('请输入 1–5000 次和 0.1–10 Hz。')
                source = None
            key = data_link.load_key()
        except (OSError, ValueError) as error:
            self.status.set(str(error))
            return
        self.stop.clear()
        self.progress.configure(value=0)
        self.status.set('正在等待车端确认…')
        self.send_button.configure(state='disabled')
        self.cancel_button.configure(text='取消传输')
        for field in self.fields:
            field.configure(state='disabled')
        self.worker = threading.Thread(target=self.send, args=(route, station.config.copy(), key, source, data, count, hz),
                                       name='yrt-data-transfer')
        self.worker.start()
        self.after(80, self.refresh)

    def send(self, route, config, key, source, data, count, hz):
        position = 0.0
        try:
            with fusion.open_sender(route, config) as connection:
                channel = data_link.ReplyChannel(connection, route, key)
                for index in range(count):
                    started = time.monotonic()
                    with (source.open('rb') if source else BytesIO(data)) as stream:
                        size = os.fstat(stream.fileno()).st_size if source else len(data)

                        def update(sent, total):
                            if source:
                                self.messages.put((100 * sent / total, f'车端已确认 {sent:,} / {total:,} 字节'))

                        name = data_link.upload(channel, stream, size, source.name if source else '',
                                                source is None, self.stop, update)
                    position = 100 * (index + 1) / count
                    if source is None:
                        self.messages.put((position, f'车端已保存 {index + 1} / {count} 包'))
                    if index + 1 < count and self.stop.wait(max(0, 1 / hz - (time.monotonic() - started))):
                        raise InterruptedError('已取消。')
            detail = name if source else f'{count} 包 · 最近一包 {name}'
            self.messages.put((100, f'车端已保存到 received 目录 · {detail}'))
        except (OSError, ValueError, subprocess.SubprocessError) as error:
            self.messages.put((position, f'传输结束 · {error}'))

"""Desktop input worker. Tk objects are owned by the video window."""

import http.client
import ipaddress
import json
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
from collections import deque
from tempfile import TemporaryFile
import threading
import time

import data_link
import fusion
import nx_transport
from control_protocol import LIMIT, ControlHTTPS, identifier
from controller_probe import State, open_xinput, read_gamepad


STATE_TEXT = {
    'offline': '等待车端遥控服务',
    'usb_offline': '3588 未连接底盘 USB',
    'busy': '车端正由另一条链路控制',
    'locked': '摇杆回中，按原装解锁键',
    'rearming': '等待车端确认新会话，请保持摇杆回中',
    'armed': '遥控已解锁',
    'armed_stale': '已解锁；链路短暂中断，控制输出已置中',
}


class PolledGamepad:
    """Sample the Start press independently of network requests."""

    def __init__(self, read):
        self.read = read
        self.lock = threading.Lock()
        self.stop = threading.Event()
        self.sample = False, [0] * 6
        self.pressed_at = None
        self.pulse_until = 0.0
        self.thread = threading.Thread(target=self.poll, name='yrt-remote-gamepad', daemon=True)
        self.thread.start()

    @staticmethod
    def neutral(values):
        return all(abs(axis) <= 4096 for axis in values[:4]) and max(values[4:]) <= 8

    def poll(self):
        was_pressed = True
        while not self.stop.is_set():
            connected, values, pressed = self.read()
            with self.lock:
                self.sample = connected, values
                if not connected or not self.neutral(values):
                    self.pressed_at = None
                    self.pulse_until = 0.0
                elif pressed and not was_pressed:
                    self.pressed_at = time.monotonic()
            was_pressed = pressed or not connected
            self.stop.wait(0.01)

    def take(self, allow_unlock=False, hold=0.0):
        with self.lock:
            connected, values = self.sample
            pressed_at, self.pressed_at = self.pressed_at, None
            now = time.monotonic()
            if not allow_unlock or not connected or not self.neutral(values):
                self.pulse_until = 0.0
                return connected, values, False
            edge = pressed_at is not None and now - pressed_at < data_link.CONTROL_MAX_AGE
            if edge:
                self.pulse_until = now + hold
            unlock = edge or now < self.pulse_until
        return connected, values, unlock

    def close(self):
        self.stop.set()
        self.thread.join()


class RemoteControl:
    def __init__(self, route, config):
        self.config = config.copy()
        self.route = route
        self.stop = threading.Event()
        self.process = None
        self.status = '正在连接遥控…'
        self.session = secrets.token_hex(16)
        self.thread = threading.Thread(target=self.run, name='yrt-remote-control', daemon=True)
        self.thread.start()

    def close(self):
        self.stop.set()
        process = self.process
        if process and process.poll() is None:
            try:
                process.terminate()
            except OSError:
                pass

    def run(self):
        try:
            self.get_state, self.state = open_xinput(), State()
            slots = [slot for slot in range(4) if read_gamepad(self.get_state, self.state, slot)[0]]
            if len(slots) != 1:
                raise OSError('请只连接一个原装遥控器接收器')
            self.slot = slots[0]
            if self.route == 'lora':
                self.lora()
            elif self.route == 'lte':
                self.gateway()
            else:
                self.bridge()
        except (OSError, ValueError, http.client.HTTPException) as error:
            if not self.stop.is_set():
                self.status = str(error)

    def frame(self, seq, state, sample=None):
        if sample is None:
            sample = read_gamepad(self.get_state, self.state, self.slot, include_triggers=True)
        connected, values, unlock = sample
        self.status = STATE_TEXT.get(state, STATE_TEXT['offline']) if connected else '遥控器已断开'
        if not connected or self.stop.is_set():
            values, unlock = [0] * 6, False
        return {'seq': seq, 'session': self.session, 'connected': connected and not self.stop.is_set(),
                'input': values, 'unlock': unlock}

    def lora(self):
        key = data_link.load_key()
        with fusion.open_sender('lora', self.config) as port:
            channel = data_link.ReplyChannel(port, 'lora', key)
            gamepad = PolledGamepad(lambda: read_gamepad(
                self.get_state, self.state, self.slot, include_triggers=True))
            try:
                while not self.stop.is_set():
                    port.reset_input_buffer()
                    channel.buffer.clear()
                    gamepad.take()
                    try:
                        self.lora_session(channel, key, gamepad)
                    except TimeoutError:
                        gamepad.take()
                        self.status = 'LoRa 等待回执超时，正在重连；连接后请重新解锁'
                        self.stop.wait(0.15)
            finally:
                gamepad.close()

    LORA_RATE = 25.0
    LORA_REFRESH = 2.0

    def lora_session(self, channel, key, gamepad):
        transfer = secrets.randbits(64)
        self.session = secrets.token_hex(16)
        reply = channel.exchange(data_link.HELLO, transfer, 0, data_link.HELLO_PIPELINED,
                                 data_link.CONTROL_ACK, self.stop, timeout=0.8, attempts=2)
        if len(reply) <= 6 or bytes(reply[:1]) != data_link.HELLO_PIPELINED:
            raise OSError('车端 LoRa 还没升级到流水线协议，请更新车端。')
        sequence = int.from_bytes(reply[2:6], 'big')
        state = bytes(reply[6:]).decode('ascii', 'replace')
        interval = 1.0 / self.LORA_RATE
        due = time.monotonic()
        next_refresh = time.monotonic() + self.LORA_REFRESH
        try:
            while not self.stop.is_set():
                if time.monotonic() >= next_refresh:
                    try:
                        reply = channel.exchange(data_link.HELLO, transfer, 0,
                                                 data_link.HELLO_PIPELINED, data_link.CONTROL_ACK,
                                                 self.stop, timeout=0.6, attempts=1)
                    except TimeoutError:
                        reply = b''
                    if len(reply) > 6:
                        sequence = max(sequence, int.from_bytes(reply[2:6], 'big'))
                        state = bytes(reply[6:]).decode('ascii', 'replace')
                    next_refresh = time.monotonic() + self.LORA_REFRESH
                    due = time.monotonic()
                    continue
                sequence += 1
                frame = self.frame(sequence, state, gamepad.take(allow_unlock=state == 'locked',
                                                                 hold=0.50))
                flags = int(frame['connected']) | (int(frame['unlock']) << 1)
                body = data_link.CONTROL_SAMPLE.pack(b'\x00' * 8, flags, *frame['input'])[8:]
                channel.send(data_link.encode_compact(key, transfer, sequence, body))
                due += interval
                delay = due - time.monotonic()
                if delay > 0:
                    self.stop.wait(delay)
                else:
                    due = time.monotonic()
        finally:
            try:
                body = data_link.CONTROL_SAMPLE.pack(b'\x00' * 8, 0, 0, 0, 0, 0, 0, 0)[8:]
                channel.send(data_link.encode_compact(key, transfer, sequence + 1, body))
            except (OSError, ValueError):
                pass

    def bridge(self):
        ssh = shutil.which('ssh.exe')
        if not ssh:
            raise OSError('Windows 未安装 OpenSSH 客户端')
        host = str(ipaddress.IPv4Address(self.config['wifi_peer']))
        command = [ssh, '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=4',
                   '-o', 'ServerAliveInterval=2', '-o', 'ServerAliveCountMax=2',
                   'ztl@' + host, 'exec python3 /opt/yrt-remote-control/control_receiver.py bridge']
        if self.route == 'nx':
            command = nx_transport.command(ssh, self.config, 'control')
        with TemporaryFile() as errors:
            with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                  stderr=errors, creationflags=subprocess.CREATE_NO_WINDOW) as process:
                self.process = process
                try:
                    while not self.stop.is_set():
                        cycle_started = time.monotonic()
                        line = process.stdout.readline(LIMIT + 1)
                        if not line or len(line) > LIMIT:
                            break
                        reply = json.loads(line)
                        if not isinstance(reply, dict) or type(reply.get('seq')) is not int:
                            raise OSError('车端返回了无效的遥控请求')
                        data = json.dumps(self.frame(reply['seq'], reply.get('state')))
                        process.stdin.write((data + '\n').encode('ascii'))
                        process.stdin.flush()
                        self.stop.wait(max(0, 1 / 60 - (time.monotonic() - cycle_started)))
                finally:
                    if process.poll() is None:
                        process.terminate()
                    self.process = None
            if not self.stop.is_set():
                errors.seek(0)
                lines = errors.read(2048).decode('utf-8', 'replace').strip().splitlines()
                raise OSError('网桥遥控已断开' + (f'，{lines[-1]}' if lines else ''))

    def gateway(self):
        gamepad = PolledGamepad(lambda: read_gamepad(
            self.get_state, self.state, self.slot, include_triggers=True))
        try:
            while not self.stop.is_set():
                gamepad.take()
                self.session = secrets.token_hex(16)
                try:
                    self.gateway_session(gamepad)
                except (socket.timeout, TimeoutError, ConnectionError,
                        http.client.IncompleteRead, OSError):
                    if not self.stop.is_set():
                        self.status = '4G 遥控连接中断，正在重连；连接后请重新解锁'
                        self.stop.wait(0.2)
        finally:
            gamepad.close()

    # One request/response at a time costs a full round trip per frame, so the
    # stick position is only sampled every ~95 ms. Three requests in flight let
    # a fresh sample leave every 33 ms while each individual round trip still
    # takes its 95 ms.
    PIPELINE_LINKS = 5
    PIPELINE_RATE = 40.0
    OFFLINE_AFTER = 1.5        # 车端 nonce 断多久才判离线；单次抖动不该闪

    def log_link_event(self, kind, **fields):
        """把链路异常写进 logs/link-YYYYMMDD.jsonl，出问题时能对时间点。"""
        directory = self.config.get('logs')
        if not directory:
            return
        record = {'t': time.strftime('%Y-%m-%d %H:%M:%S'), 'kind': kind}
        record.update(fields)
        try:
            path = Path(directory) / f"link-{time.strftime('%Y%m%d')}.jsonl"
            with path.open('a', encoding='utf-8') as file:
                file.write(json.dumps(record, ensure_ascii=False) + '\n')
        except OSError:
            pass

    def gateway_session(self, gamepad):
        url = self.config.get('gateway_url', '')
        token = self.config.get('gateway_token', '')
        links = [ControlHTTPS(url, token) for _ in range(self.PIPELINE_LINKS)]
        lock = threading.Lock()
        readiness = threading.Condition(lock)
        pending = deque(maxlen=1)   # newest frame waiting for a free connection
        shared = {'nonce': None, 'state': 'offline', 'fails': 0,
                  'gap_since': None, 'last_nonce': time.monotonic(), 'announced': False,
                  'error': None}
        seq = 0
        closing = threading.Event()

        def worker(link):
            while not closing.is_set():
                with readiness:
                    readiness.wait_for(lambda: pending or closing.is_set(), timeout=0.05)
                    if closing.is_set():
                        return
                    body = pending.pop() if pending else None
                if body is None:
                    continue
                try:
                    reply = link.exchange('pc', body)
                except (socket.timeout, TimeoutError, ConnectionError,
                        http.client.HTTPException, OSError) as failure:
                    with readiness:
                        shared['fails'] += 1
                        fails = shared['fails']
                        if fails >= 3 * self.PIPELINE_LINKS:
                            shared['error'] = failure
                            closing.set()
                            readiness.notify_all()
                    self.log_link_event('fail', detail=str(failure)[:120], fails=fails)
                    continue
                if not isinstance(reply, dict):
                    continue
                nonce = reply.get('nonce')
                with readiness:
                    shared['fails'] = 0
                    now = time.monotonic()
                    if identifier(nonce):
                        shared['nonce'] = nonce
                        shared['gap_since'] = None
                        shared['last_nonce'] = now
                    else:
                        shared['nonce'] = None
                        if shared['gap_since'] is None:
                            shared['gap_since'] = now
                            age = now - shared['last_nonce']
                            self.log_link_event('nonce_missing', age_ms=round(age * 1000))
                    if isinstance(reply.get('state'), str):
                        shared['state'] = reply['state']

        workers = [threading.Thread(target=worker, args=(link,), daemon=True) for link in links]
        for thread in workers:
            thread.start()
        saw_locked = unlock_sent = False
        try:
            interval = 1.0 / self.PIPELINE_RATE
            due = time.monotonic()
            while not self.stop.is_set():
                with readiness:
                    failure = shared['error']
                    nonce, state = shared['nonce'], shared['state']
                    gap_since, announced = shared['gap_since'], shared['announced']
                    now = time.monotonic()
                    stale = gap_since is not None and now - gap_since > self.OFFLINE_AFTER
                    flip = None
                    if stale != announced:
                        shared['announced'] = stale
                        flip = stale
                        gap_ms = round((now - gap_since) * 1000) if gap_since else 0
                if failure is not None:
                    raise OSError(str(failure))
                if flip is True:
                    self.status = STATE_TEXT['offline']
                    self.log_link_event('offline', gap_ms=gap_ms)
                elif flip is False:
                    self.log_link_event('online', gap_ms=gap_ms)
                seq += 1
                if nonce:
                    if state == 'locked':
                        saw_locked = True
                    elif state in ('usb_offline', 'busy'):
                        saw_locked = unlock_sent = False
                    connected, values, unlock = gamepad.take(allow_unlock=state == 'locked', hold=0.26)
                    unlock_sent = unlock_sent or unlock
                    if not (saw_locked and unlock_sent and state in ('armed', 'armed_stale')):
                        values = [0] * 6
                        if state in ('armed', 'armed_stale'):
                            state = 'rearming'
                    body = {'nonce': nonce, 'frame': self.frame(seq, state, (connected, values, unlock))}
                else:
                    gamepad.take()
                    body = {}
                with readiness:
                    # Supersede any frame nobody picked up yet: sending an old
                    # stick position late is worse than skipping it.
                    pending.clear()
                    pending.append(body)
                    readiness.notify()
                due += interval
                delay = due - time.monotonic()
                if delay <= 0:
                    due = time.monotonic()
                    delay = 0
                self.stop.wait(delay)
        finally:
            closing.set()
            with readiness:
                readiness.notify_all()
            for thread in workers:
                thread.join(timeout=1.0)
            if self.stop.is_set():
                with readiness:
                    nonce = shared['nonce']
                if nonce:
                    try:
                        # Mirror Wi-Fi shutdown: explicitly neutralize and disarm on Stop.
                        frame = {'seq': seq + 1, 'session': self.session, 'connected': False,
                                 'input': [0] * 6, 'unlock': False}
                        links[0].exchange('pc', {'nonce': nonce, 'frame': frame})
                    except (OSError, ValueError, http.client.HTTPException):
                        pass
            for link in links:
                link.close()

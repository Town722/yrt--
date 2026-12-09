"""Serve the chassis USB port on NX using expiring reports from RK3588."""

import json
import os
from pathlib import Path
import select
import signal
import socket
import struct
import subprocess
import threading
import time

import auto_drive
from usb_receiver_probe import CONFIGFS, NEUTRAL, end_probe, run


REQUEST = struct.Struct('!II?')
RESPONSE = struct.Struct('!II20s')
HELLO = b'YRT1'
LINK_TIMEOUT = 0.06
KEY = Path('/etc/yrt-remote-control/nx-link.key')
KNOWN = Path('/etc/yrt-remote-control/rk.known_hosts')
AUTO_SOCKET = Path('/run/yrt-nx-chassis/auto.sock')


class UsbReports:
    def __init__(self):
        self.lock = threading.Lock()
        self.auto_lock = threading.Lock()
        self.auto = auto_drive.AutoDrive()
        self.generation = 0
        self.ready = False
        self.report, self.expires = NEUTRAL, 0

    def usb_connected(self):
        with self.auto_lock:
            self.auto.disarm()
        with self.lock:
            self.generation += 1
            self.ready = True
            self.report, self.expires = NEUTRAL, 0

    def disable(self):
        with self.auto_lock:
            self.auto.disarm()
        with self.lock:
            self.generation += 1
            self.ready = False
            self.report, self.expires = NEUTRAL, 0

    def get(self):
        now = time.monotonic()
        with self.lock:
            fresh = self.ready and now < self.expires
            human = self.report
        with self.auto_lock:
            self.auto.observe_human(human, fresh, now)
            if fresh and not auto_drive.neutral(human):
                return human
            automatic = self.auto.report(now) if fresh else None
        if automatic is not None:
            return automatic
        return human if fresh else NEUTRAL


def read_exact(reader, size, timeout):
    data = bytearray()
    end = time.monotonic() + timeout
    while len(data) < size:
        remaining = end - time.monotonic()
        if remaining <= 0 or not select.select([reader], [], [], remaining)[0]:
            raise OSError('RK3588 report timed out')
        chunk = os.read(reader.fileno(), size - len(data))
        if not chunk:
            raise OSError('RK3588 report link closed')
        data.extend(chunk)
    return data


def exchange(drive, stop):
    command = ['/usr/bin/ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=3',
               '-o', 'StrictHostKeyChecking=yes', '-o', 'IdentitiesOnly=yes',
               '-o', 'UserKnownHostsFile=' + str(KNOWN), '-i', str(KEY),
               'ztl@192.168.138.1', 'yrt-usb-reports']
    while not stop.is_set():
        try:
            with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0) as link:
                try:
                    if read_exact(link.stdout, len(HELLO), 4) != HELLO:
                        raise OSError('Invalid RK3588 report handshake')
                    for sequence in range(1, 2**32):
                        if stop.is_set():
                            return
                        with drive.lock:
                            ready, generation = drive.ready, drive.generation
                        started = time.monotonic()
                        link.stdin.write(REQUEST.pack(sequence, generation, ready))
                        received, ttl_us, report = RESPONSE.unpack(read_exact(link.stdout, RESPONSE.size, LINK_TIMEOUT))
                        if received != sequence or report[:2] != NEUTRAL[:2]:
                            raise OSError('Invalid RK3588 report')
                        # The expiry uses the request start, so wire delay consumes budget.
                        with drive.lock:
                            if ready and drive.ready and generation == drive.generation:
                                drive.report = report
                                drive.expires = started + min(LINK_TIMEOUT, ttl_us / 1e6)
                        stop.wait(max(0, 0.0125 - (time.monotonic() - started)))
                finally:
                    if link.poll() is None:
                        link.terminate()
                        try:
                            link.wait(timeout=0.5)
                        except subprocess.TimeoutExpired:
                            link.kill()
        except (OSError, ValueError) as error:
            print('NX report link: {}'.format(error), flush=True)
        finally:
            with drive.lock:
                drive.report, drive.expires = NEUTRAL, 0
        stop.wait(0.25)


def serve_auto(drive, stop):
    """Accept armed automatic commands on a local socket, never from the network."""
    try:
        AUTO_SOCKET.parent.mkdir(parents=True, exist_ok=True)
    except OSError:
        pass
    try:
        AUTO_SOCKET.unlink()
    except OSError:
        pass
    sock = socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM)
    try:
        sock.bind(str(AUTO_SOCKET))
        os.chmod(str(AUTO_SOCKET), 0o660)
        sock.settimeout(0.25)
        while not stop.is_set():
            try:
                payload = sock.recv(512)
            except socket.timeout:
                continue
            except OSError:
                break
            try:
                message = json.loads(payload.decode('utf-8'))
            except (UnicodeDecodeError, ValueError):
                continue
            if not isinstance(message, dict):
                continue
            now = time.monotonic()
            with drive.auto_lock:
                if message.get('arm') is True:
                    accepted = drive.auto.arm(message.get('session'), now)
                    print('auto drive: {}'.format('armed' if accepted else 'refused'), flush=True)
                elif message.get('arm') is False:
                    drive.auto.disarm()
                    print('auto drive: released', flush=True)
                else:
                    drive.auto.apply(message, now)
    finally:
        sock.close()
        try:
            AUTO_SOCKET.unlink()
        except OSError:
            pass


def main():
    controller = Path('/sys/class/udc/3550000.xudc')
    stock = CONFIGFS / 'l4t' / 'UDC'
    service = 'nv-l4t-usb-device-mode.service'
    if not controller.is_dir() or not KEY.is_file() or not KNOWN.is_file():
        raise OSError('NX USB controller or RK3588 SSH pairing is unavailable')
    if not stock.is_file() or stock.read_text(encoding='ascii').strip() != controller.name:
        raise OSError('NVIDIA USB device configuration is not bound to the expected controller')
    signal.signal(signal.SIGTERM, end_probe)
    signal.signal(signal.SIGHUP, end_probe)
    drive = UsbReports()
    stop = threading.Event()
    threading.Thread(target=serve_auto, args=(drive, stop), daemon=True).start()
    try:
        subprocess.run(['systemctl', 'stop', service], check=True, timeout=12)
        if stock.parent.exists():
            raise OSError('NVIDIA USB device mode did not release its gadget')
        run(0, hid=True, drive=drive, input_handler=exchange, log_reports=False,
            controller=controller, stock_gadget='l4t')
    finally:
        stop.set()
        subprocess.run(['systemctl', 'start', service], check=True, timeout=12)


if __name__ == '__main__':
    main()

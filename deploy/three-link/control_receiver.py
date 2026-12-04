#!/usr/bin/env python3
"""Receive desktop control over the Wi-Fi bridge, LTE gateway or LoRa."""

import argparse
from collections import deque
from contextlib import ExitStack
import http.client
import json
import os
from pathlib import Path
import secrets
import socket
import socketserver
import sys
import threading
import time

from control_protocol import BRIDGE_MAX_AGE, LIMIT, LTE_MAX_AGE, ControlHTTPS, identifier, valid_frame
from data_link import CONTROL_MAX_AGE, CONTROL_SOCKET
from usb_receiver_probe import FreeDrive, NEUTRAL, run


SOCKET = Path('/run/yrt-remote-control/operator.sock')
USB_REPORTS = SOCKET.with_name('usb-reports.sock')
BRIDGE_POLL_INTERVAL = 1 / 125
LTE_RETRY_DELAY = 0.25
LORA_REPORT_HOLD = 0.30
LORA_REPORT_MAX_AGE = 0.45
LTE_HOLD = 0.75          # 4G 收不到新帧后还保持多久再归中（原来等于 0.45 的时效窗）


class Control:
    def __init__(self):
        self.lock = threading.Lock()
        self.drive = FreeDrive(raw_input=True)
        self.usb_ready = False
        self.owner = None
        self.deadline = 0
        self.sequence = 0

    def usb_connected(self):
        with self.lock:
            self.usb_ready = True

    def disable(self):
        with self.lock:
            self.usb_ready = False
            self.drive.expire()
            self.owner = None

    def drop_bridge(self, session):
        with self.lock:
            if self.owner == ('bridge', session):
                self.drive.expire()
                self.owner = None

    def accept(self, route, frame, deadline):
        now = time.monotonic()
        if deadline <= now or not valid_frame(frame):
            return False
        identity = route, frame['session']
        with self.lock:
            if not self.usb_ready:
                return False
            if identity != self.owner:
                if not frame['connected'] or (self.owner and now < self.deadline):
                    return False
                self.drive.expire()
                self.owner, self.sequence = identity, 0
            if frame['seq'] <= self.sequence:
                return False
            if route == 'lora' and now >= self.deadline:
                self.drive.expire()
            if route == 'lora':
                # The challenge bounds acceptance. Between accepted samples,
                # account for the half-duplex turnaround with a separate watchdog.
                deadline = min(now + LORA_REPORT_HOLD,
                               deadline - CONTROL_MAX_AGE + LORA_REPORT_MAX_AGE)
            if route == 'lte':
                # 时效窗仍按 0.45s 判帧新不新，但已经收到的指令再多保持一会儿，
                # 免得网关偶尔 500ms 停顿一下车就归中。
                deadline = now + LTE_HOLD
            self.sequence = frame['seq']
            self.deadline = deadline
            self.drive.update(frame['connected'], frame['input'], frame['unlock'], now, deadline=deadline)
            if route == 'lora' and not frame['connected']:
                self.owner, self.deadline = None, 0
            return True

    def get(self):
        with self.lock:
            return self.drive.get() if self.usb_ready else NEUTRAL

    def remote_report(self):
        with self.lock:
            ttl_us = max(0, int((self.deadline - time.monotonic()) * 1_000_000))
            if not self.usb_ready or not ttl_us:
                return 0, NEUTRAL
            return ttl_us, self.drive.get()

    def state(self, route):
        with self.lock:
            if not self.usb_ready:
                return 'usb_offline'
            fresh = time.monotonic() < self.deadline
            if fresh and self.owner and self.owner[0] != route:
                return 'busy'
            if self.drive.armed:
                return 'armed' if fresh else 'armed_stale'
            return 'locked'


class Operator(socketserver.StreamRequestHandler):
    def handle(self):
        control = self.server.control
        session = None
        self.request.settimeout(BRIDGE_MAX_AGE)
        try:
            for seq in range(1, 2**31):
                deadline = time.monotonic() + BRIDGE_MAX_AGE
                prompt = {'seq': seq, 'state': control.state('bridge')}
                self.wfile.write(json.dumps(prompt).encode('ascii') + b'\n')
                line = self.rfile.readline(LIMIT + 1)
                if not line or len(line) > LIMIT:
                    return
                frame = json.loads(line)
                if not valid_frame(frame) or frame['seq'] != seq:
                    return
                if session is not None and session != frame['session']:
                    return
                session = frame['session']
                control.accept('bridge', frame, deadline)
                time.sleep(BRIDGE_POLL_INTERVAL)
        except (OSError, ValueError):
            return
        finally:
            if session is not None:
                control.drop_bridge(session)


class Server(socketserver.ThreadingUnixStreamServer):
    daemon_threads = True


class LoRaOperator(socketserver.StreamRequestHandler):
    def handle(self):
        self.request.settimeout(0.15)
        control = self.server.control
        try:
            line = self.rfile.readline(LIMIT + 1)
            if len(line) > LIMIT:
                return
            request = json.loads(line)
            frame, deadline = request.get('frame'), request.get('deadline')
            if (type(deadline) in (int, float) and
                    0 < deadline - time.monotonic() <= CONTROL_MAX_AGE and valid_frame(frame)):
                control.accept('lora', frame, deadline)
            self.wfile.write(json.dumps({'state': control.state('lora')}).encode('ascii') + b'\n')
        except (OSError, ValueError, AttributeError):
            return


class UsbReportOperator(socketserver.StreamRequestHandler):
    def handle(self):
        from nx_chassis_usb import HELLO, REQUEST, RESPONSE

        if not self.server.peer.acquire(blocking=False):
            return
        control = self.server.control
        previous = None
        self.request.settimeout(0.15)
        try:
            self.wfile.write(HELLO)
            for expected in range(1, 2**32):
                message = self.rfile.read(REQUEST.size)
                if len(message) != REQUEST.size:
                    return
                sequence, generation, ready = REQUEST.unpack(message)
                if sequence != expected:
                    return
                identity = generation, ready
                if identity != previous:
                    control.disable()
                    if ready:
                        control.usb_connected()
                    previous = identity
                ttl, report = control.remote_report()
                self.wfile.write(RESPONSE.pack(sequence, ttl, report))
        except OSError:
            return
        finally:
            control.disable()
            self.server.peer.release()


def bridge(path=SOCKET):
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as conn:
        conn.connect(str(path))

        def send():
            try:
                while chunk := sys.stdin.buffer.read1(4096):
                    conn.sendall(chunk)
                conn.shutdown(socket.SHUT_WR)
            except OSError:
                pass

        threading.Thread(target=send, daemon=True).start()
        while chunk := conn.recv(4096):
            sys.stdout.buffer.write(chunk)
            sys.stdout.buffer.flush()


def lte_connection():
    import vehicle_agent

    agent = vehicle_agent.Agent()
    if not vehicle_agent.LTE_INTERFACE:
        raise OSError('车端 4G 网口未设置')

    class ControlBoundHTTPSConnection(vehicle_agent.BoundHTTPSConnection):
        def connect(self):
            super().connect()
            self.sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

    return ControlHTTPS(agent.base, agent.token, ControlBoundHTTPSConnection)


def lte_heartbeat(control, stop, recent, challenge_lock, delay):
    if stop.wait(delay):
        return
    while not stop.is_set():
        link = None
        try:
            link = lte_connection()
            while not stop.is_set():
                nonce, sent = secrets.token_hex(16), time.monotonic()
                with challenge_lock:
                    recent.append((nonce, sent))
                reply = link.exchange('vehicle-heartbeat', {'nonce': nonce, 'state': control.state('lte')})
                if not (isinstance(reply, dict) and reply.get('active')):
                    stop.wait(0.1)
        except (OSError, ValueError, http.client.HTTPException) as error:
            print(f'4G control heartbeat: {error}', flush=True)
            stop.wait(LTE_RETRY_DELAY)
        finally:
            if link:
                link.close()


def lte_watch(control, stop, recent, challenge_lock):
    while not stop.is_set():
        link = None
        try:
            link = lte_connection()
            ages = []
            expired = 0
            max_gap_ms = 0
            last_accepted = None
            last_log = time.monotonic()
            for index, reply in enumerate(link.watch_vehicle()):
                if stop.is_set():
                    return
                if index == 0:
                    print('4G control stream connected', flush=True)
                nonce = reply.get('nonce')
                now = time.monotonic()
                if identifier(nonce):
                    with challenge_lock:
                        issued = next((sent for candidate, sent in reversed(recent) if candidate == nonce), None)
                    if issued is not None:
                        if now >= issued + LTE_MAX_AGE:
                            expired += 1
                        elif control.accept('lte', reply.get('frame'), issued + LTE_MAX_AGE):
                            ages.append(round((now - issued) * 1000))
                            if last_accepted is not None:
                                max_gap_ms = max(max_gap_ms, round((now - last_accepted) * 1000))
                            last_accepted = now
                if now - last_log >= 5:
                    if ages or expired:
                        age_summary = '—' if not ages else f'{min(ages)}/{sorted(ages)[len(ages) // 2]}/{max(ages)}'
                        print(f'4G control stream: accepted={len(ages)} expired={expired} '
                              f'challenge_age_ms(min/median/max)={age_summary} max_gap_ms={max_gap_ms}',
                              flush=True)
                    else:
                        last_accepted = None
                    ages.clear()
                    expired = max_gap_ms = 0
                    last_log = now
        except (OSError, ValueError, http.client.HTTPException) as error:
            print(f'4G control stream: {error}', flush=True)
        finally:
            if link:
                link.close()
        stop.wait(LTE_RETRY_DELAY)


def serve(*, remote_usb=False):
    control = Control()
    stop = threading.Event()
    SOCKET.unlink(missing_ok=True)
    Path(CONTROL_SOCKET).unlink(missing_ok=True)
    USB_REPORTS.unlink(missing_ok=True)
    with ExitStack() as stack:
        server = stack.enter_context(Server(str(SOCKET), Operator))
        lora_server = stack.enter_context(Server(CONTROL_SOCKET, LoRaOperator))
        server.control = control
        lora_server.control = control
        os.chmod(SOCKET, 0o660)
        os.chmod(CONTROL_SOCKET, 0o660)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        threading.Thread(target=lora_server.serve_forever, daemon=True).start()
        if remote_usb:
            reports = stack.enter_context(Server(str(USB_REPORTS), UsbReportOperator))
            reports.control = control
            reports.peer = threading.Lock()
            os.chmod(USB_REPORTS, 0o660)
            threading.Thread(target=reports.serve_forever, daemon=True).start()
        recent = deque(maxlen=32)
        challenge_lock = threading.Lock()
        sys.path.insert(0, '/opt/yrt-mobile-gateway')
        threading.Thread(target=lte_watch, args=(control, stop, recent, challenge_lock), daemon=True).start()
        for delay in (0, 0.06, 0.12, 0.18, 0.24):
            threading.Thread(target=lte_heartbeat, args=(control, stop, recent, challenge_lock, delay),
                             daemon=True).start()
        try:
            last_error = None
            if remote_usb:
                stop.wait()
            else:
                while not stop.is_set():
                    try:
                        run(0, hid=True, drive=control, input_handler=None, log_reports=False)
                        break
                    except OSError as error:
                        # No chassis on the OTG port yet. Stay up and keep
                        # reporting usb_offline: a dead service looks exactly
                        # like a dropped link on the ground station, and the
                        # operator then blames the radio instead of the cable.
                        control.disable()
                        if str(error) != last_error:
                            print(f'chassis usb unavailable: {error}', flush=True)
                            last_error = str(error)
                        stop.wait(5.0)
        finally:
            stop.set()
            lora_server.shutdown()
            server.shutdown()
            if remote_usb:
                reports.shutdown()
                USB_REPORTS.unlink(missing_ok=True)
            SOCKET.unlink(missing_ok=True)
            Path(CONTROL_SOCKET).unlink(missing_ok=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=('serve', 'bridge', 'serve-nx', 'usb-reports'))
    args = parser.parse_args()
    if args.mode in ('bridge', 'usb-reports'):
        bridge(USB_REPORTS if args.mode == 'usb-reports' else SOCKET)
    else:
        serve(remote_usb=args.mode == 'serve-nx')

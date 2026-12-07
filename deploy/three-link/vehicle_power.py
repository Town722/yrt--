"""Graceful power-off of NX first, then RK3588, over the bridge."""

import argparse
from contextlib import contextmanager
import ipaddress
from pathlib import Path
import shutil
import socket
import subprocess
import threading
import time


HELPER = '/usr/local/sbin/yrt-poweroff'
SCRIPT = '/usr/local/lib/yrt/vehicle_power.py'
NX_IP = '192.168.138.2'
CHECKED = 'YRT_POWER_READY'
SCHEDULED = 'YRT_POWER_SCHEDULED'
STAGES = {
    'CHECKING': '正在检查两块板的关机权限…',
    'NX_SCHEDULED': 'NX 已接受关机，等待它离线…',
    'NX_OFFLINE': 'NX 的 SSH 已离线，正在给 RK3588 发送关机指令…',
    'RK_SCHEDULED': 'RK3588 已接受关机，等待它离线…',
}


def wait_offline(host, *, limit=45):
    """Require consecutive failed connections after the deferred timer starts."""
    deadline = time.monotonic() + limit
    missed = 0
    while time.monotonic() < deadline:
        try:
            with socket.create_connection((host, 22), timeout=1):
                pass
            missed = 0
        except OSError:
            missed += 1
            if missed >= 3:
                return True
        time.sleep(1)
    return False


def nx_command(action):
    config = Path.home() / '.config' / 'yrt'
    return [
        '/usr/bin/ssh', '-T', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes',
        '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=4',
        '-o', 'UserKnownHostsFile=' + str(config / 'nx-camera.known_hosts'),
        '-i', str(config / 'nx-power.key'), 'nx36680001@' + NX_IP, action,
    ]


def run_ack(command, expected, board):
    result = subprocess.run(command, capture_output=True, text=True, timeout=10)
    if result.returncode or expected not in result.stdout.splitlines():
        detail = result.stderr.strip() or result.stdout.strip()
        raise OSError(f'{board} 未确认操作' + (f'（{detail}）' if detail else ''))


@contextmanager
def power_lock():
    import fcntl

    directory = Path.home() / '.cache' / 'yrt'
    directory.mkdir(mode=0o700, parents=True, exist_ok=True)
    with (directory / 'poweroff.lock').open('a') as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise OSError('车端已有一项关机操作') from error
        yield


def shutdown_on_rk(check_only=False):
    with power_lock():
        print('CHECKING', flush=True)
        run_ack(['/usr/bin/sudo', '-n', HELPER, 'check'], CHECKED, 'RK3588')
        run_ack(nx_command('check'), CHECKED, 'NX')
        if check_only:
            print(CHECKED, flush=True)
            return
        run_ack(nx_command('poweroff'), SCHEDULED, 'NX')
        print('NX_SCHEDULED', flush=True)
        time.sleep(7)
        if not wait_offline(NX_IP, limit=37):
            raise OSError('NX 关机超时，RK3588 保持开机')
        print('NX_OFFLINE', flush=True)
        run_ack(['/usr/bin/sudo', '-n', HELPER, 'poweroff'], SCHEDULED, 'RK3588')
        print('RK_SCHEDULED', flush=True)


def request_poweroff(host, update, *, check_only=False):
    host = str(ipaddress.IPv4Address(host))
    ssh = shutil.which('ssh.exe')
    if not ssh:
        raise OSError('找不到 Windows OpenSSH 客户端')
    command = [ssh, '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5',
               '-o', 'StrictHostKeyChecking=yes', '-o', 'ServerAliveInterval=2',
               '-o', 'ServerAliveCountMax=3', 'ztl@' + host,
               '/usr/bin/python3 ' + SCRIPT + (' --check' if check_only else '')]
    expected = CHECKED if check_only else 'RK_SCHEDULED'
    with subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          text=True, encoding='utf-8', errors='replace',
                          creationflags=subprocess.CREATE_NO_WINDOW) as process:
        timeout = threading.Timer(75, process.kill)
        timeout.start()
        acknowledged = False
        detail = ''
        try:
            for line in process.stdout:
                stage = line.strip()
                if stage in STAGES:
                    update(STAGES[stage])
                elif stage:
                    detail = stage
                acknowledged |= stage == expected
            success = process.wait() == 0 and acknowledged
        finally:
            timeout.cancel()
    if not success:
        raise OSError(detail or '无法确认两块板的关机状态')
    if check_only:
        return
    time.sleep(7)
    if not wait_offline(host):
        raise OSError('RK3588 已接受关机，但 SSH 还未离线')
    update('两块板均已接受关机指令，SSH 已离线。请确认板卡指示灯后再断电。')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    try:
        shutdown_on_rk(args.check)
    except (OSError, subprocess.SubprocessError) as error:
        parser.exit(1, f'{error}\n')

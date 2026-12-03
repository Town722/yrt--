"""Run the NX chassis USB migration preflight with neutral reports only."""

import getpass
import json
from pathlib import Path
import shlex
import subprocess
import sys
from zipfile import ZipFile


RK_COMMAND = r"""
import json
from pathlib import Path
import re
import shlex
import sys

from paramiko import SSHClient

job = json.load(sys.stdin)
password = job['password']
with SSHClient() as client:
    client.load_host_keys(str(Path.home() / '.config' / 'yrt' / 'nx-camera.known_hosts'))
    client.connect('192.168.138.2', username='nx36680001', password=password, timeout=5,
                   banner_timeout=5, allow_agent=False, look_for_keys=False)
    _, result, errors = client.exec_command('mktemp /tmp/yrt-nx-chassis-XXXXXXXX.py', timeout=8)
    path = result.read().decode().strip()
    if result.channel.recv_exit_status() != 0 or not re.fullmatch(
            r'/tmp/yrt-nx-chassis-[a-zA-Z0-9]{8}\.py', path):
        raise RuntimeError('NX returned an invalid temporary file')
    try:
        with client.open_sftp() as ftp:
            with ftp.open(path, 'wb') as file:
                file.write(job['source'].encode('utf-8'))
        remote = "sudo -Sk -p '' /usr/bin/timeout -s TERM 55 /usr/bin/python3 -u " + shlex.quote(path)
        stdin, stdout, stderr = client.exec_command(remote, timeout=65)
        stdin.write(password + '\n')
        stdin.flush()
        stdin.channel.shutdown_write()
        configured = sent = restored = False
        for line in stdout:
            print(line, end='', flush=True)
            configured |= line.startswith('Host configured the receiver.')
            sent |= line.strip() == 'Interrupt reports sent: 1'
            restored |= line.strip() == 'NVIDIA USB configuration restored.'
        detail = stderr.read().decode('utf-8', 'replace').strip()
        if detail:
            print(detail, file=sys.stderr, flush=True)
        status = stdout.channel.recv_exit_status()
        if status or not restored:
            sys.exit(status or 1)
        if not (configured and sent):
            print('NX did not complete the USB host handshake.', flush=True)
            sys.exit(2)
        print('Neutral USB reports reached the connected host.', flush=True)
    finally:
        client.exec_command('rm -f -- ' + shlex.quote(path), timeout=5)[1].channel.recv_exit_status()
"""


NX_PREFLIGHT = """
import fcntl

controller = Path('/sys/class/udc/3550000.xudc')
stock = CONFIGFS / 'l4t' / 'UDC'
service = 'nv-l4t-usb-device-mode.service'
if os.geteuid() != 0 or not controller.is_dir() or not stock.is_file():
    raise SystemExit('NX USB controller or NVIDIA USB configuration unavailable.')
if stock.read_text(encoding='ascii').strip() != controller.name:
    raise SystemExit('NVIDIA USB device configuration is not bound to the expected controller.')
state = (controller / 'state').read_text(encoding='ascii').strip()
if state != 'configured':
    raise SystemExit('The chassis USB host has not configured the current NX USB device. State: ' + state)

with Path('/run/lock/yrt-nx-chassis.lock').open('a') as lock:
    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    if not stock.is_file() or stock.read_text(encoding='ascii').strip() != controller.name:
        raise SystemExit('NVIDIA USB configuration changed before the test.')
    subprocess.run(['systemctl', 'is-active', '--quiet', service], check=True, timeout=5)
    print('Pausing NVIDIA USB device mode and releasing its gadget.', flush=True)
    signal.signal(signal.SIGTERM, end_probe)
    signal.signal(signal.SIGHUP, end_probe)
    try:
        subprocess.run(['systemctl', 'stop', service], check=True, timeout=10)
        if stock.parent.exists():
            raise OSError('NVIDIA USB device mode did not remove its gadget.')
        print('Running a 20-second neutral-only test.', flush=True)
        run(20, hid=True, drive=None, input_handler=None, log_reports=True,
            controller=controller, stock_gadget='l4t')
    finally:
        subprocess.run(['systemctl', 'start', service], check=True, timeout=12)
        if not stock.is_file() or stock.read_text(encoding='ascii').strip() != controller.name:
            raise OSError('NVIDIA USB configuration did not bind to its controller.')
        print('NVIDIA USB configuration restored.', flush=True)
"""


def probe_source():
    path = Path(sys.argv[0]).resolve()
    if path.suffix == '.pyz':
        with ZipFile(path) as package:
            script = package.read('usb_receiver_probe.py').decode('utf-8')
    else:
        script = path.with_name('usb_receiver_probe.py').read_text(encoding='utf-8')
    return "__name__ = 'yrt_neutral_probe'\n" + script + '\n' + NX_PREFLIGHT


def main():
    password = getpass.getpass('输入 Xavier NX 的 sudo 密码（不显示）：')
    source = probe_source()
    compile(source, 'NX neutral probe', 'exec')
    compile(RK_COMMAND, 'RK to NX preflight', 'exec')
    ssh = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
           '-o', 'ConnectTimeout=5', 'ztl@192.168.137.246']
    try:
        result = subprocess.run(ssh + ['python3 -u -c ' + shlex.quote(RK_COMMAND)],
                                input=json.dumps({'password': password, 'source': source}).encode('utf-8'),
                                timeout=85)
    except (OSError, subprocess.TimeoutExpired):
        print('NX 底盘 USB 检查未完成，无法通过 3588 读完检测结果。')
        return 1
    if result.returncode:
        print('NX 底盘 USB 检查未通过，请保留上方输出。')
    else:
        print('NX 底盘 USB 中位检测通过。')
    return result.returncode


if __name__ == '__main__':
    sys.exit(main())

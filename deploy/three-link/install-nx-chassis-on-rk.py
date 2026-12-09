"""Stage and activate the two chassis services from RK3588."""

import json
import os
from pathlib import Path
import re
import shlex
import socket
import subprocess
import sys
import tempfile
import time

import paramiko


RK_SERVICE = 'yrt-nx-control-gateway.service'
NX_SERVICE = 'yrt-nx-chassis.service'
RK_DIR = '/opt/yrt-nx-control-gateway'
NX_DIR = '/opt/yrt-nx-chassis'
RK_SOCKET = '/run/yrt-remote-control/operator.sock'


RK_UNIT = """[Unit]
Description=YRT remote control input gateway for NX
After=network.target
Conflicts=yrt-remote-control.service

[Service]
Type=simple
Group=ztl
RuntimeDirectory=yrt-remote-control
RuntimeDirectoryMode=0750
ExecStart=/usr/bin/python3 /opt/yrt-nx-control-gateway/control_receiver.py serve-nx
Restart=on-failure
RestartSec=1
NoNewPrivileges=true

[Install]
WantedBy=multi-user.target
"""


NX_UNIT = """[Unit]
Description=YRT chassis USB reports from RK3588
After=network-online.target nv-l4t-usb-device-mode.service
Wants=network-online.target

[Service]
Type=simple
ExecStart=/usr/bin/python3 /opt/yrt-nx-chassis/nx_chassis_usb.py
TimeoutStopSec=25
NoNewPrivileges=true

[Install]
WantedBy=multi-user.target
"""


def checked(output, status, command, ok):
    result = output.strip()
    if status and ok:
        raise RuntimeError('{}: {}'.format(command[0], result or status))
    return result


def rk(command, password=None, ok=True):
    argv = command if password is None else ['sudo', '-Sk', '-p', ''] + command
    result = subprocess.run(argv, input=None if password is None else password + '\n',
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            text=True, timeout=27)
    return checked(result.stdout, result.returncode, command, ok)


class Nx:
    def __init__(self, client):
        self.client = client

    def run(self, command, password=None, ok=True):
        prefix = "sudo -Sk -p '' " if password is not None else ''
        stdin, out, err = self.client.exec_command(prefix + shlex.join(command), timeout=28)
        if password is not None:
            stdin.write(password + '\n')
            stdin.flush()
        stdin.channel.shutdown_write()
        output = out.read().decode('utf-8', 'replace')
        error = err.read().decode('utf-8', 'replace')
        status = out.channel.recv_exit_status()
        return checked(output + error if status else output, status, command, ok)

    def upload(self, stage, files):
        with self.client.open_sftp() as ftp:
            for name, data in files.items():
                with ftp.open(stage + '/' + name, 'w') as stream:
                    stream.write(data)


def pair(nx, stage, nx_password):
    nx_key = '/etc/yrt-remote-control/nx-link.key'
    nx.run(['install', '-d', '-m', '0700', str(Path(nx_key).parent)], nx_password)
    nx.run(['sh', '-c', 'umask 077; test -f "$1" || ssh-keygen -q -t ed25519 -N "" -C yrt-nx-reports -f "$1"',
            'sh', nx_key], nx_password)
    public = nx.run(['ssh-keygen', '-y', '-f', nx_key], nx_password).splitlines()[-1]
    if not re.fullmatch(r'ssh-ed25519 [A-Za-z0-9+/=]+(?: yrt-nx-reports)?', public):
        raise ValueError('Unexpected NX SSH public key')
    path = Path.home() / '.ssh' / 'authorized_keys'
    restriction = ('restrict,from="192.168.138.2",command="/usr/bin/python3 ' + RK_DIR
                   + '/control_receiver.py usb-reports" ')
    entry = restriction + public
    current = path.read_text(encoding='utf-8')
    if entry not in current.splitlines():
        if any(public.split()[1] in line.split() for line in current.splitlines()):
            raise ValueError('NX SSH key already has a different permitted command')
        fd, temporary = tempfile.mkstemp(prefix='.yrt-nx-key-', dir=str(path.parent))
        with os.fdopen(fd, 'w', encoding='utf-8') as file:
            file.write(current.rstrip('\n') + '\n' + entry + '\n')
        os.replace(temporary, path)
    host_public = Path('/etc/ssh/ssh_host_ed25519_key.pub').read_text(encoding='ascii').split()
    known = '192.168.138.1 ' + ' '.join(host_public[:2]) + '\n'
    nx.upload(stage, {'rk.known_hosts': known})
    nx.run(['install', '-m', '0600', stage + '/rk.known_hosts',
            '/etc/yrt-remote-control/rk.known_hosts'], nx_password)


def stop(nx, rk_password, nx_password):
    nx.run(['systemctl', 'stop', NX_SERVICE], nx_password, ok=False)
    nx.run(['systemctl', 'disable', NX_SERVICE], nx_password, ok=False)
    rk(['systemctl', 'stop', RK_SERVICE], rk_password, ok=False)
    rk(['systemctl', 'disable', RK_SERVICE], rk_password, ok=False)
    nx.run(['systemctl', 'start', 'nv-l4t-usb-device-mode.service'], nx_password)


def report_state():
    try:
        with socket.socket(socket.AF_UNIX) as conn:
            conn.settimeout(0.4)
            conn.connect(RK_SOCKET)
            with conn.makefile('rb') as stream:
                return json.loads(stream.readline(256))['state']
    except (OSError, ValueError, KeyError):
        return 'offline'


def install(nx, files, rk_password, nx_password):
    if rk(['systemctl', 'is-active', 'yrt-remote-control.service'], ok=False) == 'active':
        raise RuntimeError('RK3588 local USB control is still running')
    if (rk(['systemctl', 'is-active', RK_SERVICE], ok=False) == 'active' or
            nx.run(['systemctl', 'is-active', NX_SERVICE], ok=False) == 'active'):
        raise RuntimeError('Migration services already running. Stop them with --rollback before updating.')
    nx_stage = nx.run(['mktemp', '-d', '/tmp/yrt-nx-control-XXXXXXXX'])
    if not re.fullmatch(r'/tmp/yrt-nx-control-[a-zA-Z0-9]{8}', nx_stage):
        raise RuntimeError('NX returned an invalid staging path')
    nx_files = {name: files[name] for name in ('nx_chassis_usb.py', 'usb_receiver_probe.py',
                                               'auto_drive.py')}
    nx_files[NX_SERVICE] = NX_UNIT
    try:
        nx.upload(nx_stage, nx_files)
        nx.run(['python3', '-m', 'py_compile', *(nx_stage + '/' + name for name in nx_files
                                                if name.endswith('.py'))])
        pair(nx, nx_stage, nx_password)
        with tempfile.TemporaryDirectory(prefix='yrt-rk-control-') as rk_stage:
            rk_files = dict(files, **{RK_SERVICE: RK_UNIT})
            for name, source in rk_files.items():
                (Path(rk_stage) / name).write_text(source, encoding='utf-8')
                if name.endswith('.py'):
                    compile(source, name, 'exec')
            rk(['install', '-d', '-m', '0755', RK_DIR], rk_password)
            rk(['install', '-m', '0644', *(str(Path(rk_stage) / name) for name in files), RK_DIR], rk_password)
            rk(['install', '-m', '0644', str(Path(rk_stage) / RK_SERVICE), '/etc/systemd/system/'], rk_password)
        nx.run(['install', '-d', '-m', '0755', NX_DIR], nx_password)
        nx.run(['install', '-m', '0644', *(nx_stage + '/' + name for name in nx_files
                    if name.endswith('.py')), NX_DIR], nx_password)
        nx.run(['install', '-m', '0644', nx_stage + '/' + NX_SERVICE, '/etc/systemd/system/'], nx_password)
        rk(['systemctl', 'daemon-reload'], rk_password)
        nx.run(['systemctl', 'daemon-reload'], nx_password)
        try:
            rk(['systemctl', 'start', RK_SERVICE], rk_password)
            nx.run(['systemctl', 'start', NX_SERVICE], nx_password)
            # Read a prompt without sending any controller input.
            for _ in range(28):
                state = report_state()
                if state == 'locked':
                    break
                time.sleep(0.3)
            else:
                raise RuntimeError('NX USB report link did not reach locked state: ' + state)
            rk(['systemctl', 'enable', RK_SERVICE], rk_password)
            nx.run(['systemctl', 'enable', NX_SERVICE], nx_password)
        except (OSError, RuntimeError, paramiko.SSHException, subprocess.SubprocessError):
            stop(nx, rk_password, nx_password)
            raise
        print('NX USB control is connected and locked. No control input was sent.', flush=True)
    finally:
        nx.run(['rm', '-f', '--', *(nx_stage + '/' + name for name in nx_files),
                nx_stage + '/rk.known_hosts'], ok=False)


def main():
    job = json.load(sys.stdin)
    rk_password, nx_password = job['rk_password'], job['nx_password']
    rk(['true'], rk_password)
    with paramiko.SSHClient() as client:
        client.load_host_keys(str(Path.home() / '.config' / 'yrt' / 'nx-camera.known_hosts'))
        client.connect('192.168.138.2', username='nx36680001', password=nx_password, timeout=5,
                       banner_timeout=5, allow_agent=False, look_for_keys=False)
        nx = Nx(client)
        nx.run(['true'], nx_password)
        if job['rollback']:
            stop(nx, rk_password, nx_password)
            print('NX chassis control services stopped. NVIDIA USB device mode started.', flush=True)
        else:
            install(nx, job['files'], rk_password, nx_password)


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, RuntimeError, paramiko.SSHException, subprocess.SubprocessError) as error:
        print('Chassis migration incomplete: {}'.format(error), file=sys.stderr)
        sys.exit(1)

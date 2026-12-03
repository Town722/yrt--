"""Install the ground station data receiver and LoRa control on RK3588."""

import argparse
import getpass
import ipaddress
from pathlib import Path
import secrets
import shlex
import subprocess
import tempfile
from zipfile import ZipFile
import sys

from data_link import key_path


FILES = ('fusion.py', 'data_link.py', 'control_receiver.py', 'install-data-link.sh')


def pair(ssh):
    path = key_path()
    path.parent.mkdir(parents=True, exist_ok=True)
    try:
        with path.open('xb') as stream:
            stream.write(secrets.token_bytes(32))
    except FileExistsError:
        pass
    key = path.read_bytes()
    if len(key) != 32:
        raise ValueError('电脑数据链路密钥文件格式错误。')
    remote = (
        "umask 077; mkdir -p ~/.config/yrt && "
        "python3 -c 'import os,sys; p=os.path.expanduser(\"~/.config/yrt/data-link.key\"); "
        "b=sys.stdin.buffer.read(); assert len(b)==32; "
        "open(p,\"wb\").write(b) if not os.path.exists(p) else "
        "sys.exit(0 if open(p,\"rb\").read()==b else 2)'"
    )
    result = subprocess.run(ssh + [remote], input=key, timeout=10)
    if result.returncode == 2:
        raise ValueError('RK3588 已有不同的配对密钥，请核对配对设备。')
    result.check_returncode()


def stage_files(ssh, host, folder):
    stage = subprocess.check_output(ssh + ['mktemp -d /tmp/yrt-data-XXXXXXXX'],
                                    text=True, timeout=10).strip()
    if not stage.startswith('/tmp/yrt-data-') or not stage.rsplit('-', 1)[1].isalnum():
        raise OSError('RK3588 返回了无效的安装目录。')
    subprocess.run(['scp', '-B', '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=5',
                    *(str(folder / name) for name in FILES), f'{host}:{stage}/'],
                   check=True, timeout=20)
    return stage


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host', default='192.168.137.246', type=ipaddress.IPv4Address)
    args = parser.parse_args()
    host = f'ztl@{args.host}'
    ssh = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
           '-o', 'ConnectTimeout=5', host]
    try:
        with tempfile.TemporaryDirectory(prefix='yrt-rk3588-update-') as local:
            folder = Path(local)
            if Path(sys.argv[0]).suffix == '.pyz':
                with ZipFile(sys.argv[0]) as package:
                    for name in FILES:
                        (folder / name).write_bytes(package.read(name))
            else:
                folder = Path(__file__).resolve().parent
            pair(ssh)
            stage = stage_files(ssh, host, folder)
            try:
                password = getpass.getpass('请输入 RK3588 上 ztl 的 sudo 密码（不显示）：')
                command = f"sudo -S -p '' /bin/sh {shlex.quote(stage + '/install-data-link.sh')}"
                subprocess.run(ssh + [command], input=(password + '\n').encode('utf-8'),
                               check=True, timeout=90)
            finally:
                names = ' '.join(shlex.quote(stage + '/' + name) for name in FILES)
                subprocess.run(ssh + [f'rm -f -- {names}; rmdir -- {shlex.quote(stage)}'],
                               capture_output=True, timeout=10, check=False)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f'安装未完成 · {error}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())

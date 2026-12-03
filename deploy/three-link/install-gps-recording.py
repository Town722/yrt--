"""Update GPS recording on an existing RK3588 receiver over the bridge."""

import argparse
import getpass
import ipaddress
from pathlib import Path
import re
import shlex
import subprocess
import sys
import tempfile
from zipfile import ZipFile


FILES = ('fusion.py', 'gps_distance.py', 'install-gps-recording.sh')


def install(host):
    endpoint = f'ztl@{host}'
    options = ['-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=5']
    ssh = ['ssh', '-T', '-o', 'BatchMode=yes', *options, endpoint]
    stage = subprocess.check_output(ssh + ['mktemp -d /tmp/yrt-gps-XXXXXXXX'],
                                    text=True, timeout=10).strip()
    if not re.fullmatch(r'/tmp/yrt-gps-[A-Za-z0-9]{8}', stage):
        raise ValueError('3588 返回了无效的安装目录。')
    try:
        with tempfile.TemporaryDirectory(prefix='yrt-gps-') as local:
            folder = Path(local)
            if Path(sys.argv[0]).suffix == '.pyz':
                with ZipFile(sys.argv[0]) as package:
                    for name in FILES:
                        (folder / name).write_bytes(package.read(name))
            else:
                folder = Path(__file__).resolve().parent
            subprocess.run(['scp', '-q', '-B', *options, *(str(folder / name) for name in FILES),
                            f'{endpoint}:{stage}/'], check=True, timeout=20)
        password = getpass.getpass('输入 RK3588 上 ztl 的 sudo 密码（不显示）：')
        remote = f"sudo -Sk -p '' /bin/sh {shlex.quote(stage + '/install-gps-recording.sh')}"
        subprocess.run(ssh + [remote], input=(password + '\n').encode('utf-8'),
                       check=True, timeout=90)
    finally:
        paths = ' '.join(shlex.quote(stage + '/' + name) for name in FILES)
        try:
            subprocess.run(ssh + [f'rm -f -- {paths} && rmdir -- {shlex.quote(stage)}'],
                           capture_output=True, timeout=10, check=False)
        except (OSError, subprocess.SubprocessError):
            print('临时安装目录未清理：' + stage, file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host', default='192.168.137.246', type=ipaddress.IPv4Address)
    args = parser.parse_args()
    try:
        install(args.host)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        print(f'3588 更新未完成 · {error}', file=sys.stderr)
        return 1
    return 0


if __name__ == '__main__':
    sys.exit(main())

"""Install chassis control on NX while retaining the three receivers on RK3588."""

import argparse
import getpass
import json
from pathlib import Path
import shlex
import subprocess
import sys
from zipfile import ZipFile


FILES = ('control_receiver.py', 'control_protocol.py', 'data_link.py',
         'usb_receiver_probe.py', 'nx_chassis_usb.py', 'auto_drive.py',
         'install-nx-chassis-on-rk.py')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rollback', action='store_true', help='Stop and disable the new services.')
    args = parser.parse_args()
    archive = Path(sys.argv[0]).resolve()
    if archive.suffix == '.pyz':
        with ZipFile(archive) as package:
            files = {name: package.read(name).decode('utf-8') for name in FILES}
    else:
        files = {name: archive.with_name(name).read_text(encoding='utf-8') for name in FILES}
    rk_password = getpass.getpass('输入 RK3588 的 sudo 密码（不显示）：')
    nx_password = getpass.getpass('输入 Xavier NX 的登录和 sudo 密码（不显示）：')
    runner = files.pop('install-nx-chassis-on-rk.py')
    job = {'files': files, 'rk_password': rk_password, 'nx_password': nx_password,
           'rollback': args.rollback}
    command = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
               '-o', 'ConnectTimeout=5', 'ztl@192.168.137.246',
               'python3 -u -c ' + shlex.quote(runner)]
    try:
        return subprocess.run(command, input=json.dumps(job).encode('utf-8'), timeout=150).returncode
    except (OSError, subprocess.SubprocessError) as error:
        # Subprocess exceptions may show the full remote command, so report only its type.
        print('未收到完整的安装结果。请用 --rollback 停止迁移服务。', type(error).__name__, file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())

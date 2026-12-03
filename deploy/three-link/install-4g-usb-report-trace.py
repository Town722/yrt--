#!/usr/bin/env python3
"""Temporarily log USB HID reports emitted by the RK3588 control gadget."""

import getpass
import hashlib
import shlex
import subprocess
import sys
import time


BOARD = 'ztl@192.168.137.246'
TARGET = '/opt/yrt-remote-control/control_receiver.py'
SSH = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5', BOARD]
OLD = 'run(0, hid=True, drive=control, input_handler=None, log_reports=False)'
NEW = 'run(0, hid=True, drive=control, input_handler=None, log_reports=True)'


def ssh(command, data=None, timeout=25, quiet=False):
    result = subprocess.run(SSH + [command], input=data, timeout=timeout,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        message = result.stderr.decode('utf-8', errors='replace').strip()
        raise RuntimeError(message or f'RK3588 returned exit code {result.returncode}')
    if not quiet and result.stdout:
        print(result.stdout.decode('utf-8', errors='replace').rstrip(), flush=True)
    return result.stdout


def main():
    sys.stdout.reconfigure(errors='replace')
    password = getpass.getpass('输入 RK3588 上 ztl 的 sudo 密码（输入不显示）：')
    if not password:
        raise ValueError('请输入 sudo 密码。')
    original = ssh('sudo -S -p "" cat ' + shlex.quote(TARGET),
                   (password + '\n').encode('utf-8'), quiet=True)
    source = original.decode('utf-8')
    if 'RC4G trace' not in source:
        raise ValueError('车端的 4G 接收追踪未安装；未修改。')
    if source.count(OLD) != 1:
        raise ValueError('USB 日志开关与预期版本不同；未修改。')
    modified = source.replace(OLD, NEW, 1).encode('utf-8')
    expected = hashlib.sha256(original).hexdigest()
    stamp = time.strftime('%Y%m%d-%H%M%S')
    stage = f'/home/ztl/control-receiver-usb-trace-{stamp}.pending'
    backup = f'/var/backups/yrt-usb-report-trace-{stamp}'
    ssh('umask 077; cat > ' + shlex.quote(stage), modified, quiet=True)

    root_script = r'''set -eu
src="$1"
expected="$2"
backup="$3"
dest=/opt/yrt-remote-control/control_receiver.py
actual=$(sha256sum "$dest" | awk '{print $1}')
if [ "$actual" != "$expected" ]; then
    echo 'control_receiver.py changed after the diagnostic read; refusing to install.' >&2
    rm -f -- "$src"
    exit 41
fi
mkdir -p -m 0700 "$backup"
cp -p "$dest" "$backup/control_receiver.py"
install -o root -g root -m 0644 "$src" "$dest.new"
rm -f -- "$src"
python3 -c "import sys; compile(open(sys.argv[1], 'rb').read(), sys.argv[1], 'exec')" "$dest.new"
mv -f "$dest.new" "$dest"
if ! systemctl restart yrt-remote-control.service || ! systemctl is-active --quiet yrt-remote-control.service; then
    cp -p "$backup/control_receiver.py" "$dest"
    systemctl restart yrt-remote-control.service || true
    echo 'Install failed; original receiver restored.' >&2
    exit 1
fi
echo "USB HID trace active. Backup: $backup"
echo "Rollback: sudo cp -p '$backup/control_receiver.py' '$dest' && sudo systemctl restart yrt-remote-control.service"
systemctl is-active yrt-remote-control.service
'''
    command = 'sudo -S -p "" sh -c ' + shlex.quote(root_script) + ' -- '
    command += ' '.join(shlex.quote(value) for value in (stage, expected, backup))
    ssh(command, (password + '\n').encode('utf-8'), timeout=40)
    print('重新连接后短按一次原装解锁键；确认已解锁后，只轻推一个方向约半秒再回中。', flush=True)
    print('保持车轮架空或车辆可靠固定。测完只需回复“测完了”，我来读 HID 输出日志。', flush=True)


if __name__ == '__main__':
    try:
        main()
    except (ValueError, RuntimeError, OSError, subprocess.TimeoutExpired) as error:
        print(f'安装未完成：{error}', file=sys.stderr)
        raise SystemExit(1)

#!/usr/bin/env python3
"""Install a temporary, behavior-preserving trace for 4G unlock reception."""

import getpass
import hashlib
import shlex
import subprocess
import sys
import time


BOARD = 'ztl@192.168.137.246'
TARGET = '/opt/yrt-remote-control/control_receiver.py'
SSH = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5', BOARD]

TRACE_METHOD = '''\
    def trace_lte(self, frame, decision, deadline, now):
        """Log LTE unlock decisions without changing control behavior."""
        if not isinstance(frame, dict) or type(frame.get('unlock')) is not bool:
            return
        values = frame.get('input')
        if not isinstance(values, list) or len(values) != 6:
            axes, triggers, neutral = [], [], False
        else:
            axes, triggers = values[:4], values[4:]
            neutral = (all(type(axis) is int and abs(axis) <= 4096 for axis in axes)
                       and all(type(value) is int and value <= 8 for value in triggers))
        with self.drive.lock:
            armed = self.drive.armed
            centered = self.drive.centered
            pressed_at = self.drive.pressed_at
        hold_ms = None if pressed_at is None else round(max(0, now - pressed_at) * 1000)
        unlock = frame['unlock']
        signature = unlock, decision, neutral, armed, centered
        with self.trace_lock:
            emit = (signature != self.trace_signature
                    or (unlock and now - self.trace_last_log >= 0.4))
            self.trace_signature = signature
            if emit:
                self.trace_last_log = now
        if not emit:
            return
        age_ms = round((now - (deadline - LTE_MAX_AGE)) * 1000)
        remaining_ms = round((deadline - now) * 1000)
        print(f'RC4G trace unlock={unlock} decision={decision} '
              f'seq={frame.get("seq", "?")} age_ms={age_ms} '
              f'budget_left_ms={remaining_ms} neutral={neutral} '
              f'axes={axes} triggers={triggers} centered={centered} '
              f'armed={armed} hold_ms={hold_ms}', flush=True)

'''

OLD_ACCEPT = '''\
    def accept(self, route, frame, deadline):
        now = time.monotonic()
        if deadline <= now or not valid_frame(frame):
            return
        identity = route, frame['session']
        with self.lock:
            if not self.usb_ready:
                return
            if identity != self.owner:
                if not frame['connected'] or (self.owner and now < self.deadline):
                    return
                self.drive.expire()
                self.owner, self.sequence = identity, 0
            if frame['seq'] <= self.sequence:
                return
            self.sequence = frame['seq']
            self.deadline = deadline
            self.drive.update(frame['connected'], frame['input'], frame['unlock'], now, deadline=deadline)
'''

NEW_ACCEPT = '''\
    def accept(self, route, frame, deadline):
        now = time.monotonic()
        if deadline <= now:
            if route == 'lte':
                self.trace_lte(frame, 'expired', deadline, now)
            return
        if not valid_frame(frame):
            if route == 'lte':
                self.trace_lte(frame, 'invalid_frame', deadline, now)
            return
        identity = route, frame['session']
        with self.lock:
            if not self.usb_ready:
                if route == 'lte':
                    self.trace_lte(frame, 'usb_offline', deadline, now)
                return
            if identity != self.owner:
                if not frame['connected'] or (self.owner and now < self.deadline):
                    if route == 'lte':
                        self.trace_lte(frame, 'owner_busy', deadline, now)
                    return
                self.drive.expire()
                self.owner, self.sequence = identity, 0
            if frame['seq'] <= self.sequence:
                if route == 'lte':
                    self.trace_lte(frame, 'duplicate', deadline, now)
                return
            self.sequence = frame['seq']
            self.deadline = deadline
            self.drive.update(frame['connected'], frame['input'], frame['unlock'], now, deadline=deadline)
            if route == 'lte':
                self.trace_lte(frame, 'accepted', deadline, now)
'''


def ssh(command, data=None, timeout=25, quiet=False):
    result = subprocess.run(SSH + [command], input=data, timeout=timeout,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        message = result.stderr.decode('utf-8', errors='replace').strip()
        raise RuntimeError(message or f'RK3588 returned exit code {result.returncode}')
    if not quiet and result.stdout:
        print(result.stdout.decode('utf-8', errors='replace').rstrip(), flush=True)
    return result.stdout


def patch_source(source):
    if 'RC4G trace' in source:
        raise ValueError('车端已经有 RC4G trace 诊断；未重复安装。')
    init_anchor = '        self.deadline = 0\n        self.sequence = 0\n'
    if source.count(init_anchor) != 1:
        raise ValueError('车端 control_receiver.py 与预期版本不同；未修改。')
    source = source.replace(
        init_anchor,
        init_anchor + '        self.trace_lock = threading.Lock()\n'
        '        self.trace_signature = None\n'
        '        self.trace_last_log = 0\n\n' + TRACE_METHOD,
        1,
    )
    if source.count(OLD_ACCEPT) != 1:
        raise ValueError('车端 accept() 与预期版本不同；未修改。')
    return source.replace(OLD_ACCEPT, NEW_ACCEPT, 1)


def main():
    sys.stdout.reconfigure(errors='replace')
    password = getpass.getpass('输入 RK3588 上 ztl 的 sudo 密码（输入不显示）：')
    if not password:
        raise ValueError('请输入 sudo 密码。')

    original = ssh('sudo -S -p "" cat ' + shlex.quote(TARGET),
                   (password + '\n').encode('utf-8'), quiet=True)
    text = original.decode('utf-8')
    modified = patch_source(text).encode('utf-8')
    expected = hashlib.sha256(original).hexdigest()
    stamp = time.strftime('%Y%m%d-%H%M%S')
    stage = f'/home/ztl/control-receiver-trace-{stamp}.pending'
    backup = f'/var/backups/yrt-control-trace-{stamp}'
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
echo "Unlock-frame trace active. Backup: $backup"
echo "Rollback: sudo cp -p '$backup/control_receiver.py' '$dest' && sudo systemctl restart yrt-remote-control.service"
systemctl is-active yrt-remote-control.service
'''
    command = 'sudo -S -p "" sh -c ' + shlex.quote(root_script) + ' -- '
    command += ' '.join(shlex.quote(value) for value in (stage, expected, backup))
    ssh(command, (password + '\n').encode('utf-8'), timeout=40)
    print('现在在桌面端选择 4G、启动遥控；保持摇杆和扳机居中，按住解锁键约 1 秒再松开。', flush=True)
    print('车轮保持架空或车辆可靠固定。测试后运行：', flush=True)
    print("ssh -T ztl@192.168.137.246 \"sudo journalctl -u yrt-remote-control.service --since '3 minutes ago' --no-pager | grep 'RC4G trace'\"", flush=True)


if __name__ == '__main__':
    try:
        main()
    except (ValueError, RuntimeError, OSError, subprocess.TimeoutExpired) as error:
        print(f'安装未完成：{error}', file=sys.stderr)
        raise SystemExit(1)

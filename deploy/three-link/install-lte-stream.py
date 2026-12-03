"""Deploy the 4G control stream to the RK3588 from Windows."""

import getpass
from pathlib import Path
import shlex
import subprocess
import sys
from zipfile import ZipFile


FILES = ('control_receiver.py', 'control_protocol.py', 'usb_receiver_probe.py')
SSH = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5',
       'ztl@192.168.137.246']

PREFLIGHT = """\
import sys
sys.path.insert(0, '/opt/yrt-mobile-gateway')
import vehicle_agent
from control_protocol import ControlHTTPS

agent = vehicle_agent.Agent()
if not vehicle_agent.LTE_INTERFACE:
    raise SystemExit('The RK3588 LTE interface is not configured.')
link = ControlHTTPS(agent.base, agent.token, vehicle_agent.BoundHTTPSConnection)
try:
    if next(link.watch_vehicle()) != {}:
        raise SystemExit('Unexpected initial control stream response.')
finally:
    link.close()
"""

INSTALL = r"""set -eu
stage="$1"
unit=yrt-remote-control.service
target=/opt/yrt-remote-control
udc=/sys/class/udc/fc000000.usb
if [ ! -d "$udc" ]; then
    echo 'The RK3588 USB controller is not in peripheral mode.' >&2
    exit 1
fi
if [ "$(cat "$udc/state")" != 'not attached' ]; then
    echo 'Disconnect the chassis USB cable from the RK3588 before installing.' >&2
    exit 1
fi
python3 -B - "$stage" <<'PY'
import sys
from pathlib import Path
for name in ('control_receiver.py', 'control_protocol.py', 'usb_receiver_probe.py'):
    path = Path(sys.argv[1]) / name
    compile(path.read_bytes(), str(path), 'exec')
PY
PYTHONPATH="$stage" python3 -B -c "$2"
backup=$(mktemp -d /var/backups/yrt-lte-stream-XXXXXXXX)
cp -p "$target/control_receiver.py" "$target/control_protocol.py" "$target/usb_receiver_probe.py" "$backup/"
rollback() {
    systemctl stop "$unit"
    sleep 2
    cp -p "$backup/control_receiver.py" "$backup/control_protocol.py" "$backup/usb_receiver_probe.py" "$target/"
    systemctl start "$unit"
    echo "Original receiver restored. Backup: $backup" >&2
}
systemctl stop "$unit"
# Give the RK3588 gadget driver time to finish tearing down its endpoints.
sleep 2
if ! (set -e
    for file in control_receiver.py control_protocol.py usb_receiver_probe.py; do
        install -m 0644 "$stage/$file" "$target/$file.new" || exit 1
        mv -f "$target/$file.new" "$target/$file" || exit 1
    done
    systemctl start "$unit"
); then
    rollback
    exit 1
fi
invocation=$(systemctl show "$unit" -p InvocationID --value)
for attempt in 1 2 3 4 5 6 7 8; do
    if ! systemctl is-active --quiet "$unit"; then break; fi
    log=$(journalctl -u "$unit" "_SYSTEMD_INVOCATION_ID=$invocation" --no-pager -o cat)
    if printf '%s\n' "$log" | grep -Fq 'Neutral receiver is ready.' &&
       printf '%s\n' "$log" | grep -Fq '4G control stream connected'; then
        echo "4G control stream connected. Backup: $backup"
        exit 0
    fi
    sleep 1
done
journalctl -u "$unit" "_SYSTEMD_INVOCATION_ID=$invocation" --no-pager -o cat >&2
rollback
echo 'The new receiver did not report both USB readiness and 4G stream connectivity.' >&2
exit 1
"""


def ssh(command, data=None):
    result = subprocess.run(SSH + [command], input=data, capture_output=True, timeout=40)
    if result.returncode:
        detail = result.stderr.decode('utf-8', errors='replace').strip()
        raise RuntimeError(detail or f'SSH returned {result.returncode}')
    return result.stdout.decode('utf-8', errors='replace').strip()


def payloads():
    entry = Path(sys.argv[0]).resolve()
    if entry.suffix == '.pyz':
        with ZipFile(entry) as bundle:
            return {name: bundle.read(name) for name in FILES}
    return {name: entry.with_name(name).read_bytes() for name in FILES}


def main():
    data = payloads()
    print('请先拔开 RK3588 与底盘之间的 USB 线，保留网桥、4G 和供电。', flush=True)
    stage = ssh('mktemp -d /tmp/yrt-lte-stream-XXXXXXXX')
    try:
        for name, body in data.items():
            ssh('umask 077; cat > ' + shlex.quote(f'{stage}/{name}'), body)
        password = getpass.getpass('输入 RK3588 上 ztl 的 sudo 密码（输入不显示）：')
        if not password:
            raise ValueError('请输入 sudo 密码。')
        command = 'sudo -S -p "" sh -c ' + shlex.quote(INSTALL)
        command += ' -- ' + shlex.quote(stage) + ' ' + shlex.quote(PREFLIGHT)
        print(ssh(command, (password + '\n').encode('utf-8')), flush=True)
        print('安装完成，可以接回底盘 USB。', flush=True)
    finally:
        paths = ' '.join(shlex.quote(f'{stage}/{name}') for name in FILES)
        try:
            ssh(f'rm -f -- {paths} && rmdir -- ' + shlex.quote(stage))
        except (OSError, RuntimeError, subprocess.TimeoutExpired) as error:
            print(f'车端临时目录清理失败：{error}', file=sys.stderr)


if __name__ == '__main__':
    try:
        main()
    except (OSError, RuntimeError, ValueError, subprocess.TimeoutExpired) as error:
        print(f'未完成安装：{error}', file=sys.stderr)
        raise SystemExit(1)

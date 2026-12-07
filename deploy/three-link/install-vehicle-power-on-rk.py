"""Install least-privilege shutdown commands and verify without powering off."""

import json
from pathlib import Path
import re
import sys
import tempfile

import paramiko


ROOT_HELPER = """#!/bin/sh
set -eu
case "${1:-}" in
  check)
    test "$#" -eq 1
    command -v systemd-run >/dev/null
    command -v systemctl >/dev/null
    systemd-run --help | grep -q -- --timer-property
    test "$(ps -p 1 -o comm=)" = systemd
    printf 'YRT_POWER_READY\n'
    ;;
  poweroff)
    test "$#" -eq 1
    if ! systemctl is-active --quiet yrt-orderly-poweroff.timer; then
        systemd-run --quiet --unit=yrt-orderly-poweroff --on-active=6s \
          --timer-property=AccuracySec=1s "$(command -v systemctl)" poweroff
    fi
    printf 'YRT_POWER_SCHEDULED\n'
    ;;
  *) exit 64 ;;
esac
"""

NX_ENTRY = """#!/bin/sh
set -eu
case "${SSH_ORIGINAL_COMMAND:-}" in
  check)
    /usr/bin/sudo -n -l /usr/local/sbin/yrt-poweroff poweroff >/dev/null
    exec /usr/bin/sudo -n /usr/local/sbin/yrt-poweroff check
    ;;
  poweroff) exec /usr/bin/sudo -n /usr/local/sbin/yrt-poweroff poweroff ;;
  *) exit 126 ;;
esac
"""

# Both commands have fixed arguments and the executable is root-owned.
def sudo_rule(account):
    return (f'{account} ALL=(root) NOPASSWD: /usr/local/sbin/yrt-poweroff check, '
            '/usr/local/sbin/yrt-poweroff poweroff\n')


def install_files(run, stage, password, *, nx):
    run(['install', '-d', '-m', '0755', '/usr/local/lib/yrt'], password)
    run(['visudo', '-cf', f'{stage}/sudoers'], password)
    run(['install', '-m', '0755', f'{stage}/yrt-poweroff', '/usr/local/sbin/yrt-poweroff'], password)
    if nx:
        run(['install', '-m', '0755', f'{stage}/nx-entry', '/usr/local/lib/yrt/poweroff-nx'], password)
    else:
        run(['install', '-m', '0644', f'{stage}/vehicle_power.py', '/usr/local/lib/yrt/vehicle_power.py'], password)
    run(['install', '-m', '0440', f'{stage}/sudoers', '/etc/sudoers.d/yrt-vehicle-power'], password)


def main():
    job = json.load(sys.stdin)
    namespace = {}
    exec(compile(job['ssh_helpers'], 'install-nx-chassis-on-rk.py', 'exec'), namespace)
    rk, Nx = namespace['rk'], namespace['Nx']
    rk_password, nx_password = job['rk_password'], job['nx_password']
    compile(job['vehicle_power'], 'vehicle_power.py', 'exec')
    rk(['true'], rk_password)
    key = Path.home() / '.config/yrt/nx-power.key'
    known_hosts = key.with_name('nx-camera.known_hosts')
    with paramiko.SSHClient() as client:
        client.load_host_keys(str(known_hosts))
        client.connect('192.168.138.2', username='nx36680001', password=nx_password,
                       timeout=5, banner_timeout=5, allow_agent=False, look_for_keys=False)
        nx = Nx(client)
        nx.run(['true'], nx_password)
        if not key.exists():
            rk(['/usr/bin/ssh-keygen', '-q', '-t', 'ed25519', '-N', '', '-f', str(key)])
        public = rk(['/usr/bin/ssh-keygen', '-y', '-f', str(key)])
        if not re.fullmatch(r'ssh-ed25519 [A-Za-z0-9+/=]+(?: .*)?', public):
            raise ValueError('Invalid NX shutdown public key')
        public = ' '.join(public.split()[:2])
        stage = nx.run(['mktemp', '-d', '/tmp/yrt-nx-power-XXXXXXXX'])
        if not re.fullmatch(r'/tmp/yrt-nx-power-[A-Za-z0-9]{8}', stage):
            raise ValueError('Invalid NX staging directory')
        nx_files = {'yrt-poweroff': ROOT_HELPER, 'nx-entry': NX_ENTRY, 'sudoers': sudo_rule('nx36680001')}
        try:
            nx.upload(stage, nx_files)
            install_files(nx.run, stage, nx_password, nx=True)
            entry = 'restrict,from="192.168.138.1",command="/usr/local/lib/yrt/poweroff-nx" ' + public
            nx.run(['sh', '-c', '''set -eu
umask 077
mkdir -p "$HOME/.ssh"
file="$HOME/.ssh/authorized_keys"
touch "$file"
if ! grep -qxF -- "$1" "$file"; then
    printf '\n%s\n' "$1" >> "$file"
fi
''', 'sh', entry])
        finally:
            nx.run(['rm', '-f', '--', *(f'{stage}/{name}' for name in nx_files)], ok=False)
            nx.run(['rmdir', '--', stage], ok=False)
        with tempfile.TemporaryDirectory(prefix='yrt-rk-power-') as staged:
            files = {'yrt-poweroff': ROOT_HELPER, 'sudoers': sudo_rule('ztl'),
                     'vehicle_power.py': job['vehicle_power']}
            for name, content in files.items():
                (Path(staged) / name).write_text(content, encoding='utf-8')
            install_files(rk, staged, rk_password, nx=False)
    rk(['/usr/bin/sudo', '-n', '-l', '/usr/local/sbin/yrt-poweroff', 'poweroff'])
    print(rk(['/usr/bin/python3', '/usr/local/lib/yrt/vehicle_power.py', '--check']))
    print('RK3588 and NX shutdown preflight passed. Both boards remain powered on.')


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, RuntimeError, paramiko.SSHException) as error:
        sys.exit(f'Power setup failed: {error}')

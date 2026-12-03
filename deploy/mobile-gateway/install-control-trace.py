#!/usr/bin/env python3
"""Temporarily enable unlock-frame tracing on the YRT LTE control gateway."""

import argparse
from datetime import datetime, timezone
from pathlib import Path
import shutil
import subprocess
import tempfile
import time
from urllib.error import HTTPError
from urllib.request import Request, urlopen


ROOT = Path('/opt/yrt-mobile-gateway')
TARGET = ROOT / 'control_gateway.py'
UNIT = 'yrt-mobile-gateway.service'


def publish(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
        stream.write(data)
    try:
        temp.chmod(0o644)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


def check_gateway():
    request = Request('http://127.0.0.1:8765/api/v1/remote-control/pc',
                      method='POST', data=b'{}', headers={'Content-Type': 'application/json'})
    for _ in range(15):
        try:
            with urlopen(request, timeout=1):
                pass
        except HTTPError as error:
            if error.code == 401:
                return
        except OSError:
            pass
        time.sleep(0.25)
    raise RuntimeError('Gateway did not return the expected 401 auth response.')


def restart_and_check():
    subprocess.run(['systemctl', 'restart', UNIT], check=True)
    check_gateway()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--rollback', metavar='BACKUP_DIR', help='restore control_gateway.py from this backup')
    args = parser.parse_args()
    if __import__('os').geteuid() != 0:
        raise SystemExit('Run as root with sudo.')

    if args.rollback:
        backup = Path(args.rollback).resolve()
        source = backup / 'control_gateway.py'
        if not source.is_file():
            raise SystemExit(f'Backup file not found: {source}')
        publish(TARGET, source.read_bytes())
        restart_and_check()
        print(f'Gateway trace rolled back from {backup}')
        return

    current = TARGET.read_text(encoding='utf-8')
    if 'condition.wait_for' not in current or 'latest = nonce, frame, now' not in current:
        raise SystemExit('The installed gateway is not the expected v2 control gateway; no change made.')
    source = Path(__file__).with_name('control_gateway.py').read_bytes()
    compile(source, str(TARGET), 'exec')
    backup = Path('/var/backups') / ('yrt-control-trace-' + datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S'))
    backup.mkdir(mode=0o700)
    shutil.copy2(TARGET, backup / 'control_gateway.py')
    try:
        publish(TARGET, source)
        restart_and_check()
    except BaseException:
        publish(TARGET, (backup / 'control_gateway.py').read_bytes())
        subprocess.run(['systemctl', 'restart', UNIT], check=False)
        raise
    print(f'Unlock-frame tracing active. Backup: {backup}')
    print('Rollback: sudo python3 install-control-trace.py --rollback ' + str(backup))


if __name__ == '__main__':
    main()

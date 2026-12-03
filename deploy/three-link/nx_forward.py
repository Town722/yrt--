#!/usr/bin/env python3
"""Serve the NX camera or relay a request to RK3588 over SSH."""
import os
from pathlib import Path
import sys

COMMANDS = {
    'control': 'yrt-control',
    'health': 'yrt-health',
}


def local_video():
    from nx_camera import capture

    device = os.environ.get('YRT_CAMERA_DEVICE')
    if not device:
        candidates = sorted(Path('/dev/v4l/by-id').glob('*-video-index0'))
        astra = [path for path in candidates if 'Astra_Pro_HD_Camera' in path.name]
        devices = astra or candidates
        if len(devices) != 1:
            raise OSError('NX 未识别到唯一的 USB 摄像头')
        device = str(devices[0])

    capture(device)


def main():
    if len(sys.argv) == 2 and sys.argv[1] == 'video':
        source = os.environ.get('SSH_CONNECTION', '').split()
        if not source or source[0] != '192.168.138.1':
            print('请选择新版地面站的 Wi-Fi 网桥或 4G 图传', file=sys.stderr)
            return 1
        try:
            return local_video()
        except OSError as error:
            print(error, file=sys.stderr)
            return 1
    if len(sys.argv) != 2 or sys.argv[1] not in COMMANDS:
        raise SystemExit('Usage: nx_forward.py {control|video|health}')
    home = os.path.expanduser('~')
    ssh = '/usr/bin/ssh'
    args = [ssh, '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=3',
            '-o', 'StrictHostKeyChecking=yes', '-o', 'IdentitiesOnly=yes',
            '-o', 'UserKnownHostsFile=' + home + '/yrt-relay/rk_known_hosts',
            '-i', home + '/yrt-relay/rk_relay_key',
            'ztl@192.168.137.246', COMMANDS[sys.argv[1]]]
    os.execv(ssh, args)


if __name__ == '__main__':
    sys.exit(main())

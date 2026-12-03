#!/usr/bin/env python3
"""Install or roll back the low-latency RK3588 camera pipeline over SSH."""

import argparse
from pathlib import Path
import secrets
import subprocess
import sys


SOURCE = Path(__file__).resolve().parent
FILES = ('vehicle_camera.py', 'h264_capture.py', 'video_transport.py')


def run(command, *, data=None):
    return subprocess.run(command, input=data, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--host', default='192.168.137.246')
    parser.add_argument('--rollback', help='Backup name printed by a previous install')
    parser.add_argument('--stage-only', action='store_true',
                        help='Install source files without signaling the running camera service')
    args = parser.parse_args()
    target = f'ztl@{args.host}'
    ssh = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5', target]

    if args.rollback:
        if '/' in args.rollback or '\\' in args.rollback or not args.rollback.startswith('low-latency-'):
            parser.error('--rollback must be a backup name printed by this installer')
        remote = f'''set -eu
backup="$HOME/.cache/yrt-camera/backups/{args.rollback}"
target="$HOME/.local/lib/yrt-camera"
test -f "$backup/vehicle_camera.py" && test -f "$backup/h264_capture.py"
cp "$backup/vehicle_camera.py" "$target/vehicle_camera.py.new"
cp "$backup/h264_capture.py" "$target/h264_capture.py.new"
mv "$target/vehicle_camera.py.new" "$target/vehicle_camera.py"
mv "$target/h264_capture.py.new" "$target/h264_capture.py"
if [ -f "$backup/video_transport.py" ]; then
    cp "$backup/video_transport.py" "$target/video_transport.py.new"
    mv "$target/video_transport.py.new" "$target/video_transport.py"
fi
pid=$(systemctl show -p MainPID --value yrt-camera.service)
if [ "$pid" -gt 1 ]; then kill -TERM "$pid"; fi
echo "Rollback source restored from {args.rollback}; service signal sent to PID=$pid."
echo "If USB/V4L2 is still blocked, the running process may need camera re-enumeration before it can restart."
'''
        run(ssh, data=remote.encode())
        return

    tag = 'low-latency-' + secrets.token_hex(6)
    remote_stage = f'/tmp/yrt-camera-{tag}'
    run(ssh + [f'mkdir -p {remote_stage}'])
    for name in FILES:
        source = SOURCE / name
        subprocess.run(['scp', '-q', str(source), f'{target}:{remote_stage}/{name}'], check=True)

    remote = f'''set -eu
target="$HOME/.local/lib/yrt-camera"
backup="$HOME/.cache/yrt-camera/backups/{tag}"
mkdir -p "$backup"
cp "$target/vehicle_camera.py" "$backup/vehicle_camera.py"
cp "$target/h264_capture.py" "$backup/h264_capture.py"
cp "$target/video_transport.py" "$backup/video_transport.py"
python3 -m py_compile {remote_stage}/vehicle_camera.py {remote_stage}/h264_capture.py {remote_stage}/video_transport.py
PYTHONPATH="{remote_stage}:$target" python3 - <<'PY'
import gi
gi.require_version('Gst', '1.0')
gi.require_version('GstApp', '1.0')
from gi.repository import Gst
import h264_capture
import vehicle_camera
Gst.init(None)
device = vehicle_camera.camera_device()
pipeline = Gst.parse_launch(h264_capture.pipeline_description(device))
assert pipeline.get_by_name('out') is not None
print(f'Low-latency GStreamer pipeline parsed for {{device}}.')
PY
cp {remote_stage}/vehicle_camera.py "$target/vehicle_camera.py.new"
cp {remote_stage}/h264_capture.py "$target/h264_capture.py.new"
cp {remote_stage}/video_transport.py "$target/video_transport.py.new"
mv "$target/vehicle_camera.py.new" "$target/vehicle_camera.py"
mv "$target/h264_capture.py.new" "$target/h264_capture.py"
mv "$target/video_transport.py.new" "$target/video_transport.py"
oldpid=$(systemctl show -p MainPID --value yrt-camera.service)
if [ "{int(args.stage_only)}" = "1" ]; then
    echo "Low-latency camera source installed but not activated. Current PID=$oldpid."
    echo "The new source will load after camera USB recovery and yrt-camera.service restart."
    echo "Backup: {tag}"
    rm -rf {remote_stage}
    exit 0
fi
if [ "$oldpid" -gt 1 ]; then kill -TERM "$oldpid"; fi
for _ in $(seq 1 30); do
    newpid=$(systemctl show -p MainPID --value yrt-camera.service)
    if [ "$newpid" -gt 1 ] && [ "$newpid" != "$oldpid" ] && systemctl is-active --quiet yrt-camera.service; then
        sleep 3
        stablepid=$(systemctl show -p MainPID --value yrt-camera.service)
        if [ "$stablepid" = "$newpid" ] && systemctl is-active --quiet yrt-camera.service; then
            echo "Camera service restarted with low-latency settings. PID=$newpid"
            echo "Backup: {tag}"
            rm -rf {remote_stage}
            exit 0
        fi
    fi
    sleep 0.5
done
rm -rf {remote_stage}
echo "Low-latency camera source is installed but did not become active; old PID=$oldpid remains."
echo "The old process is blocked in USB/V4L2 shutdown. New source will load after camera recovery and service restart."
echo "Backup: {tag}" >&2
exit 2
'''
    run(ssh, data=remote.encode())


if __name__ == '__main__':
    try:
        main()
    except subprocess.CalledProcessError as error:
        raise SystemExit(error.returncode)

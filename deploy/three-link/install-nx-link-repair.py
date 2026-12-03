"""Update RK3588 LoRa timing and 4G video recovery for the NX installation."""

import argparse
import getpass
import json
from pathlib import Path
import shlex
import subprocess
import sys
from zipfile import ZipFile


VIDEO_FILES = ('h264_capture.py', 'vehicle_camera.py')
FILES = ('control_receiver.py',) + VIDEO_FILES
TARGET = 'ztl@192.168.137.246'
REMOTE = r"""
import json
from pathlib import Path
import subprocess
import sys
import tempfile

INSTALL = '''
from pathlib import Path
import os
import shutil
import stat
import subprocess
import sys
import tempfile
import time

stage, home = map(Path, sys.argv[1:3])
video_only = sys.argv[3] == "video"
camera = home / ".local/lib/yrt-camera"
targets = {
    "control_receiver.py": Path("/opt/yrt-nx-control-gateway/control_receiver.py"),
    "h264_capture.py": camera / "h264_capture.py",
    "vehicle_camera.py": camera / "vehicle_camera.py",
}
services = ["yrt-camera.service"]
if video_only:
    targets.pop("control_receiver.py")
else:
    services.insert(0, "yrt-nx-control-gateway.service")

def apply(source):
    for name, target in targets.items():
        mode = target.stat()
        fd, temporary = tempfile.mkstemp(prefix=".yrt-update-", dir=str(target.parent))
        try:
            with os.fdopen(fd, "wb") as output:
                output.write((source / name).read_bytes())
                os.fchmod(output.fileno(), stat.S_IMODE(mode.st_mode))
                os.fchown(output.fileno(), mode.st_uid, mode.st_gid)
            os.replace(temporary, target)
        finally:
            Path(temporary).unlink(missing_ok=True)

def restart():
    subprocess.run(["systemctl", "restart", *services], check=True, timeout=25)
    time.sleep(1)
    for service in services:
        subprocess.run(["systemctl", "is-active", "--quiet", service], check=True, timeout=5)

for name in targets:
    path = stage / name
    compile(path.read_bytes(), str(path), "exec")
backup = Path(tempfile.mkdtemp(prefix="yrt-link-repair-", dir="/var/backups"))
for name, target in targets.items():
    shutil.copy2(target, backup / name)
print("Backup:", backup, flush=True)
try:
    apply(stage)
    restart()
except (OSError, subprocess.SubprocessError):
    apply(backup)
    restart()
    raise
print("RK3588 4G video update active." if video_only else
      "RK3588 LoRa and video update active. No controller input sent.", flush=True)
'''

job = json.load(sys.stdin)
with tempfile.TemporaryDirectory(prefix='yrt-link-repair-') as stage:
    mode = job['mode']
    expected = ('h264_capture.py', 'vehicle_camera.py')
    if mode != 'video':
        expected = ('control_receiver.py',) + expected
    for name in expected:
        (Path(stage) / name).write_text(job['files'][name], encoding='utf-8')
    result = subprocess.run(['sudo', '-Sk', '-p', '', 'python3', '-c', INSTALL, stage,
                             str(Path.home()), mode],
                            input=(job['password'] + '\n').encode(), timeout=75)
sys.exit(result.returncode)
"""


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--video-only', action='store_true', help='Update and restart only the video service.')
    args = parser.parse_args()
    names = VIDEO_FILES if args.video_only else FILES
    source = Path(sys.argv[0]).resolve()
    if source.suffix == '.pyz':
        with ZipFile(source) as archive:
            files = {name: archive.read(name).decode('utf-8') for name in names}
    else:
        files = {name: source.with_name(name).read_text(encoding='utf-8') for name in names}
    password = getpass.getpass('输入 RK3588 的 sudo 密码（不显示）：')
    job = json.dumps({'password': password, 'files': files,
                      'mode': 'video' if args.video_only else 'all'}).encode()
    ssh = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes',
           '-o', 'ConnectTimeout=5', TARGET, 'python3 -c ' + shlex.quote(REMOTE)]
    try:
        return subprocess.run(ssh, input=job, timeout=90).returncode
    except (OSError, subprocess.SubprocessError) as error:
        print('车端更新未确认。', type(error).__name__, file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())

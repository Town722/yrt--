"""Display JPEGs rendered by the NX on the ground-station computer."""

import argparse
import base64
import getpass
import io
from pathlib import Path
from queue import Empty, Full, Queue
import runpy
import shlex
import subprocess
import sys
import tarfile
from threading import Thread
import time
import tkinter as tk

from PIL import Image, ImageTk


REPORT = r"""
set -eu
ulimit -c 0
IFS= read -r sudo_password
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
tar -xmzf - -C "$scratch"
tar -xmzf "$scratch/astra-sdk.tar.gz" -C "$scratch"
engine="$HOME/yrt-leg-preview/model-70bebd039937ec41a8560b3c028dbc2a02ac1e6b5e9153e697be0893fc270222/model.engine"
test -s "$engine" || { echo 'NX TensorRT engine is missing'; exit 1; }
echo '正在加载 NX 预览依赖'
mkdir "$scratch/python"
for wheel in "$scratch"/wheels/*.whl; do
    /usr/bin/python3 -m zipfile -e "$wheel" "$scratch/python"
done
export PYTHONPATH="$scratch/python"
# NumPy 1.19.5's OpenBLAS auto-detection can select an incompatible ARM kernel.
export OPENBLAS_CORETYPE=ARMV8 OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1
/usr/bin/python3 -u -c '
print("NX: importing NumPy")
import numpy
print("NX NumPy", numpy.__version__)
print("NX: importing OpenCV")
import cv2
print("NX OpenCV", cv2.__version__)
print("NX: importing GStreamer bindings")
import gi
gi.require_version("Gst", "1.0")
from gi.repository import Gst
'
echo '正在编译 NX 推理程序'
trt_include=/usr/include/aarch64-linux-gnu
if [ ! -r "$trt_include/NvInfer.h" ]; then
    trt_include="$scratch/trt-include"
fi
cuda_include="$scratch/cuda-include"
cuda_lib=
for candidate in /usr/local/cuda /usr/local/cuda-10.2; do
    if [ -r "$candidate/include/cuda_runtime_api.h" ] && [ -r "$candidate/include/crt/host_defines.h" ]; then
        cuda_include="$candidate/include"
    fi
    for lib in "$candidate/lib64" "$candidate/targets/aarch64-linux/lib"; do
        if [ -r "$lib/libcudart.so.10.2" ]; then
            cuda_lib="$lib"
            break 2
        fi
    done
done
if [ -z "$cuda_lib" ]; then
    library=$(/sbin/ldconfig -p | awk '$1 == "libcudart.so.10.2" {print $NF; exit}')
    if [ -n "$library" ]; then
        cuda_lib=$(dirname "$library")
    fi
fi
[ -r "$cuda_include/cuda_runtime_api.h" ] || { echo 'CUDA 10.2 headers are missing'; exit 1; }
[ -n "$cuda_lib" ] || { echo 'NX CUDA 10.2 runtime library is missing'; exit 1; }
printf 'TensorRT include: %s\nCUDA include: %s\n' "$trt_include" "$cuda_include"
g++ -std=c++11 -O2 "$scratch/nx_leg_engine.cpp" -o "$scratch/nx_leg_engine" \
  -I"$trt_include" -I"$cuda_include" -L"$cuda_lib" \
  -Wl,-rpath,"$cuda_lib" -l:libnvinfer.so.8 -l:libcudart.so.10.2
gcc -shared -fPIC -O2 -o "$scratch/compat.so" "$scratch/astra_ep0_compat.c" -ldl
mkdir -p "$HOME/.cache/yrt-camera"
exec 9>>"$HOME/.cache/yrt-camera/camera.lock"
flock -n 9 || { echo 'NX camera is busy. Stop the regular video preview and retry.'; exit 1; }
set -- /dev/v4l/by-id/*Astra*Pro*HD*Camera*-video-index0
[ "$#" -eq 1 ] && [ -c "$1" ] || { echo 'Astra UVC camera was not found'; exit 1; }
cd "$scratch/samples/bin"
printf '%s\n' "$sudo_password" | sudo -Sk -p '' -- /usr/bin/env \
  LD_LIBRARY_PATH="$PWD" OPENNI2_DRIVERS_PATH="$PWD/OpenNI2/Drivers" \
  PYTHONPATH="$scratch/python" PYTHONDONTWRITEBYTECODE=1 \
  LD_PRELOAD="$scratch/compat.so" OPENBLAS_CORETYPE=ARMV8 \
  OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1 \
  /usr/bin/timeout --kill-after=5s 110s /usr/bin/python3 -u \
  "$scratch/nx_leg_preview.py" "$1" "$engine" "$scratch" __INTERVAL__ __DRIVE__
"""

PROBE_REPORT = r"""
set -eu
ulimit -c 0
IFS= read -r sudo_password
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
tar -xmzf - -C "$scratch"
printf '%s\n' "$sudo_password" | sudo -Sk -p '' -- /usr/bin/env PYTHONPATH="$scratch" \
  /usr/bin/timeout --kill-after=5s 240s /usr/bin/python3 -u \
  "$scratch/nx_stick_probe.py" --plan '__PLAN__' --turn __TURN__ --pause __PAUSE__
"""


def package(sdk, calibration):
    folder = Path(__file__).resolve().parent
    files = ['nx_leg_engine.cpp', 'nx_leg_preview.py', 'astra_capture_pairs.py',
             'astra_calibrate.py', 'leg_depth.py', 'astra_ep0_compat.c',
             'auto_client.py', 'nx_stick_probe.py']
    payload = io.BytesIO()
    with tarfile.open(fileobj=payload, mode='w:gz') as archive:
        for name in files:
            archive.add(str(folder / name), arcname=name)
        archive.add(str(calibration), arcname='calibration.json')
        archive.add(str(sdk), arcname='astra-sdk.tar.gz')
        headers = Path('D:/YRT/models/lower_leg/nx-headers/usr/include/aarch64-linux-gnu')
        if not (headers / 'NvInfer.h').is_file():
            raise FileNotFoundError('TensorRT 8.0.1 preview headers are missing')
        for header in sorted(headers.glob('NvInfer*.h')):
            archive.add(str(header), arcname='trt-include/' + header.name)
        cuda = headers.parents[2] / 'cuda-dev/include'
        if (cuda / 'crt/host_defines.h').is_file():
            archive.add(str(cuda), arcname='cuda-include')
        wheels = Path('D:/YRT/models/lower_leg/nx-wheels')
        for pattern in ('numpy-1.19.5-cp36-cp36m-*aarch64.whl',
                        'opencv_python_headless-4.5.5.64-cp36-abi3-*aarch64.whl'):
            matches = list(wheels.glob(pattern))
            if len(matches) != 1:
                raise FileNotFoundError('Expected one NX wheel matching {}'.format(pattern))
            archive.add(str(matches[0]), arcname='wheels/' + matches[0].name)
    return payload.getvalue()


def show(process, output):
    frames = Queue(maxsize=1)
    started = time.monotonic()
    last_frame = None
    last_jpeg = None
    last_status = None
    exit_code = 0

    def receive():
        marker = b'YRT_RGBD_JPEG '
        latest_status = None
        for line in process.stdout:
            line = line.strip()
            if line.startswith(b'YRT_RGBD_STATUS '):
                latest_status = line.decode('ascii')
            elif line.startswith(marker):
                try:
                    sample = (base64.b64decode(line[len(marker):], validate=True), latest_status)
                except ValueError:
                    print('Incomplete JPEG received from NX', file=sys.stderr, flush=True)
                    continue
                while True:
                    try:
                        frames.put_nowait(sample)
                        break
                    except Full:
                        try:
                            frames.get_nowait()
                        except Empty:
                            pass
            else:
                print(line.decode('utf-8', errors='replace'), flush=True)

    window = tk.Tk()
    window.title('YRT - NX RGB-D preview')
    window.geometry('960x540')
    view = tk.Label(window, bg='#15181c', fg='white', text='正在启动 NX 预览…')
    view.pack(fill='both', expand=True)

    def save(event=None):
        if last_frame is None or time.monotonic() - last_frame > 2:
            return
        output.mkdir(parents=True, exist_ok=True)
        path = output / time.strftime('NX-RGBD-%Y%m%d-%H%M%S.jpg')
        path.write_bytes(last_jpeg)
        print(str(path), last_status, flush=True)

    def update():
        nonlocal last_frame, last_jpeg, last_status, exit_code
        now = time.monotonic()
        try:
            jpeg, status = frames.get_nowait()
        except Empty:
            if last_frame is not None and now - last_frame > 2:
                view.configure(image='', text='等待新的彩色与深度配对帧…')
                view.image = None
        else:
            try:
                with Image.open(io.BytesIO(jpeg)) as image:
                    image.thumbnail((max(1, view.winfo_width()), max(1, view.winfo_height())))
                    photo = ImageTk.PhotoImage(image, master=window)
            except OSError as error:
                print('Cannot display NX JPEG: {}'.format(error), file=sys.stderr, flush=True)
            else:
                view.configure(image=photo, text='')
                view.image = photo
                last_frame, last_jpeg, last_status = now, jpeg, status
        status = process.poll()
        if status is not None and not reader.is_alive() and frames.empty():
            exit_code = status
            window.destroy()
        elif now - started > 150:
            print('NX preview timed out', file=sys.stderr, flush=True)
            exit_code = 1
            window.destroy()
        else:
            window.after(40, update)

    for key in ('q', 'Q', 'Escape'):
        window.bind('<{}>'.format(key), lambda event: window.destroy())
    for key in ('s', 'S'):
        window.bind('<{}>'.format(key), save)
    reader = Thread(target=receive, daemon=True)
    reader.start()
    window.after(40, update)
    window.mainloop()
    return exit_code


def stream(process):
    for line in process.stdout:
        print(line.decode('utf-8', errors='replace').rstrip(), flush=True)
    return process.wait()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--calibration', type=Path, required=True)
    parser.add_argument('--interval', type=float, default=0.12,
                        help='seconds between RGB-D pairs on the NX (0 = every pair)')
    parser.add_argument('--probe',
                        help='run forward:seconds pulses instead of the preview, for example 0.10:3,0.15:3')
    parser.add_argument('--turn', type=float, default=0.0)
    parser.add_argument('--pause', type=float, default=2.0)
    parser.add_argument('--drive', action='store_true',
                        help='let the preview send its follow commands to the chassis')
    args = parser.parse_args()
    downloads = Path.home() / 'Downloads'
    archive = package(downloads / 'YRT-NX-Astra-Depth.tar.gz', args.calibration)
    previous = runpy.run_path(str(downloads / 'YRT-NX-Astra-Diagnostic.py'))['REMOTE']
    marker = 'password = sys.stdin.buffer.readline()'
    if args.probe:
        report = PROBE_REPORT.replace('__PLAN__', args.probe).replace(
            '__TURN__', '{:.2f}'.format(args.turn)).replace('__PAUSE__', '{:.1f}'.format(args.pause))
    else:
        report = REPORT.replace('__INTERVAL__', '{:.3f}'.format(args.interval)).replace(
            '__DRIVE__', 'drive' if args.drive else '')
    relay = 'import errno, os, pty, select, sys, termios, tempfile, time\nreport = ' + repr(report) + '\n'
    relay += marker + previous.split(marker, 1)[1].replace('monotonic() + 70', 'monotonic() + 145')
    password = getpass.getpass('请输入 Xavier NX 的登录和 sudo 密码（不显示）：').encode() + b'\n'
    command = ['ssh', '-T', '-o', 'BatchMode=yes', '-o', 'ConnectTimeout=5',
               'ztl@192.168.137.246', 'python3 -c ' + shlex.quote(relay)]
    with subprocess.Popen(command, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as process:
        try:
            print('正在发送 NX 包（{:.1f} MB）…'.format(len(archive) / 1e6), flush=True)
            try:
                process.stdin.write(password * 2 + archive)
            finally:
                process.stdin.close()
            if args.probe:
                return stream(process)
            return show(process, Path('D:/YRT/models/lower_leg/preview'))
        finally:
            if process.poll() is None:
                process.terminate()


if __name__ == '__main__':
    sys.exit(main())

"""Render bounded RGB-D preview frames and the shadow follow command on the NX."""

import base64
import json
from pathlib import Path
import subprocess
import sys
import time

import cv2
import numpy as np

from astra_calibrate import align
from astra_capture_pairs import collect
from auto_client import AutoClient
from follow_control import FollowController, select_nearest
from leg_depth import measure_depth


def read_floats(stream, count):
    raw = stream.read(count * 4)
    if len(raw) != count * 4:
        raise RuntimeError('TensorRT worker returned an incomplete tensor')
    return np.frombuffer(raw, dtype='<f4')


def render(worker, image, depth, gap, controller, now):
    rgb = cv2.cvtColor(cv2.resize(image, (640, 360)), cv2.COLOR_BGR2RGB)
    canvas = np.full((640, 640, 3), 114, dtype=np.uint8)
    canvas[140:500] = rgb
    tensor = canvas.transpose(2, 0, 1).astype('<f4') / np.float32(255)
    worker.stdin.write(tensor.tobytes())
    worker.stdin.flush()
    rows = read_floats(worker.stdout, 1000 * 38).reshape(1000, 38)
    proto = read_floats(worker.stdout, 32 * 160 * 160).reshape(32, -1)
    masks, boxes, scores = [], [], []
    for row in rows[np.isfinite(rows).all(axis=1) & (rows[:, 4] >= .25)][:12]:
        x0, y0, x1, y1 = np.rint(row[:4] * 2 - [0, 280, 0, 280]).astype(int)
        x0, x1 = np.clip([x0, x1], 0, 1280)
        y0, y1 = np.clip([y0, y1], 0, 720)
        if x1 <= x0 or y1 <= y0:
            continue
        logits = (row[6:] @ proto).reshape(160, 160)
        logits = cv2.resize(logits, (640, 640))[140:500]
        shape = cv2.resize(logits, (1280, 720))
        mask = np.zeros(depth.shape, dtype=np.uint8)
        mask[y0:y1, x0:x1] = shape[y0:y1, x0:x1] > 0
        masks.append(mask)
        boxes.append((x0, y0, x1, y1))
        scores.append(row[4])

    roi = np.zeros(depth.shape, dtype=np.uint8)
    roi[180:560, 256:1024] = 1
    distances, nearest_region = measure_depth(depth, masks, roi, gap)
    target = select_nearest(distances, boxes)
    closer = None if nearest_region is None else nearest_region[0]
    if target is None:
        command = controller.update(None, None, closer, now)
        indices, score = [], 0.0
    else:
        indices, target_mm, offset, box = target
        score = max(scores[index] for index in indices)
        command = controller.update(target_mm, offset, closer, now)

    cv2.rectangle(image, (256, 180), (1023, 559), (200, 200, 200), 1)
    if target is not None:
        union = np.zeros(depth.shape, dtype=np.uint8)
        for index in indices:
            union |= masks[index]
        image[union != 0] = image[union != 0] * .55 + np.array([245, 115, 25]) * .45
        x0, y0, x1, y1 = box
        cv2.rectangle(image, (x0, y0), (x1, y1), (245, 115, 25), 2)
        label = 'Nearest legs {:.2f} | {:.2f} m | {}{:.2f}'.format(
            score, target_mm / 1000.0, '+' if offset >= 0 else '', offset)
        cv2.putText(image, label, (x0, max(64, y0 - 6)), cv2.FONT_HERSHEY_SIMPLEX,
                    .75, (245, 115, 25), 2)
    if nearest_region is not None:
        x, y, w, h = nearest_region[1]
        cv2.rectangle(image, (x, y), (x + w - 1, y + h - 1), (0, 180, 255), 2)

    cv2.rectangle(image, (0, 0), (1280, 78), (24, 24, 24), -1)
    cv2.putText(image, 'F {:+.2f}  T {:+.2f}  {}  {}'.format(
        command['forward'], command['turn'], command['state'].upper(),
        '--' if command['distance_mm'] is None else '{:.2f} m'.format(command['distance_mm'] / 1000.0)),
        (12, 30), cv2.FONT_HERSHEY_SIMPLEX, .8, (255, 255, 255), 2)
    cv2.putText(image, 'Closer in ROI: {}   gap {:.0f} ms'.format(
        '--' if closer is None else '{:.2f} m'.format(closer / 1000.0),
        0 if gap is None else gap),
        (12, 62), cv2.FONT_HERSHEY_SIMPLEX, .7, (210, 210, 210), 1)
    status = {'legs_mm': [] if target is None else [target_mm],
              'closer_mm': closer, 'gap_ms': gap, 'shadow': True}
    status.update(command)
    return status


def main(device, engine, folder, interval=0.12, drive=False):
    matrix = np.asarray(json.loads((folder / 'calibration.json').read_text())['projection'])
    controller = FollowController()
    client = AutoClient() if drive else None
    if client is not None:
        client.arm()
    cv2.setNumThreads(1)
    with subprocess.Popen(
        [str(folder / 'nx_leg_engine'), engine], stdin=subprocess.PIPE, stdout=subprocess.PIPE
    ) as worker:
        try:
            if worker.stdout.read(1) != b'R':
                raise RuntimeError('TensorRT engine failed to start')

            def on_pair(jpeg, raw, gap):
                image = cv2.imdecode(np.frombuffer(jpeg, np.uint8), cv2.IMREAD_COLOR)
                if image is None or image.shape[:2] != (720, 1280):
                    raise RuntimeError('Expected 1280x720 RGB frame')
                depth = align(np.frombuffer(raw, '<u2').reshape(480, 640), matrix)
                status = render(worker, image, depth, gap, controller, time.monotonic())
                if client is not None:
                    client.send(status['forward'], status['turn'])
                ok, encoded = cv2.imencode('.jpg', cv2.resize(image, (960, 540)),
                                          [cv2.IMWRITE_JPEG_QUALITY, 80])
                if not ok:
                    raise RuntimeError('Preview JPEG encode failed')
                print('YRT_RGBD_STATUS ' + json.dumps(status), flush=True)
                print('YRT_RGBD_JPEG ' + base64.b64encode(encoded).decode('ascii'), flush=True)

            collect(device, None, on_pair=on_pair, seconds=90, interval=interval)
        finally:
            worker.stdin.close()
            try:
                worker.wait(timeout=3)
            except subprocess.TimeoutExpired:
                worker.kill()
                worker.wait()
            if client is not None:
                client.close()
                print('YRT_FOLLOW released', flush=True)


if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], Path(sys.argv[3]),
         float(sys.argv[4]) if len(sys.argv) > 4 and sys.argv[4] else 0.12,
         len(sys.argv) > 5 and sys.argv[5] == 'drive')

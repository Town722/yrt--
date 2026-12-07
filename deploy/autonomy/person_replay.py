"""Track a selected person in a local video, checking their shirt color."""

import argparse
from pathlib import Path
import time

import cv2
import numpy as np


def shirt_signature(frame, box):
    x1, y1, x2, y2 = box
    width, height = x2 - x1, y2 - y1
    left, right = (int(np.clip(x1 + f * width, 0, frame.shape[1])) for f in (0.28, 0.72))
    top, bottom = (int(np.clip(y1 + f * height, 0, frame.shape[0])) for f in (0.23, 0.50))
    crop = frame[top:bottom, left:right]
    if min(crop.shape[:2]) < 8:
        return None
    hue, saturation, value = np.moveaxis(cv2.cvtColor(crop, cv2.COLOR_BGR2HSV), -1, 0)
    # Use hue for colored fabric and brightness for black, gray and white.
    hue_bin = ((hue.astype(np.int32) + 7) % 180) // 15
    neutral_bin = np.digitize(value, (55, 170))
    bins = np.where((saturation >= 52) & (value >= 40), hue_bin, 12 + neutral_bin)
    histogram = np.bincount(bins.ravel(), minlength=15).astype(np.float32)
    return histogram / histogram.sum()


def tracking_state(target_id, reference, candidates, max_distance):
    matches = [
        track_id for track_id, signature in candidates
        if signature is not None
        and cv2.compareHist(reference, signature, cv2.HISTCMP_BHATTACHARYYA) <= max_distance
    ]
    if len(matches) > 1:
        return 'ambiguous'
    if matches == [target_id]:
        return 'tracking'
    seen = any(track_id == target_id for track_id, _ in candidates)
    return 'color_uncertain' if seen else 'target_lost'


def select_target(x, y, boxes, candidates):
    matches = [
        candidate for box, candidate in zip(boxes, candidates)
        if box[0] <= x <= box[2] and box[1] <= y <= box[3]
    ]
    if len(matches) == 1 and matches[0][1] is not None:
        return matches[0]
    return None


def draw_box(frame, box, color):
    x1, y1, x2, y2 = (int(value) for value in box)
    cv2.rectangle(frame, (x1, y1), (x2, y2), color, 2)


def video_frames(path):
    capture = cv2.VideoCapture(str(path))
    try:
        if not capture.isOpened():
            raise ValueError('无法打开录像')
        while True:
            ok, frame = capture.read()
            if not ok:
                return
            yield frame
    finally:
        capture.release()


def live_frames(directory):
    newest_seen = None
    while True:
        newest = max(directory.glob('*.jpg'), default=None)
        if newest is not None and newest != newest_seen:
            newest_seen = newest
            try:
                if time.time_ns() - newest.stat().st_mtime_ns <= 1_500_000_000:
                    yield cv2.imdecode(np.frombuffer(newest.read_bytes(), np.uint8), cv2.IMREAD_COLOR)
                    continue
            except OSError:
                pass
        yield None


def replay(args, model):
    frames = live_frames(args.samples) if args.samples else video_frames(args.video)
    selected = None
    snapshot = None
    last_picture = time.monotonic()
    window = 'Person Tracking'

    def pick(event, x, y, flags, userdata):
        nonlocal selected
        if event == cv2.EVENT_LBUTTONDOWN and snapshot is not None:
            if args.samples and time.monotonic() - last_picture > 1.5:
                return
            target = select_target(x, y, *snapshot)
            if target is not None:
                selected = target

    try:
        cv2.namedWindow(window, cv2.WINDOW_NORMAL)
        cv2.setMouseCallback(window, pick)
        notice = np.zeros((160, 640, 3), dtype=np.uint8)
        cv2.putText(notice, 'Waiting for fresh video samples', (12, 80),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 220, 255), 2)
        cv2.imshow(window, notice)
        for frame in frames:
            if frame is None:
                if time.monotonic() - last_picture > 1.5:
                    selected = None
                    snapshot = None
                    cv2.imshow(window, notice)
                key = cv2.waitKey(100) & 0xff
                if key in (27, ord('q')) or cv2.getWindowProperty(window, cv2.WND_PROP_VISIBLE) < 1:
                    return
                if key == ord('r'):
                    selected = None
                continue
            if args.samples and time.monotonic() - last_picture > 1.5:
                selected = None
            last_picture = time.monotonic()
            result = model.track(frame, persist=True, classes=[0], tracker='bytetrack.yaml',
                                 imgsz=args.imgsz, verbose=False)[0]
            detected = result.boxes
            ids = [] if detected.id is None else detected.id.int().cpu().tolist()
            boxes = [] if not ids else detected.xyxy.cpu().tolist()
            candidates = [(track_id, shirt_signature(frame, box))
                          for track_id, box in zip(ids, boxes)]
            snapshot = (boxes, candidates)
            for box in boxes:
                draw_box(frame, box, (180, 180, 180))
            state = 'Click a person' if ids else 'Waiting for person'
            if selected is not None:
                target_id, reference = selected
                state = tracking_state(target_id, reference, candidates, args.color_distance)
                if state == 'tracking':
                    box = boxes[ids.index(target_id)]
                    draw_box(frame, box, (80, 220, 80))
                    offset = (box[0] + box[2]) / frame.shape[1] - 1
                    state = 'Tracking #{}  Offset {:+.2f}'.format(target_id, offset)
            cv2.putText(frame, state + '  [R: clear, Q: quit]', (12, 28),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 220, 255), 2)
            cv2.imshow(window, frame)
            key = cv2.waitKey(1) & 0xff
            if key in (27, ord('q')) or cv2.getWindowProperty(window, cv2.WND_PROP_VISIBLE) < 1:
                return
            if key == ord('r'):
                selected = None
    finally:
        frames.close()
        cv2.destroyAllWindows()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('video', type=Path, nargs='?')
    source = parser.add_mutually_exclusive_group()
    source.add_argument('--samples', type=Path, help='Live ground-station sample directory')
    source.add_argument('--choose-samples', action='store_true')
    parser.add_argument('--weights', type=Path, required=True, help='Local yolo26n.pt')
    parser.add_argument('--imgsz', type=int, default=640)
    parser.add_argument('--color-distance', type=float, default=0.42)
    args = parser.parse_args()
    if args.choose_samples:
        import tkinter as tk
        from tkinter import filedialog

        if args.video:
            parser.error('请只选择一个画面来源')
        root = tk.Tk()
        root.withdraw()
        try:
            folder = filedialog.askdirectory(title='选择本次采集的 YRT-frames 文件夹', mustexist=True)
        finally:
            root.destroy()
        if not folder:
            return
        args.samples = Path(folder)
    if bool(args.video) == bool(args.samples):
        parser.error('请选择本地录像或 --samples 采集目录')
    if ((args.video and not args.video.is_file()) or
            (args.samples and not args.samples.is_dir()) or not args.weights.is_file()):
        parser.error('需要有效的画面来源和本地 YOLO 权重文件')
    if not 0 < args.color_distance < 1:
        parser.error('--color-distance 必须介于 0 和 1 之间')
    from ultralytics import YOLO

    replay(args, YOLO(str(args.weights)))


if __name__ == '__main__':
    main()

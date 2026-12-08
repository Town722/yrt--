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


def select_target(x, y, boxes, candidates, require_color=True):
    matches = [
        candidate for box, candidate in zip(boxes, candidates)
        if box[0] <= x <= box[2] and box[1] <= y <= box[3]
    ]
    if len(matches) == 1 and (not require_color or matches[0][1] is not None):
        return matches[0]
    return None


def target_depth_mm(depth, box, other_boxes):
    """Estimate distance from a depth image already aligned to the RGB pixels."""
    if depth is None or depth.ndim != 2 or depth.dtype != np.uint16:
        return None
    x1, y1, x2, y2 = box
    # Use the inner torso to reduce background and bounding-box edge effects.
    left, right = (int(np.clip(x1 + t * (x2 - x1), 0, depth.shape[1]))
                   for t in (0.35, 0.65))
    top, bottom = (int(np.clip(y1 + t * (y2 - y1), 0, depth.shape[0]))
                   for t in (0.28, 0.55))
    if any(x1 < other[2] and other[0] < x2
           and y1 < other[3] and other[1] < y2 for other in other_boxes):
        return None
    region = depth[top:bottom, left:right]
    values = region[(region >= 400) & (region <= 8000)]
    if values.size < max(32, region.size * 0.45):
        return None
    near, median, far = np.percentile(values, (15, 50, 85))
    if far - near > max(180, median * 0.15):
        return None
    return float(median)


def segmented_depth_mm(depth, mask):
    """Measure depth inside visible person pixels, keeping uncertain readings blank."""
    if (depth is None or mask is None or depth.ndim != 2
            or depth.shape != mask.shape or depth.dtype != np.uint16):
        return None
    inner = cv2.erode(mask, np.ones((5, 5), np.uint8),
                      borderType=cv2.BORDER_CONSTANT, borderValue=0)
    pixels = depth[inner != 0]
    values = pixels[(pixels >= 400) & (pixels <= 8000)]
    if values.size < max(80, pixels.size * 0.25):
        return None
    near, median, far = np.percentile(values, (15, 50, 85))
    if far - near > max(180, median * 0.15):
        return None
    return float(median)


def person_masks(result, count, frame_shape):
    if result.masks is None or tuple(result.masks.data.shape) != (count, *frame_shape):
        return [None] * count
    return (result.masks.data > 0).byte().cpu().numpy()


def leg_region(mask, box):
    """Choose lower-body pixels from the visible person instance."""
    top = max(0, int(box[1]))
    bottom = min(mask.shape[0], int(np.ceil(box[3])))
    height = bottom - top
    # A top-clipped person already consists mainly of their lower body here.
    start = top + int(height * (0.22 if top <= mask.shape[0] * .025 else 0.55))
    end = top + int(height * 0.96)
    legs = np.zeros_like(mask)
    legs[start:end] = mask[start:end]
    return legs


class RangeMode:
    def __init__(self):
        self.mode = None
        self.votes = 0

    def update(self, top_clipped, person_mm):
        if top_clipped:
            self.mode = 'Legs'
            self.votes = 0
            return self.mode
        if self.mode is None:
            if person_mm is not None:
                self.mode = 'Person' if person_mm >= 2700 else 'Legs'
            return self.mode or 'Legs'
        switch = person_mm is not None and (
            (self.mode == 'Legs' and person_mm >= 2700)
            or (self.mode == 'Person' and person_mm <= 2200))
        self.votes = self.votes + 1 if switch else 0
        if self.votes >= 3:
            self.mode = 'Person' if self.mode == 'Legs' else 'Legs'
            self.votes = 0
        return self.mode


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
            yield frame, None
    finally:
        capture.release()


def sample_frames(directory, registered_depth=False, recorded=False):
    newest_seen = None
    files = iter(sorted(directory.glob('*.jpg'))) if recorded else None
    while True:
        newest = next(files, None) if recorded else max(directory.glob('*.jpg'), default=None)
        if recorded and newest is None:
            return
        if newest is not None and newest != newest_seen:
            newest_seen = newest
            try:
                if recorded or time.time_ns() - newest.stat().st_mtime_ns <= 1_500_000_000:
                    frame = cv2.imdecode(np.frombuffer(newest.read_bytes(), np.uint8), cv2.IMREAD_COLOR)
                    depth = None
                    if frame is not None and registered_depth:
                        path = newest.with_suffix('.depth.png')
                        if path.is_file():
                            data = cv2.imdecode(np.frombuffer(path.read_bytes(), np.uint8),
                                                cv2.IMREAD_UNCHANGED)
                            if data is not None and data.shape == frame.shape[:2]:
                                depth = data
                    yield frame, depth
                    continue
            except OSError:
                pass
        yield None, None


def replay(args, model):
    frames = (sample_frames(args.samples, args.registered_depth, args.recorded_samples) if args.samples
              else video_frames(args.video))
    selected = None
    snapshot = None
    segmentation = model.task == 'segment'
    range_mode = RangeMode()
    last_picture = time.monotonic()
    window = 'Person Tracking'

    def pick(event, x, y, flags, userdata):
        nonlocal selected, range_mode
        if event == cv2.EVENT_LBUTTONDOWN and snapshot is not None:
            if args.samples and not args.recorded_samples and time.monotonic() - last_picture > 1.5:
                return
            target = select_target(x, y, *snapshot, require_color=not segmentation)
            if target is not None:
                selected = target
                range_mode = RangeMode()

    try:
        cv2.namedWindow(window, cv2.WINDOW_NORMAL)
        cv2.setMouseCallback(window, pick)
        notice = np.zeros((160, 640, 3), dtype=np.uint8)
        cv2.putText(notice, 'Waiting for fresh video samples', (12, 80),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 220, 255), 2)
        cv2.imshow(window, notice)
        for frame, depth in frames:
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
            if args.samples and not args.recorded_samples and time.monotonic() - last_picture > 1.5:
                selected = None
            last_picture = time.monotonic()
            result = model.track(frame, persist=True, classes=[0], tracker='bytetrack.yaml',
                                 imgsz=args.imgsz, retina_masks=segmentation, verbose=False)[0]
            detected = result.boxes
            ids = [] if detected.id is None else detected.id.int().cpu().tolist()
            boxes = [] if not ids else detected.xyxy.cpu().tolist()
            candidates = [(track_id, None if segmentation else shirt_signature(frame, box))
                          for track_id, box in zip(ids, boxes)]
            masks = person_masks(result, len(ids), frame.shape[:2]) if segmentation else None
            snapshot = (boxes, candidates)
            for box in boxes:
                draw_box(frame, box, (180, 180, 180))
            state = 'Click a person' if ids else 'Waiting for person'
            if selected is not None:
                target_id, reference = selected
                if segmentation:
                    index = ids.index(target_id) if target_id in ids else None
                    mask = masks[index] if index is not None else None
                    state = 'tracking' if mask is not None and np.any(mask) else 'target_lost'
                    if state == 'tracking':
                        x1, y1, x2, y2 = boxes[index]
                        if any(i != index and x1 < b[2] and b[0] < x2
                               and y1 < b[3] and b[1] < y2 for i, b in enumerate(boxes)):
                            state = 'Person overlap - click again'
                    if state != 'tracking':
                        selected = None
                else:
                    state = tracking_state(target_id, reference, candidates, args.color_distance)
                if state == 'tracking':
                    target_index = ids.index(target_id)
                    box = boxes[target_index]
                    draw_box(frame, box, (80, 220, 80))
                    offset = (box[0] + box[2]) / frame.shape[1] - 1
                    state = 'Tracking #{}  Offset {:+.2f}'.format(target_id, offset)
                    if segmentation:
                        mode = 'Legs' if args.legs else 'Person'
                        distance = None
                        if args.adaptive_range:
                            top_clipped = box[1] <= frame.shape[0] * .025
                            full_mm = None if top_clipped else segmented_depth_mm(depth, mask)
                            mode = range_mode.update(top_clipped, full_mm)
                            if mode == 'Person':
                                distance = full_mm
                        if mode == 'Legs':
                            mask = leg_region(mask, box)
                        if args.registered_depth and not (args.adaptive_range and mode == 'Person'):
                            distance = segmented_depth_mm(depth, mask)
                        visible = mask != 0
                        frame[visible] = (frame[visible] * .7 + np.array([40, 255, 40]) * .3)
                        state += '  {} {} px'.format(mode, int(visible.sum()))
                    if args.registered_depth:
                        if not segmentation:
                            distance = target_depth_mm(depth, box, [
                                other for index, other in enumerate(boxes) if index != target_index
                            ])
                        state += ('  {:.2f} m'.format(distance / 1000)
                                  if distance is not None else '  Depth unavailable')
            cv2.putText(frame, state + '  [R: clear, Q: quit]', (12, 28),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 220, 255), 2)
            cv2.imshow(window, frame)
            key = cv2.waitKey(250 if args.recorded_samples else 1) & 0xff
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
    parser.add_argument('--registered-depth', action='store_true',
                        help='Read synchronized, RGB-aligned 16-bit mm depth PNGs beside JPEG samples')
    parser.add_argument('--recorded-samples', action='store_true',
                        help='Play each saved pair in order instead of waiting for live samples')
    region = parser.add_mutually_exclusive_group()
    region.add_argument('--legs', action='store_true',
                        help='Display and range the lower-body region of the selected mask')
    region.add_argument('--adaptive-range', action='store_true',
                        help='Use legs nearby and switch to the whole person farther away')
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
    if (args.registered_depth or args.recorded_samples) and not args.samples:
        parser.error('深度显示和样本回放需要样本目录')
    if args.adaptive_range and not args.registered_depth:
        parser.error('--adaptive-range 需要 --registered-depth')
    if ((args.video and not args.video.is_file()) or
            (args.samples and not args.samples.is_dir()) or not args.weights.is_file()):
        parser.error('需要有效的画面来源和本地 YOLO 权重文件')
    if not 0 < args.color_distance < 1:
        parser.error('--color-distance 必须介于 0 和 1 之间')
    from ultralytics import YOLO

    model = YOLO(str(args.weights))
    if (args.legs or args.adaptive_range) and model.task != 'segment':
        parser.error('腿部模式需要实例分割模型权重')
    replay(args, model)


if __name__ == '__main__':
    main()

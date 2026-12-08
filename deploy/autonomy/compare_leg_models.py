"""Compare SCHP Pascal leg pixels with YOLO person-mask crops on saved RGB-D pairs."""

import argparse
import csv
import json
from pathlib import Path

import cv2
import numpy as np
from PIL import Image

from person_replay import leg_region, person_masks, segmented_depth_mm


def parse_body_parts(session, rgb):
    image = Image.fromarray(cv2.cvtColor(rgb, cv2.COLOR_BGR2RGB))
    resized = image.resize((512, 512), Image.Resampling.BILINEAR)
    tensor = np.asarray(resized, dtype=np.float32) * (1 / 255)
    tensor = (tensor - np.array([.406, .456, .485], dtype=np.float32)) / np.array(
        [.225, .224, .229], dtype=np.float32)
    result = session.run(['logits'], {'pixel_values': tensor.transpose(2, 0, 1)[None]})[0]
    labels = result[0].argmax(axis=0).astype(np.uint8)
    return cv2.resize(labels, (rgb.shape[1], rgb.shape[0]), interpolation=cv2.INTER_NEAREST)


def parse_legs(session, rgb):
    labels = parse_body_parts(session, rgb)
    return ((labels == 5) | (labels == 6)).astype(np.uint8)


def draw_preview(rgb, mask, label):
    preview = rgb.copy()
    colored = mask != 0
    preview[colored] = preview[colored] * .6 + np.array([40, 255, 40]) * .4
    preview = cv2.resize(preview, (480, 270))
    cv2.rectangle(preview, (0, 0), (480, 26), (20, 20, 20), -1)
    cv2.putText(preview, label, (6, 18), cv2.FONT_HERSHEY_SIMPLEX, .5, (255, 255, 255), 1)
    return preview


def compare(folder, output, yolo, session):
    output.mkdir(parents=True, exist_ok=True)
    records = json.loads((folder / 'pairs.json').read_text(encoding='utf-8'))
    sample_every = max(1, len(records) // 10)
    previews = []
    with (output / 'comparison.csv').open('w', newline='', encoding='utf-8') as file:
        writer = csv.writer(file)
        writer.writerow(['frame', 'seconds', 'yolo_px', 'schp_px', 'yolo_mm', 'schp_mm', 'mask_iou'])
        for i, record in enumerate(records):
            stem = record['id']
            rgb = cv2.imread(str(folder / (stem + '.jpg')))
            depth = cv2.imread(str(folder / (stem + '.depth.png')), cv2.IMREAD_UNCHANGED)
            if rgb is None or depth is None:
                raise OSError('Missing or invalid sample {}'.format(stem))
            result = yolo.predict(rgb, classes=[0], imgsz=640, retina_masks=True, verbose=False)[0]
            masks = person_masks(result, len(result.boxes), rgb.shape[:2])
            base = np.zeros(rgb.shape[:2], np.uint8)
            if len(result.boxes) == 1 and masks[0] is not None:
                base = leg_region(masks[0], result.boxes.xyxy[0].cpu().tolist())
            part = parse_legs(session, rgb)
            base_mm = segmented_depth_mm(depth, base)
            part_mm = segmented_depth_mm(depth, part)
            union = np.count_nonzero(base | part)
            iou = np.count_nonzero(base & part) / union if union else None
            writer.writerow([stem, record['elapsed_s'], int(base.sum()), int(part.sum()),
                             base_mm, part_mm, iou])
            if i % sample_every == 0:
                stamp = '{:.1f}s'.format(record['elapsed_s'])
                previews.append(np.hstack((
                    draw_preview(rgb, base, 'YOLO crop {} {}'.format(stamp, base_mm)),
                    draw_preview(rgb, part, 'SCHP legs {} {}'.format(stamp, part_mm)),
                )))
    cv2.imwrite(str(output / 'comparison.jpg'), np.vstack(previews))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--onnx', required=True, type=Path)
    parser.add_argument('--yolo', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    parser.add_argument('samples', nargs='+', type=Path)
    args = parser.parse_args()
    import onnxruntime as ort
    from ultralytics import YOLO

    settings = ort.SessionOptions()
    settings.intra_op_num_threads = 6
    session = ort.InferenceSession(str(args.onnx), sess_options=settings,
                                   providers=['CPUExecutionProvider'])
    yolo = YOLO(str(args.yolo))
    for folder in args.samples:
        compare(folder, args.output / folder.name, yolo, session)
        print('Compared {}'.format(folder), flush=True)


if __name__ == '__main__':
    main()

"""Calibrate Astra registered depth pixels to the production UVC image."""

import argparse
import json
from pathlib import Path

import cv2
import numpy as np


DEPTH_SHAPE = (480, 640)
COLOR_SHAPE = (720, 1280)


def image(path, flags):
    decoded = cv2.imdecode(np.frombuffer(path.read_bytes(), np.uint8), flags)
    if decoded is None:
        raise ValueError('Cannot decode {}'.format(path))
    return decoded


def load_pair(folder):
    rgb = image(folder / 'color.jpg', cv2.IMREAD_COLOR)
    depth = image(folder / 'depth.pgm', cv2.IMREAD_UNCHANGED)
    if rgb.shape[:2] != COLOR_SHAPE or depth.shape != DEPTH_SHAPE or depth.dtype != np.uint16:
        raise ValueError('Expected 1280x720 UVC color and 640x480 uint16 depth')
    return rgb, depth


def board_depth(depth, corners):
    """Interpolate the board plane at the outline, away from mixed edge pixels."""
    corners = np.asarray(corners, dtype=float)
    inner = np.round(corners.mean(axis=0) + 0.65 * (corners - corners.mean(axis=0)))
    mask = np.zeros(depth.shape, np.uint8)
    cv2.fillConvexPoly(mask, inner.astype(np.int32), 1)
    y, x = np.nonzero((mask != 0) & (depth > 0))
    if len(x) < 200:
        raise ValueError('The marked board has too few valid depth pixels')
    xy = np.column_stack((x / 640, y / 480, np.ones(len(x))))
    inverse = 1000.0 / depth[y, x]
    for _ in range(3):
        plane, _, rank, _ = np.linalg.lstsq(xy, inverse, rcond=None)
        if rank != 3:
            raise ValueError('The marked board is too narrow')
        residual = abs(xy @ plane - inverse)
        keep = residual <= max(0.02, np.percentile(residual, 80))
        xy, inverse = xy[keep], inverse[keep]
    inverse_at_corners = np.column_stack((corners / (640, 480), np.ones(4))) @ plane
    if np.any(inverse_at_corners <= 0) or np.median(residual) > 0.04:
        raise ValueError('Depth samples do not agree on a board plane')
    return 1000.0 / inverse_at_corners


def mark(folder):
    rgb, depth = load_pair(folder)
    resized = cv2.resize(rgb, (640, 480), interpolation=cv2.INTER_AREA)
    mapped = cv2.applyColorMap(np.clip((depth.astype(float) - 350) * 255 / 2200,
                                      0, 255).astype(np.uint8), cv2.COLORMAP_TURBO)
    mapped[depth == 0] = 0
    # This OpenNI stream mirrors horizontally relative to the UVC image.
    background = np.vstack((np.hstack((resized, cv2.flip(mapped, 1))),
                            np.zeros((40, 1280, 3), np.uint8)))
    window = 'Astra calibration'
    labels = ('top-left', 'top-right', 'bottom-right', 'bottom-left')
    points = []

    def click(event, x, y, flags, userdata):
        if event != cv2.EVENT_LBUTTONDOWN or len(points) == 8 or not 0 <= y < 480:
            return
        if len(points) < 4 and 0 <= x < 640:
            points.append((x, y))
        elif len(points) >= 4 and 640 <= x < 1280:
            points.append((x, y))

    cv2.namedWindow(window, cv2.WINDOW_NORMAL)
    cv2.resizeWindow(window, 1280, 520)
    cv2.setMouseCallback(window, click)
    try:
        while True:
            shown = background.copy()
            if len(points) < 8:
                side = 'Color (left)' if len(points) < 4 else 'Depth (right)'
                status = '{}: click the board {} corner'.format(side, labels[len(points) % 4])
            else:
                status = 'Enter: save corners'
            for i, (x, y) in enumerate(points):
                cv2.circle(shown, (x, y), 5, (255, 255, 255), 2)
                cv2.putText(shown, str(i % 4 + 1), (x + 7, y - 4), 0, .6, (255, 255, 255), 2)
            cv2.putText(shown, status + '  R: reset  Esc: cancel', (8, 505),
                        cv2.FONT_HERSHEY_SIMPLEX, .65, (255, 255, 255), 1)
            cv2.imshow(window, shown)
            key = cv2.waitKey(30) & 255
            if key == 27 or cv2.getWindowProperty(window, cv2.WND_PROP_VISIBLE) < 1:
                return
            if key in (8, ord('r')):
                points.clear()
            if key in (10, 13) and len(points) == 8:
                break
    finally:
        cv2.destroyAllWindows()
    rgb_xy = np.asarray(points[:4]) * (2, 1.5)
    src = np.asarray([(1279 - x, y) for x, y in points[4:]])
    for corners in (rgb_xy, src):
        if not cv2.isContourConvex(corners.astype(np.float32)) or abs(
                cv2.contourArea(corners.astype(np.float32))) < 250:
            raise ValueError('Mark four board corners in the displayed order')
    z = board_depth(depth, src)
    record = {'depth_xy_mm': np.column_stack((src, z)).tolist(), 'color_xy': rgb_xy.tolist()}
    (folder / 'corners.json').write_text(json.dumps(record, indent=2), encoding='utf-8')


def model_input(points):
    x, y, z = np.asarray(points).T
    z = z / 1000
    return np.column_stack(((x / 640 - 0.5) * z, (y / 480 - 0.5) * z, z, np.ones(len(z))))


def solve(observations):
    source = model_input(np.concatenate([pair[0] for pair in observations]))
    target = np.concatenate([pair[1] for pair in observations]) / (1280, 720) - 0.5
    zeros = np.zeros_like(source)
    rows_x = np.hstack((source, zeros, -target[:, :1] * source))
    rows_y = np.hstack((zeros, source, -target[:, 1:] * source))
    _, singular, basis = np.linalg.svd(np.vstack((rows_x, rows_y)), full_matrices=False)
    if singular[-2] <= singular[0] * 1e-5:
        raise ValueError('Board locations do not constrain a projection')
    return basis[-1].reshape(3, 4)


def project(matrix, points):
    homogeneous = model_input(points) @ matrix.T
    with np.errstate(divide='ignore', invalid='ignore'):
        return (homogeneous[:, :2] / homogeneous[:, 2:] + 0.5) * (1280, 720)


def fit(folders, output):
    observations = []
    for folder in folders:
        record = json.loads((folder / 'corners.json').read_text(encoding='utf-8'))
        observations.append((np.asarray(record['depth_xy_mm']), np.asarray(record['color_xy'])))
    if len(observations) < 5 or np.ptp([np.median(pair[0][:, 2]) for pair in observations]) < 350:
        raise ValueError('Need five marked views with board distances spanning at least 350 mm')
    errors = []
    for i, (src, dst) in enumerate(observations):
        matrix = solve(observations[:i] + observations[i + 1:])
        error = np.linalg.norm(project(matrix, src) - dst, axis=1)
        print('{} held-out corner errors, px: {}'.format(folders[i].name, error.round(1).tolist()))
        errors.extend(error)
    p90 = float(np.percentile(errors, 90))
    if not np.isfinite(errors).all() or p90 > 15:
        raise ValueError('Held-out error exceeds the 15 px limit for a trial preview')
    output.write_text(json.dumps({'depth_shape': DEPTH_SHAPE, 'color_shape': COLOR_SHAPE,
                                  'held_out_p90_px': p90,
                                  'projection': solve(observations).tolist()}, indent=2),
                      encoding='utf-8')
    print('Held-out p90 {:.1f} pixels. Saved {}'.format(p90, output))


def align(depth, matrix):
    y, x = np.nonzero(depth)
    distances = depth[y, x]
    locations = project(matrix, np.column_stack((x, y, distances)))
    valid = (np.isfinite(locations).all(axis=1) & (locations[:, 0] >= 0)
             & (locations[:, 0] < 1280) & (locations[:, 1] >= 0) & (locations[:, 1] < 720))
    u, v = locations[valid].astype(np.int32).T
    flat = np.full(1280 * 720, 65536, dtype=np.int32)
    np.minimum.at(flat, v * 1280 + u, distances[valid].astype(np.int32))
    grid = flat.reshape(COLOR_SHAPE)
    # Fill only one-pixel gaps surrounded by consistent neighboring samples.
    kernel = np.ones((3, 3), dtype=np.uint8)
    known = grid != 65536
    nearest = cv2.erode(np.where(known, grid, 65536).astype(np.float32), kernel)
    farthest = cv2.dilate(np.where(known, grid, 0).astype(np.float32), kernel)
    count = cv2.filter2D(known.astype(np.float32), -1, kernel,
                        borderType=cv2.BORDER_CONSTANT)
    fill = ~known & (count >= 3) & (farthest - nearest <= 60)
    grid[fill] = ((nearest[fill] + farthest[fill]) / 2).astype(np.int32)
    grid[grid == 65536] = 0
    return grid.astype(np.uint16)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest='command', required=True)
    marking = modes.add_parser('mark')
    marking.add_argument('folder', type=Path)
    fitting = modes.add_parser('fit')
    fitting.add_argument('output', type=Path)
    fitting.add_argument('folders', type=Path, nargs='+')
    aligning = modes.add_parser('align')
    aligning.add_argument('calibration', type=Path)
    aligning.add_argument('folder', type=Path)
    aligning.add_argument('output', type=Path)
    args = parser.parse_args()
    if args.command == 'mark':
        mark(args.folder)
    elif args.command == 'fit':
        fit(args.folders, args.output)
    else:
        record = json.loads(args.calibration.read_text(encoding='utf-8'))
        _, depth = load_pair(args.folder)
        matrix = np.asarray(record['projection'], dtype=float)
        if matrix.shape != (3, 4) or not np.isfinite(matrix).all():
            raise ValueError('Invalid depth projection matrix')
        ok, encoded = cv2.imencode('.png', align(depth, matrix))
        if not ok:
            raise OSError('Could not encode aligned depth')
        args.output.write_bytes(encoded.tobytes())


if __name__ == '__main__':
    main()

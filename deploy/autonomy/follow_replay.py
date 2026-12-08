"""Observe one AprilTag target in a local color video and export frame data."""

import argparse
import csv
from pathlib import Path
import sys


def replay(args, cv2, writer):
    dictionary = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_APRILTAG_36h11)
    detector = cv2.aruco.ArucoDetector(dictionary)
    capture = cv2.VideoCapture(str(args.video))
    try:
        if not capture.isOpened():
            raise ValueError('无法打开录像：{}'.format(args.video))
        writer.writerow(('frame', 'video_ms', 'state', 'target_id',
                         'center_x_px', 'center_y_px', 'offset_x_normalized',
                         'distance_m'))
        frame_index = 0
        while True:
            ok, frame = capture.read()
            if not ok:
                if frame_index == 0:
                    raise ValueError('录像没有可解码的画面')
                return
            timestamp_ms = capture.get(cv2.CAP_PROP_POS_MSEC)
            corners, ids, _ = detector.detectMarkers(cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY))
            selected = [] if ids is None else [
                index for index, tag in enumerate(ids.ravel()) if tag == args.tag_id
            ]
            state, x, y, offset = 'not_visible', None, None, None
            if len(selected) == 1:
                state = 'visible'
                index = selected[0]
                x, y = (float(value) for value in corners[index].reshape(4, 2).mean(axis=0))
                offset = 2 * x / (frame.shape[1] - 1) - 1
                if args.preview:
                    cv2.aruco.drawDetectedMarkers(frame, [corners[index]], ids[index:index + 1])
            elif len(selected) > 1:
                state = 'ambiguous'
            writer.writerow((frame_index, round(timestamp_ms, 3), state, args.tag_id,
                             x, y, offset, None))
            frame_index += 1
            if args.preview:
                cv2.putText(frame, 'ID {}: {}'.format(args.tag_id, state), (12, 28),
                            cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 220, 255), 2)
                cv2.imshow('YRT Follow Replay', frame)
                if cv2.waitKey(1) & 0xff in (27, ord('q')):
                    return
    finally:
        capture.release()
        if args.preview:
            cv2.destroyAllWindows()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('video', type=Path, help='Existing local video file')
    parser.add_argument('--tag-id', type=int, default=0, choices=range(587), metavar='0-586')
    parser.add_argument('--csv', type=Path, help='New CSV file (defaults to standard output)')
    parser.add_argument('--preview', action='store_true')
    args = parser.parse_args()
    if not args.video.is_file():
        parser.error('需要本地录像文件')
    try:
        import cv2

        if args.csv is None:
            replay(args, cv2, csv.writer(sys.stdout, lineterminator='\n'))
        else:
            with args.csv.open('x', encoding='utf-8', newline='') as output:
                replay(args, cv2, csv.writer(output))
    except (ImportError, AttributeError, OSError, ValueError) as error:
        parser.exit(1, '{}\n'.format(error))


if __name__ == '__main__':
    main()

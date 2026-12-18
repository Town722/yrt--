import os, sys, glob
import cv2

repo = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
out_dir = sys.argv[1] if len(sys.argv) > 1 else os.path.join(repo, 'Docs', 'Evidence', 'V25', 'demo_video')
frames_dir = sys.argv[3] if len(sys.argv) > 3 else os.path.join(out_dir, 'frames')
frames = sorted(glob.glob(os.path.join(frames_dir, 'frame_*.jpg')))
if not frames:
    raise SystemExit('no frames in ' + frames_dir)
first = cv2.imread(frames[0])
h, w = first.shape[:2]
out_path = sys.argv[2] if len(sys.argv) > 2 else os.path.join(repo, 'Docs', '演示视频_山林巡查车V2.5.mp4')
fps = 15.0
for fourcc in ('avc1', 'mp4v'):
    vw = cv2.VideoWriter(out_path, cv2.VideoWriter_fourcc(*fourcc), fps, (w, h))
    if vw.isOpened():
        break
    vw.release()
else:
    raise SystemExit('no video writer')
for i, f in enumerate(frames):
    img = cv2.imread(f)
    if img is None:
        continue
    if img.shape[:2] != (h, w):
        img = cv2.resize(img, (w, h))
    vw.write(img)
vw.release()
print(f'encoded {len(frames)} frames {w}x{h} -> {out_path}')
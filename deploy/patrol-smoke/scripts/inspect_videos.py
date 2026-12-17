"""Contact sheets for manual annotations, independent of detector outputs."""
from pathlib import Path
import csv
import cv2
import numpy as np

def inspect():
    dest = Path("logs")
    dest.mkdir(exist_ok=True)
    with (dest/"videos.csv").open("w",newline="") as f:
        w = csv.writer(f)
        w.writerow(["file","frames","fps","duration","width","height"])
        for label in ("pos","neg"):
            tiles = []
            for p in sorted(Path("data/raw/videos/firesense",label).glob("*.avi")):
                c = cv2.VideoCapture(str(p))
                frames,fps = int(c.get(7)),c.get(5)
                images = []
                while True:
                    ok,im = c.read()
                    if not ok:
                        break
                    images.append(cv2.resize(im,(240,140)))
                frames = len(images)
                w.writerow([p.name,frames,fps,frames/fps,c.get(3),c.get(4)])
                if not frames:
                    continue
                parts = []
                for frac in (0,.1,.35,.65,.93):
                    tile = images[int(frames*frac)].copy()
                    cv2.putText(tile,p.name[4:9]+f" {frames*frac/fps:.1f}s",(4,16),0,.44,(0,255,255),1)
                    parts.append(tile)
                c.release()
                tiles.append(np.hstack(parts))
            cv2.imwrite(str(dest/(label+".jpg")),np.vstack(tiles))

if __name__=="__main__":
    inspect()

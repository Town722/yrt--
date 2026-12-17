"""Screen one frame per second against the frozen training split."""
import csv
import json
from pathlib import Path
import cv2
from prepare_data import phash

with open("data/frozen.jsonl") as f:
    train = [(r["phash"],r["id"]) for r in map(json.loads,f) if r["split"]=="train"]
with open("configs/video_events.csv") as f:
    clips = [next(Path("data/raw/videos/firesense").rglob(r["file"])) for r in csv.DictReader(f)]
with open("logs/video-overlap.csv","w",newline="") as f:
    w = csv.writer(f)
    w.writerow(["clip","frame","min_hamming","nearest_train","review"])
    for p in clips:
        c = cv2.VideoCapture(str(p))
        step = max(1,round(c.get(5)))
        i = 0
        while c.grab():
            if i%step==0:
                ok,x = c.retrieve()
                if ok:
                    h = phash(x)
                    d,uid = min(((h^v).bit_count(),k) for v,k in train)
                    w.writerow([p.name,i,d,uid,int(d<=5)])
            i+=1
        c.release()

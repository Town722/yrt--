import csv
import hashlib
import json
from pathlib import Path
import cv2
import numpy as np
from metrics import dataset

plan = json.loads(Path("configs/plan.json").read_text())
assert hashlib.sha256(Path("data/frozen.jsonl").read_bytes()).hexdigest()==plan["frozen"]
cache = np.load("data/cache320.npy",mmap_mode="r")
seen = {}
with open("logs/box_sizes.csv","w",newline="") as f:
    w = csv.writer(f)
    w.writerow(["split","id","group","w","h","w320","h320","w640","h640","small"])
    for split in ("train","val","test"):
        rows = dataset(split)
        shapes = []
        for r in rows:
            for key in [r["sha"],r["component"],*r["groups"]]:
                assert seen.setdefault(key,split)==split
            for x,y,a,b in r["boxes"]:
                sizes = [a*r["w"],b*r["h"],a*r["pad"][2],b*r["pad"][3],
                         a*round(640*r["w"]/max(r["w"],r["h"])),b*round(640*r["h"]/max(r["w"],r["h"]))]
                w.writerow([split,r["id"],r["component"],*sizes,int(a*b<=.01)])
                if a*b<=.01:
                    shapes.append(sizes)
        print(split,len(rows),len(shapes),"median",np.median(shapes,axis=0))
        if split=="train":
            tiles = []
            for condition in [lambda r:any(a*b<=.01 for _,_,a,b in r["boxes"]),
                              lambda r:not r["boxes"],lambda r:any(a>.85 for _,_,a,b in r["boxes"])]:
                for r in list(filter(condition,rows))[:5]:
                    t = cache[r["i"]].copy()
                    x,y,a,b=r["pad"]
                    for cx,cy,u,v in r["boxes"]:
                        cv2.rectangle(t,(int(x+a*(cx-u/2)),int(y+b*(cy-v/2))),
                                      (int(x+a*(cx+u/2)),int(y+b*(cy+v/2))),(0,210,255),1)
                    cv2.putText(t,r["id"],(3,19),0,.46,(0,210,255),1)
                    tiles.append(t)
            cv2.imwrite("logs/local-audit.jpg",np.vstack([np.hstack(tiles[i:i+5]) for i in range(0,15,5)]))
for p in ["data/cache320.npy","data/frozen.jsonl","configs/plan.json","configs/video_events.csv","samples/demo.mp4"]:
    with open(p,"rb") as f:
        print(hashlib.file_digest(f,"sha256").hexdigest(),p)

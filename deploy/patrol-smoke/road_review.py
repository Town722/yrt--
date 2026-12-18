"""Sample continuous PTS, no concatenation. Never infer a negative label from predictions."""
import argparse
from pathlib import Path
import json
import csv
from demo import frames,NS,save_evidence,annotate
from smoke import Detector
import av
import numpy as np
import cv2


def inspect(name,model):
    path = Path("data/raw/videos")/(name+".webm")
    root = Path("runs")/("road-"+name+"-"+(model or "contact"))
    root.mkdir(parents=True,exist_ok=True)
    with av.open(str(path)) as s:
        st = s.streams.video[0]
        st.thread_type = "AUTO"
        st.thread_count = 4
        print(name,s.duration/1e6,st.width,st.height,st.average_rate,flush=True)
        if not model:
            sheets = []
            for sec in range(0,int(s.duration/1e6),10):
                s.seek(sec*1000000)
                f = next(s.decode(st))
                tile = f.reformat(width=240,height=136,format="bgr24").to_ndarray()
                cv2.putText(tile,str(round(f.time,1)),(3,20),0,.5,(0,240,240),1)
                sheets.append(tile)
            for i in range(0,len(sheets),48):
                page = sheets[i:i+48]
                page.extend([page[0]*0]*(-len(page)%6))
                cv2.imwrite(str(root/f"{i}.jpg"),np.vstack([np.hstack(page[j:j+6]) for j in range(0,len(page),6)]))
            return
    d = Detector(model)
    counts = {}
    with (root/"events.jsonl").open("w") as events,(root/"frames.csv").open("w",newline="") as stream:
        w = csv.writer(stream)
        w.writerow(["index","seconds","available","max_score","state"])
        for index,(i,ts,im) in enumerate(frames(path,NS,5)):
            row = d.process(im,i,ts,"moving")
            w.writerow([i,(ts-NS)/NS,row["available"],max((b["score"] for b in row["boxes"]),default=0),row["state"]])
            for change in row["changes"]:
                e = change["event"]
                counts[e["state"]] = counts.get(e["state"],0)+1
                (root/"evidence").mkdir(exist_ok=True)
                save_evidence(root/e["media_ref"],annotate(im,row))
                print(json.dumps(e),file=events)
    stats = dict(seconds=(ts-NS)/NS,samples=index+1,counts=counts)
    print(name,stats)
    (root/"summary.json").write_text(json.dumps(stats))


if __name__=="__main__":
    p = argparse.ArgumentParser()
    p.add_argument("name")
    p.add_argument("--model")
    inspect(**vars(p.parse_args()))

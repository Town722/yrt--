"""Lock thresholds on validation, then score all four exported CPU graphs."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import cv2
import numpy as np
from metrics import dataset,match,normalized,summarize,truth
from smoke import Detector

GROUPS = ["teacher","baseline","distill","distill-int8"]


def examples(rows,preds,cache,threshold):
    out = Path("logs/cases")
    out.mkdir(exist_ok=True)
    seen = set()
    with (out/"cases.csv").open("w",newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["case","file","frame_ns","predictions","ground_truth"])
        for r,p in zip(rows,preds):
            p = p[p[:,4]>=threshold]
            g = truth(r)
            _,m = match(p,g,[.5])
            hits = int((m>=0).sum())
            label = "fp" if not len(g) and len(p) else "fn" if len(g) and not len(p) and any(w*h<=.01 for _,_,w,h in r["boxes"]) else "tp" if hits and hits==len(p)==len(g) else None
            if not label or label in seen:
                continue
            seen.add(label)
            im = cache[r["i"]].copy()
            x,y,w,h = r["pad"]
            for a,color in [(g,(0,255,0)),(p,(0,128,255))]:
                for b in a:
                    u = np.round(b[:4]*[w,h,w,h]+[x,y,x,y]).astype(int)
                    cv2.rectangle(im,tuple(u[:2]),tuple(u[2:]),color,2)
            cv2.imwrite(str(out/(label+".jpg")),im)
            writer.writerow([label,r["path"],"N/A",json.dumps(p.tolist()),json.dumps(g.tolist())])
            if len(seen)==3:
                break


def evaluate(split,groups,budget):
    cache = np.load("data/cache320.npy",mmap_mode="r")
    lock = Path("logs/thresholds.json")
    frozen = hashlib.sha256(Path("data/frozen.jsonl").read_bytes()).hexdigest()
    if split=="test":
        thresholds = json.loads(lock.read_text())
        if thresholds["frozen"]!=frozen or thresholds["budget"]!=budget:
            raise ValueError("validation thresholds stale")
    else:
        thresholds = {"frozen":frozen,"budget":budget}
    rows = dataset(split)
    results = []
    for name in groups:
        detector = Detector(name)
        session = detector.session(320)
        if split=="test" and thresholds[name]["model"]!=detector.ids[320]:
            raise ValueError("model changed after validation")
        pred = []
        for i,r in enumerate(rows):
            x = np.ascontiguousarray(cache[r["i"]][:,:,::-1].transpose(2,0,1)[None],dtype=np.float32)/255
            y = session.run(None,{"images":x})[0][0]
            pred.append(normalized(y,r))
            if i%1000==0:
                print(split,name,i,flush=True)
        if split=="val":
            thresholds[name] = dict(model=detector.ids[320],threshold=summarize(rows,pred,fast=True,budget=budget)["threshold"])
        for policy,t in [("fixed",.25),("val_fp_budget",thresholds[name]["threshold"])]:
            row = dict(model=name,policy=policy,**summarize(rows,pred,t))
            print(row,flush=True)
            results.append(row)
        if name=="baseline" and split=="test":
            examples(rows,pred,cache,.25)
        with open(f"logs/{split}.csv","w",newline="") as f:
            writer = csv.DictWriter(f,fieldnames=results[0])
            writer.writeheader()
            writer.writerows(results)
    if split=="val":
        lock.write_text(json.dumps(thresholds,indent=2))


if __name__=="__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--split",choices=["val","test"],default="test")
    p.add_argument("--groups",nargs="+",default=GROUPS)
    p.add_argument("--budget",type=int,default=175)
    args = p.parse_args()
    if args.split=="test" and not Path("logs/thresholds.json").exists():
        evaluate("val",args.groups,args.budget)
    evaluate(**vars(args))

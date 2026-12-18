"""Run once after direct30; resume partial experiment arms with --resume."""
import argparse
import csv
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import sys
import time
import zipfile
import cv2
import numpy as np
from metrics import dataset,normalized,summarize
from smoke import Detector,decode,merge,preprocess,tiles
from scripts.pipeline import execute

LOG = Path("logs")
ARMS = ["control","multi","context","groups","hard"]


def dump(name,data):
    (LOG/name).write_text(json.dumps(data,indent=2))


def digest(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def fit(stage,epochs,batch,lr,patience=0):
    path = Path("runs")/stage
    args = ["train.py","--stage",stage,"--epochs",str(epochs),"--batch",str(batch),
            "--lr",str(lr),"--patience",str(patience)]
    if (path/"last.pt").exists():
        if len((path/"curve.csv").read_text().splitlines())==epochs+1:
            return
        args.append("--resume")
    execute(stage,args)


def arms():
    for stage in ARMS:
        fit(stage,2,24,.00012)


def validate_model(stage):
    import torch
    from train import load_model,build_batch
    torch.set_num_threads(2)
    rows = dataset("val")
    cache = np.load("data/cache320.npy",mmap_mode="r")
    model = load_model(stage).cuda().eval()
    preds = []
    with torch.no_grad():
        for i in range(0,len(rows),24):
            part = rows[i:i+24]
            y = model(build_batch(cache,part,"cuda")["img"])[0].cpu().numpy()
            preds.extend(normalized(p,r) for p,r in zip(y,part))
    return [dict(stage=stage,policy=policy,**summarize(rows,preds,budget=b))
            for policy,b in [("fixed",None),("budget",175)]]


def table(name,rows):
    with (LOG/name).open("w",newline="") as f:
        w = csv.DictWriter(f,fieldnames=rows[0])
        w.writeheader()
        w.writerows(rows)


def choose():
    results = []
    for stage in ["direct30",*ARMS]:
        results.extend(validate_model(stage))
        print(stage,results[-1],flush=True)
    table("arms.csv",results)
    best = max(results[1::2],key=lambda r:(r["recall"]+.5*r["small_recall"],r["ap50"]))
    dump("selection.json",best)
    print("selected",best,flush=True)
    for stage in sorted({"direct30",best["stage"]}):
        execute("export-"+stage,["export_models.py","--stage",stage])
    for n in (320,640):
        shutil.copyfile(f"models/{best['stage']}-{n}.onnx",f"models/candidate-{n}.onnx")


def teacher():
    fit("teacher11",10,12,.0006,3)
    results = validate_model("teacher11")
    table("teacher11.csv",results)
    student = json.loads((LOG/"selection.json").read_text())
    dump("teacher-gate.json",dict(advantage=all(results[1][k]>student[k] for k in ("recall","small_recall")),
                                  teacher=results[1],student=student))


def quantize():
    from export_models import Calib,graph_info,QuantFormat,QuantType,quantize_static,onnx
    bins = [[],[],[]]
    for r in dataset("train"):
        bins[0 if not r["boxes"] else 1 if any(w*h<=.01 for _,_,w,h in r["boxes"]) else 2].append(r)
    for n in (320,640):
        src = Path(f"models/candidate-{n}.onnx")
        conv = [node.name for node in onnx.load(src).graph.node if node.op_type=="Conv"]
        for name,num,exclude in [("q48",48,[]),("q192",192,[]),("mixed",192,conv[:1]+conv[-6:])]:
            chosen = [r for group in zip(*bins) for r in group][:num]
            assert len(chosen)==num
            out = Path(f"models/{name}-{n}.onnx")
            quantize_static(str(src),str(out),Calib(n,chosen),quant_format=QuantFormat.QDQ,
                            activation_type=QuantType.QUInt8,weight_type=QuantType.QInt8,
                            per_channel=True,op_types_to_quantize=["Conv"],nodes_to_exclude=exclude)
            dump(f"{name}-{n}.json",dict(**graph_info(out),exclude=exclude,calibration=[r["id"] for r in chosen]))


def predict(name,split,rows):
    det = Detector("candidate" if name in ("640","tiles") else name,threads=1)
    cache = np.load("data/cache320.npy",mmap_mode="r")
    z = zipfile.ZipFile("data/raw/dfire/dfire.zip")
    preds = []
    for r in rows:
        if name not in ("640","tiles"):
            x = np.ascontiguousarray(cache[r["i"]][:,:,::-1].transpose(2,0,1)[None],dtype=np.float32)/255
            preds.append(normalized(det.session(320).run(None,{"images":x})[0][0],r))
            continue
        raw = z.read(r["path"])
        im = cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
        h,w = im.shape[:2]
        n = 640 if name=="640" else 320
        boxes = []
        for roi in [None]+(tiles(w,h) if name=="tiles" else []):
            x,meta = preprocess(im,n,roi)
            boxes.extend(decode(det.session(n).run(None,{"images":x})[0][0],meta,.001))
        if name=="tiles":
            boxes = merge(boxes)
        preds.append(np.array([[*b["xyxy"],b["score"]] for b in boxes]).reshape(-1,5)/[w,h,w,h,1])
    z.close()
    return preds,det.ids


def score(name,split):
    rows = dataset(split)
    preds,ids = predict(name,split,rows)
    frozen = digest("data/frozen.jsonl")
    key = f"{name}-lock.json"
    if split=="val":
        threshold = summarize(rows,preds,budget=175,fast=True)["threshold"]
        dump(key,dict(threshold=threshold,hashes=ids,frozen=frozen))
    else:
        lock = json.loads((LOG/key).read_text())
        assert frozen==lock["frozen"] and {str(n):v for n,v in ids.items()}==lock["hashes"]
        threshold = lock["threshold"]
    results = []
    for policy,t in [("fixed",.25),("budget",threshold)]:
        stats = summarize(rows,preds,t)
        results.append(dict(model=name,policy=policy,hits=round(stats["small_recall"]*stats["small"]),**stats))
    table(f"{split}-{name}.csv",results)
    if split=="test" and name=="candidate":
        from evaluate import examples
        examples(rows,preds,np.load("data/cache320.npy",mmap_mode="r"),.25)
    print(split,results,flush=True)
    return results


def evaluate():
    models = ["640","tiles","baseline","direct30","candidate","q48","q192","mixed"]
    with ThreadPoolExecutor(6) as pool:
        for split in ("val","test"):
            res = [v for result in pool.map(lambda name:score(name,split),models) for v in result]
            table(f"final-{split}.csv",res)
            if split=="val":
                quant = max((r for r in res if r["policy"]=="budget" and r["model"] in models[-3:]),
                            key=lambda r:r["recall"]+.5*r["small_recall"])
                dump("quant-choice.json",quant)


if __name__=="__main__":
    p = argparse.ArgumentParser()
    p.add_argument("steps",nargs="+",choices=["arms","choose","teacher","quantize","evaluate"])
    for k in p.parse_args().steps:
        globals()[k]()

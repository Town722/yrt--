"""Produce reproducibility and performance evidence, not model predictions."""
from collections import Counter
import csv
import hashlib
from importlib import metadata
import json
from pathlib import Path
import platform
import re
import subprocess
import sys

import cv2
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
import onnxruntime as ort
import psutil


def sha(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def inventory():
    dest = Path("logs")
    with (dest/"checkpoints.csv").open("w",newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["path","bytes","sha256"])
        for p in sorted([*Path("runs").glob("*/*.pt"),*Path("models").glob("*.onnx")]):
            writer.writerow([p.resolve(),p.stat().st_size,sha(p)])
    with (dest/"dependencies.csv").open("w",encoding="utf8",newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["name","version","license","location_bytes"])
        for d in metadata.distributions():
            m = d.metadata
            lic = m.get("License-Expression") or m.get("License") or "/".join(s for s in m.get_all("Classifier",[]) if s.startswith("License"))
            size = sum((item.size or 0) for item in d.files or [])
            writer.writerow([m["Name"],m["Version"],(lic or "verify upstream").splitlines()[0][:120],size])
    system = dict(python=sys.version,platform=platform.platform(),cpu=platform.processor(),cores=psutil.cpu_count(),
                  memory=psutil.virtual_memory().total,ort=ort.__version__,opencv=cv2.__version__)
    for key,cmd in (("git",["git","--version"]),("gpu",["nvidia-smi","--query-gpu=name,driver_version,memory.total","--format=csv"])):
        try:
            system[key] = subprocess.check_output(cmd,text=True).strip()
        except (OSError,subprocess.CalledProcessError):
            system[key] = None
    (dest/"system.json").write_text(json.dumps(system,indent=2))
    with Path("data/frozen.jsonl").open() as f:
        split = {}
        composition = {}
        for r in map(json.loads,f):
            for key in [r["sha"],r["component"],*r["groups"]]:
                assert split.setdefault(key,r["split"])==r["split"]
            source = re.sub(r"\d+$","",Path(r["path"]).stem) if r["source"]=="dfire" else r["source"]
            counts = composition.setdefault((source,r["split"]),Counter())
            counts["positive" if r["boxes"] else "negative"]+=1
            counts["boxes"]+=len(r["boxes"])
            counts["small"]+=sum(w*h<=.01 for _,_,w,h in r["boxes"])
    with (dest/"sources.csv").open("w",newline="") as f:
        w = csv.writer(f)
        w.writerow(["source","split","positive","negative","boxes","small"])
        for key,c in sorted(composition.items()):
            w.writerow([*key,c["positive"],c["negative"],c["boxes"],c["small"]])
    print("Frozen components and SHA256 disjoint:",len(split))
    fig,axes = plt.subplots(1,3,figsize=(12,3.6),layout="constrained")
    for stage in ("baseline","teacher","distill","tiny"):
        with open(f"runs/{stage}/curve.csv") as f:
            rows = list(csv.DictReader(f))
        for ax,key in zip(axes,["total","ap50","kd"]):
            ax.plot([int(r["epoch"]) for r in rows],[float(r[key]) for r in rows],marker=".",label=stage)
            ax.set_title({"total":"Training loss","ap50":"Validation AP50","kd":"Foreground MSE"}[key])
            ax.set_xlabel("Epoch")
    axes[0].legend()
    fig.savefig(dest/"curves.png",dpi=140)
    for name in ("moving","stopped"):
        root = Path("runs")/name
        c = cv2.VideoCapture(str(root/"demo.mp4"))
        count = 0
        while c.read()[0]:
            count+=1
        c.release()
        detections = [json.loads(s) for s in (root/"detections.jsonl").read_text().splitlines()]
        assert len(detections)==count>0
        events = [json.loads(s) for s in (root/"events.jsonl").read_text().splitlines()]
        assert events==[ch["event"] for d in detections for ch in d["changes"]]
        assert all((root/r["media_ref"]).exists() for r in events)
        print(name,count,len(events),Counter((s["size"],bool(s["roi"])) for d in detections for s in d["stages"]))
    for n in (320,640):
        opts = ort.SessionOptions()
        opts.intra_op_num_threads=2
        opts.enable_profiling=True
        opts.profile_file_prefix="runs/profile"
        sess = ort.InferenceSession(f"models/distill-{n}-int8.onnx",opts,providers=["CPUExecutionProvider"])
        sess.run(None,{"images":np.zeros((1,3,n,n),np.float32)})
        profile = Path(sess.end_profiling())
        counts = Counter(r["args"]["op_name"] for r in json.loads(profile.read_text()) if r["cat"]=="Node")
        (dest/f"ort-ops-{n}.json").write_text(json.dumps(counts,indent=2))
        print(n,counts)


if __name__=="__main__":
    inventory()

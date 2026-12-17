"""Paired, fixed-threshold size ablation. Original files only; not a video metric."""
import csv
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys
import zipfile

import cv2
import numpy as np

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from smoke import Detector,preprocess
from metrics import dataset,normalized,summarize


def run():
    cv2.setNumThreads(1)
    rows = dataset("test")
    session = Detector().session(640)
    pred = []
    with zipfile.ZipFile("data/raw/dfire/dfire.zip") as z, ThreadPoolExecutor(1) as pool:
        def prep(r):
            raw = z.read(r["path"]) if r["source"]=="dfire" else Path(r["path"]).read_bytes()
            im = cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
            return preprocess(im,640)
        pending = pool.submit(prep,rows[0])
        for i,r in enumerate(rows):
            x,meta = pending.result()
            if i+1<len(rows):
                pending = pool.submit(prep,rows[i+1])
            y = session.run(None,{"images":x})[0][0]
            pred.append(normalized(y,dict(pad=meta[4:])))
            if i%500==0:
                print(i,flush=True)
    result = summarize(rows,pred,.25)
    print(result)
    with open("logs/test-baseline-640.csv","w",newline="") as f:
        w = csv.DictWriter(f,fieldnames=result)
        w.writeheader()
        w.writerow(result)


if __name__=="__main__":
    run()

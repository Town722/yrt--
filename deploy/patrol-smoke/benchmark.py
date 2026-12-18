import argparse
import csv
import json
from pathlib import Path
import platform
import subprocess
import sys
import time
import cv2
import numpy as np
from environment import ort
import psutil
from smoke import Detector


def bench(args):
    cv2.setNumThreads(1)
    detector = Detector(args.model,args.threads,scan=args.scan)
    if args.size!=320:
        detector.sessions.clear()
    detector.session(args.size)
    cap = cv2.VideoCapture(args.input)
    images = []
    while len(images)<args.frames:
        ok,im = cap.read()
        if not ok:
            break
        images.append(im)
    cap.release()
    if not images:
        raise ValueError(args.input)
    def step(i):
        im = images[i%len(images)]
        if not args.full:
            return detector.detect(im,args.size)[1]
        row = detector.process(im,i,1+round(i*1e9/24),args.full)
        return dict(total=row["elapsed_ms"],infer=sum(s["ms"]["infer"] for s in row["stages"]),
                    calls=len(row["stages"]))
    for i in range(15):
        step(i)
    proc = psutil.Process()
    peak = 0
    times = []
    begin = time.perf_counter()
    for i in range(args.frames):
        times.append(step(i+15))
        info = proc.memory_info()
        peak = max(peak,getattr(info,"peak_wset",info.rss))
    duration = time.perf_counter()-begin
    if platform.system()!="Windows":
        import resource
        peak = max(peak,resource.getrusage(resource.RUSAGE_SELF).ru_maxrss*(1 if sys.platform=="darwin" else 1024))
    result = dict(platform=platform.platform(),cpu=platform.processor(),ort=ort.__version__,model=args.model,
                  size=args.size,threads=args.threads,frames=args.frames,batch=1,drop_rate=0,
                  fps=args.frames/duration,peak_rss_bytes=peak)
    for key in times[0]:
        for q in (50,95,99):
            result[f"{key}_p{q}"] = float(np.percentile([r[key] for r in times],q))
    result.update(mode=args.full or "model",scan=args.scan,calls=sum(t.get("calls",1) for t in times))
    with open(f"logs/latency-{args.model}-{args.size}-{args.threads}-{result['mode']}-{args.scan}.csv","w",newline="") as f:
        writer = csv.DictWriter(f,fieldnames=times[0])
        writer.writeheader()
        writer.writerows(times)
    print(json.dumps(result))


if __name__=="__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--device",choices=["cpu"],default="cpu")
    ap.add_argument("--model",default="baseline")
    ap.add_argument("--input",default="samples/demo.mp4")
    ap.add_argument("--frames",type=int,default=200)
    ap.add_argument("--threads",type=int)
    ap.add_argument("--size",type=int)
    ap.add_argument("--full",choices=["moving","stopped"])
    ap.add_argument("--scan",choices=["off","low","high"],default="off")
    a = ap.parse_args()
    Path("logs").mkdir(exist_ok=True)
    if a.threads and a.size:
        bench(a)
    else:
        with open(f"logs/benchmark-{a.model}-{a.full or 'model'}-{a.scan}.csv","w",newline="") as f:
            writer = None
            for n in ([320] if a.full else [320,640]):
                for t in (1,2):
                    cmd = [sys.executable,*sys.argv,"--threads",str(t),"--size",str(n)]
                    result = json.loads(subprocess.check_output(cmd,text=True))
                    if not writer:
                        writer = csv.DictWriter(f,fieldnames=result)
                        writer.writeheader()
                    writer.writerow(result)
                    f.flush()
                    print(result,flush=True)

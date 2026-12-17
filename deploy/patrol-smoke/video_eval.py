"""Human event labels are joined only *after* independent video replay."""
import argparse
import csv
import json
from pathlib import Path
from demo import replay,NS


def evaluate(model,mode):
    root = Path("runs")/f"video-{model}-{mode}"
    results = []
    with open("configs/video_events.csv") as f:
        annotations = list(csv.DictReader(f))
    for r in annotations:
        p = next(Path("data/raw/videos/firesense").rglob(r["file"]))
        out = root/p.stem
        info = replay(p,out,mode,model,rate=5,video=False)
        det = [json.loads(s) for s in (out/"detections.jsonl").read_text().splitlines()]
        events = [json.loads(s) for s in (out/"events.jsonl").read_text().splitlines()]
        first = next(((d["sampled_at_ns"]-NS)/NS for d in det if any(not b["weak"] for b in d["boxes"])),None)
        alarm = [(e["sampled_at_ns"]-NS)/NS for e in events if e["state"]=="suspected"]
        positive = r["visible_from_s"]!=""
        results.append(dict(**r,seconds=info["duration_observed_s"],first=first,alarm=alarm[0] if alarm else None,
                            latency=alarm[0]-float(r["visible_from_s"]) if positive and alarm else None,
                            detector_to_alarm=alarm[0]-first if first is not None and alarm else None,
                            detected=int(positive and bool(alarm)),duplicate=max(0,len(alarm)-1) if positive else 0,
                            false_alarms=0 if positive else len(alarm)))
        print(results[-1],flush=True)
    with (root/"metrics.csv").open("w",newline="") as f:
        w = csv.DictWriter(f,fieldnames=results[0])
        w.writeheader()
        w.writerows(results)
    neg = sum(r["seconds"] for r in results if r["visible_from_s"]=="")
    fp = sum(r["false_alarms"] for r in results)
    n = sum(r["visible_from_s"]!="" for r in results)
    summary = dict(negative_seconds=neg,fp=fp,fp_per_hour=3600*fp/neg if neg else None,events=n,
                   recall=sum(r["detected"] for r in results)/n if n else None,duplicates=sum(r["duplicate"] for r in results))
    (root/"metrics.json").write_text(json.dumps(summary,indent=2))
    print(summary)


if __name__=="__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--model",default="baseline")
    ap.add_argument("--mode",default="moving")
    evaluate(**vars(ap.parse_args()))

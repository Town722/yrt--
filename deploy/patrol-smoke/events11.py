"""One human window per clip. No tuning or matching based on model scores."""
import argparse
import csv
import json
from pathlib import Path
from collections import Counter
from demo import replay,NS


def metrics(out,annotation):
    stream = [json.loads(s) for s in (out/"events.jsonl").read_text().splitlines()]
    summary = json.loads((out/"summary.json").read_text())
    duration = summary["duration_observed_s"]
    end = min(duration,float(annotation.get("end_s") or duration))
    start = annotation["visible_from_s"]
    positive = start!=""
    first = float(start or 0)
    at = lambda e:(e["sampled_at_ns"]-NS)/NS
    within = [e for e in stream if first<=at(e)<=end]
    counts = Counter(e["state"] for e in within)
    keys = [e for e in within if e["state"]=="suspected"]
    matched = keys[0] if positive and keys else None
    up = next((at(e)-first for e in within if matched and e["state"]=="escalate"
               and e["event_id"]==matched["event_id"]),None)
    traces = [json.loads(s) for s in (out/"detections.jsonl").read_text().splitlines()]
    return dict(file=annotation["file"],scene=annotation["scene"],positive=int(positive),
                start=first,end=end,ignored_tail=duration-end,observations=len(traces),
                unavailable=sum(not t["available"] for t in traces),
                sweeps=sum(len(t["stages"])==5 for t in traces),
                stages=sum(len(t["stages"]) for t in traces),
                first_delay=at(matched)-first if matched else None,escalation_delay=up,
                missed=int(positive and not matched),duplicate=max(0,len(keys)-1) if positive else 0,
                fp=0 if positive else len(keys),false_escalation=0 if positive else counts["escalate"],
                **{s:counts[s] for s in ("suspected","review","escalate","cleared")})


def run(model,scan,split):
    root = Path(f"runs/events-{model}-{scan}-{split}")
    with open(f"configs/{split}.csv") as f:
        labels = list(csv.DictReader(f))
    rows = []
    for label in labels:
        path = next(Path("data/raw/videos/firesense").rglob(label["file"]))
        out = root/path.stem
        replay(path,out,"moving",model,rate=5,video=False,scan=scan)
        rows.append(metrics(out,label))
    with (root/"metrics.csv").open("w",newline="") as f:
        w = csv.DictWriter(f,fieldnames=rows[0])
        w.writeheader()
        w.writerows(rows)
    totals = {k:sum(r[k] for r in rows) for k in ("positive","missed","duplicate","fp","false_escalation",
              "suspected","review","escalate","cleared","observations","unavailable","sweeps","stages")}
    hours = sum(r["end"]-r["start"] for r in rows if not r["positive"])/3600
    totals.update(negative_hours=hours,fp_per_hour=totals["fp"]/hours if hours else None)
    print(root,totals,flush=True)
    (root/"metrics.json").write_text(json.dumps(totals,indent=2))


if __name__=="__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--model",default="candidate")
    p.add_argument("--scan",default="off",choices=["off","low","high"])
    p.add_argument("--split",default="video_events",choices=["video_events","blind"])
    run(**vars(p.parse_args()))

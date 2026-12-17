import argparse
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
import csv
import hashlib
import json
from pathlib import Path
import random
import re
import threading
import xml.etree.ElementTree as ET
import zipfile

import cv2
import numpy as np
import yaml


def check_box(b):
    x, y, w, h = b
    if not (0 < w <= 1 and 0 < h <= 1 and w/2-1e-6 <= x <= 1-w/2+1e-6 and h/2-1e-6 <= y <= 1-h/2+1e-6):
        raise ValueError("out-of-bounds")
    return b


def yolo(text):
    boxes = []
    for s in text.splitlines():
        if not s.strip():
            continue
        c, *coords = s.split()
        b = check_box(list(map(float, coords)))
        if c == "0":
            boxes.append(b)
        elif c != "1":
            raise ValueError("unknown-class")
    if text.strip() and not boxes:
        raise ValueError("fire-only")
    return boxes


def voc(text, w, h):
    xml = ET.fromstring(text)
    if (w, h) != tuple(int(xml.findtext("size/"+k)) for k in ("width","height")):
        raise ValueError("size-mismatch")
    boxes = []
    for obj in xml.findall("object"):
        if obj.findtext("name","").strip().lower() != "smoke":
            raise ValueError("unknown-class")
        x, y, a, b = [float(obj.findtext("bndbox/"+k)) for k in ("xmin","ymin","xmax","ymax")]
        boxes.append(check_box([(x+a)/(2*w),(y+b)/(2*h),(a-x)/w,(b-y)/h]))
    if not boxes:
        raise ValueError("unlabelled")
    return boxes


def letterbox(im, n):
    h,w = im.shape[:2]
    scale = n/max(w,h)
    a,b = max(1,round(w*scale)),max(1,round(h*scale))
    x,y = (n-a)//2,(n-b)//2
    out = np.full((n,n,3),114,np.uint8)
    out[y:y+b,x:x+a] = cv2.resize(im,(a,b))
    return out,(x,y,a,b)


def phash(im):
    d = cv2.dct(cv2.resize(cv2.cvtColor(im,cv2.COLOR_BGR2GRAY),(32,32)).astype("float32"))[:8,:8]
    return int.from_bytes(np.packbits(d > np.median(d)).tobytes(),"big")


def dedup(rows, limit=5):
    """Connected components; one of k+1 bands must match if Hamming <= k."""
    parent = list(range(len(rows)))
    def root(i):
        while i != parent[i]:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i
    bands = defaultdict(list)
    seen = {}
    for i,r in enumerate(rows):
        for k in ["sha:"+r["sha"], *r["groups"]]:
            parent[root(i)] = root(seen.setdefault(k,i))
        h = r["phash"]
        for j in range(limit+1):
            lo,hi = 64*j//(limit+1),64*(j+1)//(limit+1)
            bucket = bands[j,(h>>lo)&((1<<(hi-lo))-1)]
            for t in bucket:
                if (h ^ rows[t]["phash"]).bit_count() <= limit:
                    parent[root(i)] = root(t)
            bucket.append(i)
    priority = {"train":0,"val":1,"test":2}
    choice = {}
    for i,r in enumerate(rows):
        key = root(i)
        r["component"] = rows[key]["id"]
        if key not in choice or (r["source"]=="dfire",priority[r["split"]]) > choice[key][0]:
            choice[key] = ((r["source"]=="dfire",priority[r["split"]]),r["split"])
    kept,bad = [],[]
    for i,r in enumerate(rows):
        split = choice[root(i)][1]
        if r["source"] == "wildfire":
            r["split"] = split
        if split != r["split"]:
            bad.append((r["id"],"cross-split:"+r["component"]))
        else:
            kept.append(r)
    return kept,bad


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--config",default="configs/smoke.yaml")
    args = ap.parse_args()
    cfg = yaml.safe_load(Path(args.config).read_text())
    cv2.setNumThreads(1)
    dest = Path("data")
    dest.mkdir(exist_ok=True)
    log = Path("logs")
    log.mkdir(exist_ok=True)
    jobs = []
    with open(cfg["overrides"],encoding="utf8") as f:
        overrides = {r["id"]:r for r in csv.DictReader(f)}
    archive = zipfile.ZipFile(cfg["dfire"])
    lock = threading.Lock()
    assert yaml.safe_load(archive.read("data.yaml"))["names"] == ["smoke","fire"]
    for name in sorted(archive.namelist()):
        if "/images/" in name and name.lower().endswith((".jpg",".png",".jpeg")):
            jobs.append(("dfire",name,name.split("/")[1],[]))
    wf = Path(cfg["wildfire"])
    photos = {p.stem:p for p in wf.rglob("*") if p.suffix.lower() in (".png",".jpg",".jpeg")}
    xmls = {p.stem:p for p in wf.rglob("*.xml")}
    for stem in sorted(set(photos)|set(xmls)):
        camera = re.search(r"[a-z0-9]+-[nesw]-mobo-[a-z]",stem.lower())
        event = stem.split("_")[0]
        groups = ["event:"+event] + (["camera:"+camera[0]] if camera else [])
        s = random.Random(str(cfg["seed"])+event).random()
        jobs.append(("wildfire",str(photos.get(stem,wf/(stem+".jpg"))),"train" if s<.70 else "val" if s<.85 else "test",groups))
    if not jobs:
        raise ValueError("no images")
    mm = np.lib.format.open_memmap(dest/"cache320.npy","w+",np.uint8,(len(jobs),320,320,3))
    def parse(pair):
        i,(source,path,split,groups) = pair
        stem = Path(path).stem
        uid = source+"_"+stem
        override = overrides.get(uid,{})
        if override.get("group"):
            groups.append("manual:"+override["group"])
        if override.get("exclude"):
            return (uid,override["exclude"])
        try:
            if source == "dfire":
                label = str(Path(path.replace("/images/","/labels/")).with_suffix(".txt").as_posix())
                with lock:
                    boxes = yolo(archive.read(label).decode("utf8"))
                    raw = archive.read(path)
            else:
                raw = Path(path).read_bytes()
            im = cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
            if im is None:
                raise ValueError("bad-image")
            h,w = im.shape[:2]
            if source == "wildfire":
                boxes = voc(xmls[stem].read_bytes(),w,h)
            if len(set(map(tuple,boxes))) != len(boxes):
                raise ValueError("duplicate-box")
            cached,(x,y,a,b) = letterbox(im,320)
            mm[i] = cached
            return dict(id=uid,source=source,path=path,split=split,groups=groups,sha=hashlib.sha256(raw).hexdigest(),
                        phash=phash(im),w=w,h=h,boxes=boxes,i=i,pad=[x,y,a,b])
        except (ValueError,KeyError,OSError,TypeError,cv2.error,ET.ParseError) as exc:
            return (uid,str(exc))
    with ThreadPoolExecutor(6) as pool:
        parsed = list(pool.map(parse,enumerate(jobs)))
    archive.close()
    mm.flush()
    rows,errors = dedup([r for r in parsed if isinstance(r,dict)],cfg["max_hamming"])
    errors.extend(r for r in parsed if isinstance(r,tuple))
    with (log/"quarantine.csv").open("w",newline="",encoding="utf8") as f:
        csv.writer(f).writerows([["id","reason"],*errors])
    stats = defaultdict(Counter)
    rng = random.Random(cfg["seed"])
    rng.shuffle(rows)
    for r in rows:
        c = stats[r["source"]+"_"+r["split"]]
        c["images"] += 1
        c["positive" if r["boxes"] else "negative"] += 1
        for _,_,w,h in r["boxes"]:
            c["boxes"] += 1
            c["small"] += int(w*h <= cfg["small_area"])
            c["min_side_lt_3px_320"] += int(min(w*r["pad"][2],h*r["pad"][3]) < 3)
    with (dest/"frozen.jsonl").open("w",encoding="utf8",newline="\n") as f:
        for r in rows:
            print(json.dumps(r,separators=(",",":")),file=f)
    summary = dict(seed=cfg["seed"],raw=len(jobs),excluded=len(errors),counts=stats,
                   sha256=hashlib.sha256((dest/"frozen.jsonl").read_bytes()).hexdigest())
    print(json.dumps(summary,indent=2))
    (log/"dataset.json").write_text(json.dumps(summary,indent=2))
    for part in ("train","val"):
        tiles = []
        for r in [r for r in rows if r["split"]==part][:16]:
            t = mm[r["i"]].copy()
            x,y,a,b = r["pad"]
            for cx,cy,w,h in r["boxes"]:
                cv2.rectangle(t,(int(x+a*(cx-w/2)),int(y+b*(cy-h/2))),(int(x+a*(cx+w/2)),int(y+b*(cy+h/2))),(0,220,255),1)
            cv2.putText(t,r["id"],(4,18),0,.45,(40,230,255),1)
            tiles.append(t)
        if len(tiles)==16:
            cv2.imwrite(str(log/(part+".jpg")),np.vstack([np.hstack(tiles[i:i+4]) for i in range(0,16,4)]))


if __name__=="__main__":
    main()

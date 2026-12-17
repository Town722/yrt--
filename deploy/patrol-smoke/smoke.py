"""Offline-only BGR frame API. No hardware or network dependencies."""
from dataclasses import dataclass
from pathlib import Path
import hashlib
import math
import secrets
import time
import cv2
import numpy as np
import onnxruntime as ort

STATES = ("suspected","review","escalate","cleared")
MODES = ("moving","stopped","unknown")
NS = 1_000_000_000


def check_event(r):
    if not 1<=len(r["device_id"].encode("ascii"))<=16:
        raise ValueError("device_id")
    for k,low,high in (("event_id",1,2**64-1),("version",1,65535),("confidence_pct",0,100),("sampled_at_ns",1,2**64-1)):
        if type(r[k]) is not int or not low<=r[k]<=high:
            raise ValueError(k)
    if r["state"] not in STATES or r["location_valid"] is not False or len(r["media_ref"].encode())>120:
        raise ValueError("invalid offline event")
    if set(r)!={"device_id","event_id","version","state","sampled_at_ns","location_valid","confidence_pct","media_ref"}:
        raise ValueError("invalid offline fields")


class Book:
    def __init__(self):
        self.records = {}

    def accept(self,r):
        check_event(r)
        key = r["device_id"],r["event_id"]
        old = self.records.get(key)
        if old and (old["version"]>=r["version"] or STATES.index(old["state"])>=STATES.index(r["state"])
                    or r["sampled_at_ns"]<=old["sampled_at_ns"]):
            return False
        self.records[key] = r.copy()
        return True


def iou(a,b):
    inter = max(0,min(a[2],b[2])-max(a[0],b[0]))*max(0,min(a[3],b[3])-max(a[1],b[1]))
    area = lambda x:(x[2]-x[0])*(x[3]-x[1])
    return inter/max(1e-9,area(a)+area(b)-inter)


def affinity(a,b,moving):
    d = math.hypot(a[0]+a[2]-b[0]-b[2],a[1]+a[3]-b[1])/2
    span = max(a[2]-a[0],b[2]-b[0],a[3]-a[1],b[3]-b[1])
    return max(iou(a,b),1-d/(span*.55+(.09 if moving else .025)))


@dataclass
class Track:
    box:list
    score:float
    first:int
    last:int
    hits:int=1
    eid:int=0
    version:int=0
    missing:int=0
    state:str="candidate"


class Tracker:
    def __init__(self,device="sim01",enter=.6,review=2.,escalate=5.,exit_s=3.,gap=1.,cooldown=1.):
        if not 1<=len(device.encode("ascii"))<=16 or not 0<enter<review<escalate or min(exit_s,gap,cooldown)<=0:
            raise ValueError("invalid tracker settings")
        self.device = device
        self.durations = [round(t*NS) for t in (enter,review,escalate)]
        self.exit,self.gap,self.cooldown = [round(t*NS) for t in (exit_s,gap,cooldown)]
        self.tracks = []
        self.recent = []
        self.prev = 0
        self.book = Book()
        self.next_id = secrets.randbits(61)+1

    def update(self,ts,boxes,shape,mode,valid=True):
        if type(ts) is not int or ts<=self.prev or mode not in MODES:
            raise ValueError("strictly increasing positive ns and valid mode required")
        interrupted = self.prev and ts-self.prev>self.gap
        self.prev = ts
        changes = []
        def emit(tr,state,reason):
            if not tr.eid:
                tr.eid = self.next_id
                self.next_id += 1
            tr.version += 1
            tr.state = state
            record = dict(device_id=self.device,event_id=tr.eid,version=tr.version,state=state,
                          sampled_at_ns=ts,location_valid=False,confidence_pct=round(100*tr.score),
                          media_ref=f"evidence/{tr.eid}-{tr.version}.jpg")
            if self.book.accept(record):
                changes.append(dict(event=record,reason=reason,normalized_box=tr.box))
        if not valid or interrupted:
            self.tracks = [t for t in self.tracks if t.eid]
            for t in self.tracks:
                t.missing = t.hits = 0
                t.first = ts
            if not valid:
                return changes
        self.recent = [(b,end) for b,end in self.recent if end>ts]
        h,w = shape[:2]
        pending = self.tracks.copy()
        for det in sorted(boxes,key=lambda d:-d["score"]):
            b = [v/s for v,s in zip(det["xyxy"],[w,h,w,h])]
            pairs = [(affinity(b,t.box,mode!="stopped"),i) for i,t in enumerate(pending)]
            quality,i = max(pairs,default=(0,-1))
            if quality<.15:
                if any(affinity(b,a,False)>.2 for a,_ in self.recent):
                    continue
                if det.get("weak"):
                    continue
                t = Track(b,det["score"],ts,ts)
                self.tracks.append(t)
                continue
            t = pending.pop(i)
            if ts-t.last>self.gap or not t.hits:
                t.first,t.hits = ts,0
            t.box,t.last,t.score,t.missing = b,ts,det["score"],0
            t.hits += 1
            if not det.get("weak") and t.hits>=3 and t.version<3 and ts-t.first>=self.durations[t.version]:
                emit(t,STATES[t.version],"persistent_visual_evidence")
        for t in pending:
            if not t.eid:
                if ts-t.last>self.gap:
                    self.tracks.remove(t)
                continue
            if not t.missing:
                t.missing = ts
            if ts-t.missing>=self.exit:
                t.score = 0.
                emit(t,"cleared","continuous_clear_observations")
                self.recent.append((t.box,ts+self.cooldown))
                self.tracks.remove(t)
        return changes


def expand(box,w,h):
    x,y,a,b = box
    cx,cy = (x+a)/2,(y+b)/2
    half = max(96,1.5*(a-x),1.5*(b-y))
    return max(0,int(cx-half)),max(0,int(cy-half)),min(w,math.ceil(cx+half)),min(h,math.ceil(cy+half))


def preprocess(im,n,roi=None):
    h,w = im.shape[:2]
    l,t,r,b = roi or (0,0,w,h)
    l,t,r,b = max(0,l),max(0,t),min(w,r),min(h,b)
    if l>=r or t>=b:
        raise ValueError("empty ROI")
    s = n/max(r-l,b-t)
    a,c = max(1,round((r-l)*s)),max(1,round((b-t)*s))
    x,y = (n-a)//2,(n-c)//2
    img = np.full((n,n,3),114,np.uint8)
    img[y:y+c,x:x+a] = cv2.resize(im[t:b,l:r],(a,c))
    tensor = np.ascontiguousarray(img[:,:,::-1].transpose(2,0,1)[None],dtype=np.float32)/255
    return tensor,(l,t,r,b,x,y,a,c)


def decode(pred,meta,threshold):
    l,t,r,b,x,y,a,c = meta
    p = pred[(pred[:,4]>=threshold)&(pred[:,5]==0)&np.isfinite(pred).all(1)]
    xy = np.clip((p[:,:4]-[x,y,x,y])/[a,c,a,c],0,1)*[r-l,b-t,r-l,b-t]+[l,t,l,t]
    return [dict(xyxy=u.tolist(),score=float(min(v[4],1.))) for u,v in zip(xy,p) if u[2]>u[0] and u[3]>u[1]]


class Detector:
    def __init__(self,model="baseline",threads=2,threshold=.25,root="models",period=1.,**tracking):
        self.sessions = {}
        self.ids = {}
        self.root = Path(root)
        self.model,self.threads,self.threshold = model,threads,threshold
        self.tracker = Tracker(**tracking)
        self.last_full = 0
        self.period = int(period*NS)
        if not 0<threshold<=1 or threads<1 or self.period<=0:
            raise ValueError("threshold, period or threads")
        self.session(320)

    def session(self,n):
        if n not in self.sessions:
            key = self.model.removesuffix("-int8")
            p = self.root/f"{key}-{n}{'-int8' if key!=self.model else ''}.onnx"
            if not p.is_file():
                raise FileNotFoundError(p)
            self.ids[n] = hashlib.sha256(p.read_bytes()).hexdigest()
            opt = ort.SessionOptions()
            opt.intra_op_num_threads = self.threads
            opt.inter_op_num_threads = 1
            self.sessions[n] = ort.InferenceSession(str(p),opt,providers=["CPUExecutionProvider"])
        return self.sessions[n]

    def detect(self,im,n,roi=None):
        sess = self.session(n)
        a = time.perf_counter()
        x,meta = preprocess(im,n,roi)
        b = time.perf_counter()
        output = sess.run(None,{"images":x})[0][0]
        c = time.perf_counter()
        boxes = decode(output,meta,self.threshold*.65)
        for d in boxes:
            d.update(weak=d["score"]<self.threshold,size=n,roi=roi)
        end = time.perf_counter()
        return boxes,dict(pre=(b-a)*1000,infer=(c-b)*1000,post=(end-c)*1000,total=(end-a)*1000)

    def process(self,bgr,frame_no,sampled_at_ns,mode="unknown",*,occluded=False,thermal=None):
        start = time.perf_counter()
        if type(frame_no) is not int or frame_no<0 or mode not in MODES:
            raise ValueError("frame or mode")
        valid = (not occluded and isinstance(bgr,np.ndarray) and bgr.ndim==3 and bgr.shape[2]==3
                 and bgr.dtype==np.uint8 and bgr.size>0 and np.std(bgr[::12,::12])>1.)
        stages,boxes = [],[]
        def scan(n,roi=None):
            det,ms = self.detect(bgr,n,roi)
            stages.append(dict(size=n,roi=roi,ms=ms))
            boxes.extend(det)
        if valid:
            scan(320)
            if mode=="stopped":
                h,w = bgr.shape[:2]
                if not self.last_full or sampled_at_ns-self.last_full>=self.period:
                    scan(640)
                    self.last_full = sampled_at_ns
                else:
                    regions = [d["xyxy"] for d in boxes]
                    regions += [[u*v for u,v in zip(t.box,[w,h,w,h])] for t in self.tracker.tracks]
                    unique = []
                    for b in regions:
                        roi = expand(b,w,h)
                        if not any(iou(roi,r)>.7 for r in unique):
                            unique.append(roi)
                            scan(640,roi)
                        if len(unique)>=2:
                            break
            else:
                self.last_full = 0
        merged = []
        for d in sorted(boxes,key=lambda d:-d["score"]):
            if not any(iou(d["xyxy"],e["xyxy"])>.45 for e in merged):
                merged.append(d)
        interrupted = self.tracker.prev and sampled_at_ns-self.tracker.prev>self.tracker.gap
        changes = self.tracker.update(sampled_at_ns,merged,bgr.shape if valid else (),mode,valid)
        active = [dict(event_id=t.eid,state=t.state) for t in self.tracker.tracks if t.eid]
        return dict(frame_no=frame_no,sampled_at_ns=sampled_at_ns,mode=mode,available=bool(valid),
                    reason="occlusion_or_bad_frame" if not valid else "reconnected" if interrupted else "sample",
                    state="unavailable" if not valid else max((r["state"] for r in active),key=STATES.index,default="candidate" if merged else "clear"),
                    active=active,model=self.model,sha256=self.ids.copy(),boxes=merged,stages=stages,changes=changes,
                    elapsed_ms=(time.perf_counter()-start)*1000)

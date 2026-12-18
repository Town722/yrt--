"""Offline-only BGR frame API. No hardware or network dependencies."""
from collections import deque
from dataclasses import dataclass, field
from pathlib import Path
import hashlib
import math
import secrets
import time
from environment import ort
import cv2
import numpy as np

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
    last:int
    eid:int=0
    version:int=0
    missing:int=0
    state:str="candidate"
    history:deque=field(default_factory=deque)
    support:int=0
    stats:dict=field(default_factory=dict)


class Tracker:
    def __init__(self,device="sim01",enter=.6,review=2.,escalate=5.,exit_s=3.,gap=1.,cooldown=1.,
                 window=2.,min_ratio=.65,max_miss=.45,frame_cap=.8,min_affinity=.25,min_hits=3):
        if not 1<=len(device.encode("ascii"))<=16 or not 0<enter<review<escalate or min(exit_s,gap,cooldown)<=0:
            raise ValueError("invalid tracker settings")
        self.device = device
        self.durations = [round(t*NS) for t in (enter,review,escalate)]
        self.exit,self.gap,self.cooldown = [round(t*NS) for t in (exit_s,gap,cooldown)]
        if not (0<min_ratio<=1 and 0<=min_affinity<=1 and min_hits>=2 and min(window,max_miss,frame_cap)>0):
            raise ValueError("invalid evidence window")
        self.window,self.max_miss,self.cap = [round(t*NS) for t in (window,max_miss,frame_cap)]
        self.min_ratio,self.min_affinity,self.min_hits = min_ratio,min_affinity,min_hits
        self.available = False
        self.tracks = []
        self.recent = []
        self.prev = 0
        self.book = Book()
        self.next_id = secrets.randbits(61)+1

    def observe(self,t,ts,strong,quality=0.):
        h = t.history
        # Credit only adjacent strong observations. Clear frames never add evidence.
        if h and strong and h[-1][1]:
            t.support += min(ts-h[-1][0],self.cap)
        if (not strong or (h and not h[-1][1])) and ts-t.last>self.max_miss:
            t.support = 0
        if strong:
            t.last = ts
        h.append((ts,strong,t.score if strong else 0.,quality))
        while h[0][0]<ts-self.window:
            h.popleft()
        scores,similarity = [],[]
        start = None
        longest = 0
        for at,hit,score,q in h:
            if not hit and start is None:
                start = at
            if start is not None:
                longest = max(longest,at-start)
            if hit:
                start = None
                scores.append(score)
                similarity.append(q)
        n = len(scores)
        spatial = sum(similarity)/max(n,1)
        qualified = n/len(h)>=self.min_ratio and longest<=self.max_miss and spatial>=self.min_affinity
        if not qualified:
            t.support = 0
        t.stats = dict(observations=len(h),strong=n,ratio=n/len(h),max_miss_s=longest/NS,
                       mean_score=sum(scores)/max(n,1),affinity=spatial,supported_s=t.support/NS,
                       qualified=qualified and n>=self.min_hits)
        return strong and t.stats["qualified"] and t.version<3 and t.support>=self.durations[t.version]

    def update(self,ts,boxes,shape,mode,valid=True):
        if type(ts) is not int or ts<=self.prev or mode not in MODES:
            raise ValueError("strictly increasing positive ns and valid mode required")
        interrupted = self.prev and ts-self.prev>self.gap
        self.prev = ts
        self.available = bool(valid)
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
                changes.append(dict(event=record,reason=reason,normalized_box=tr.box,evidence=tr.stats))
        if not valid or interrupted:
            self.tracks = [t for t in self.tracks if t.eid]
            for t in self.tracks:
                t.missing = t.support = 0
                t.history.clear()
                t.stats = {}
            if not valid:
                return changes
        self.recent = [(b,end) for b,end in self.recent if end>ts]
        h,w = shape[:2]
        pending = self.tracks.copy()
        for det in sorted(boxes,key=lambda d:(bool(d.get("weak")),-d["score"])):
            b = [v/s for v,s in zip(det["xyxy"],[w,h,w,h])]
            pairs = [(affinity(b,t.box,mode!="stopped"),i) for i,t in enumerate(pending)]
            quality,i = max(pairs,default=(0,-1))
            if quality<.15:
                if any(affinity(b,a,False)>.2 for a,_ in self.recent):
                    continue
                if det.get("weak"):
                    continue
                # Do not open a second track for a cropped view inside a full-frame plume.
                if any(iou(b,t.box)>.28 and det.get("roi") for t in self.tracks):
                    continue
                t = Track(b,det["score"],ts)
                self.observe(t,ts,True,1.)
                self.tracks.append(t)
                continue
            if det.get("weak"):
                if ts-pending[i].last<=self.max_miss:
                    pending[i].box = b
                continue
            t = pending.pop(i)
            t.box,t.score,t.missing = b,det["score"],0
            if self.observe(t,ts,True,quality):
                if not t.eid and any(other.eid and iou(b,other.box)>.2 for other in self.tracks):
                    continue
                emit(t,STATES[t.version],"persistent_visual_evidence")
        for t in pending:
            self.observe(t,ts,False)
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


def tiles(w,h):
    a,b = math.ceil(.6*w),math.ceil(.6*h)
    return [(x,y,x+a,y+b) for y in (0,h-b) for x in (0,w-a)]


def merge(boxes):
    result = []
    for d in sorted(boxes,key=lambda d:-d["score"]):
        if not any(iou(d["xyxy"],e["xyxy"])>.45 for e in result):
            result.append(d)
    return result


class Detector:
    def __init__(self,model="baseline",threads=2,threshold=.25,root="models",period=1.,scan="off",**tracking):
        self.sessions = {}
        self.ids = {}
        self.root = Path(root)
        self.model,self.threads,self.threshold = model,threads,threshold
        self.tracker = Tracker(**tracking)
        self.last_full = 0
        self.scan = scan
        self.scan_ns = round({"off":0,"low":2.,"high":.4}[scan]*NS)
        self.last_tile = 0
        self.follow = None
        self.period = int(period*NS)
        if not 0<threshold<=1 or threads<1 or self.period<=0:
            raise ValueError("threshold, period or threads")
        self.session(320)

    def session(self,n):
        if n not in self.sessions:
            key = self.model.removesuffix("-int8")
            p = self.root/f"{key}-{n}{'-int8' if key!=self.model else ''}.onnx"
            if not p.is_file():
                raise FileNotFoundError(f"{p.resolve()}: extract runtime package or export this stage first")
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
        if type(sampled_at_ns) is not int or sampled_at_ns<=self.tracker.prev:
            raise ValueError("strictly increasing positive ns required")
        if type(frame_no) is not int or frame_no<0 or mode not in MODES:
            raise ValueError("frame or mode")
        valid = (not occluded and isinstance(bgr,np.ndarray) and bgr.ndim==3 and bgr.shape[2]==3
                 and bgr.dtype==np.uint8 and bgr.size>0 and np.std(bgr[::12,::12])>1.)
        stages,boxes = [],[]
        def scan(n,roi=None):
            det,ms = self.detect(bgr,n,roi)
            stages.append(dict(size=n,roi=roi,ms=ms))
            boxes.extend(det)
        if not valid or mode!="moving" or sampled_at_ns-self.tracker.prev>self.tracker.gap:
            self.last_tile,self.follow = 0,None
        if valid:
            scan(320)
            h,w = bgr.shape[:2]
            if mode=="moving" and self.scan_ns:
                # Whole field periodically, then confirm strong tile-only hits between sweeps.
                start_tile = len(boxes)
                if not self.last_tile or sampled_at_ns-self.last_tile>=self.scan_ns:
                    for region in tiles(w,h):
                        scan(320,region)
                    self.last_tile = sampled_at_ns
                elif self.follow and self.follow[0]==(w,h):
                    scan(320,self.follow[1])
                best = max((b for b in boxes[start_tile:] if not b["weak"] and
                            not any(iou(b["xyxy"],c["xyxy"])>.45 for c in boxes[:start_tile])),
                           key=lambda b:b["score"],default=None)
                self.follow = ((w,h),best["roi"]) if best else None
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
        else:
            self.last_full = 0
        merged = merge(boxes)
        interrupted = self.tracker.prev and (not self.tracker.available or sampled_at_ns-self.tracker.prev>self.tracker.gap)
        changes = self.tracker.update(sampled_at_ns,merged,bgr.shape if valid else (),mode,valid)
        active = [dict(event_id=t.eid,state=t.state) for t in self.tracker.tracks if t.eid]
        return dict(frame_no=frame_no,sampled_at_ns=sampled_at_ns,mode=mode,available=bool(valid),
                    reason=("occluded" if occluded else "stream_lost" if bgr is None else "invalid_frame"
                            if not valid else "reconnected" if interrupted else "sample"),
                    tracking=[dict(event_id=t.eid,box=t.box,**t.stats) for t in self.tracker.tracks],
                    state="unavailable" if not valid else max((r["state"] for r in active),key=STATES.index,default="candidate" if merged else "clear"),
                    active=active,model=self.model,scan=self.scan,sha256=self.ids.copy(),boxes=merged,stages=stages,changes=changes,
                    elapsed_ms=(time.perf_counter()-start)*1000)

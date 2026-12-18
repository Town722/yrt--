"""Matched short experiments: each arm starts from the same direct student."""
import json
import random
from collections import defaultdict
from pathlib import Path
import zipfile
import cv2
import numpy as np
import torch
from scripts.prepare_data import letterbox


def crop(raw,r,box):
    im = cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
    h,w = im.shape[:2]
    cx,cy,bw,bh = box
    side = int(max(.48*max(w,h),3*bw*w,3*bh*h))
    x = max(0,min(w-side,round(cx*w-side/2)))
    y = max(0,min(h-side,round(cy*h-side/2)))
    patch = im[y:y+side,x:x+side]
    a,b = patch.shape[1],patch.shape[0]
    labels = []
    for u,v,s,t in r["boxes"]:
        l,rgt = np.clip([(u-s/2)*w-x,(u+s/2)*w-x],0,a)
        top,bt = np.clip([(v-t/2)*h-y,(v+t/2)*h-y],0,b)
        if rgt-l>=1 and bt-top>=1:
            labels.append([(l+rgt)/(2*a),(top+bt)/(2*b),(rgt-l)/a,(bt-top)/b])
    image,pad = letterbox(patch,320)
    return image,dict(r,boxes=labels,pad=pad)


class Curriculum:
    def __init__(self,name,rows,cache):
        self.level = ["control","multi","context","groups","hard"].index(name)
        self.groups = defaultdict(list)
        self.patches = {}
        self.hard = []
        assert all(r["split"]=="train" for r in rows)
        hard = set(json.loads(Path("logs/mined.json").read_text())) if self.level==4 else set()
        with zipfile.ZipFile("data/raw/dfire/dfire.zip") as z:
            for r in rows:
                if r["id"] in hard and not r["boxes"]:
                    self.hard.append(r)
                for box in r["boxes"]:
                    if box[2]*box[3]<=.01 and self.level>=2:
                        self.groups[r["component"]].append(r)
                        self.patches[r["i"]] = crop(z.read(r["path"]),r,box)
                        break
        self.keys = sorted(self.groups)
        if self.level==4:
            assert self.hard and len(self.hard)==len(hard)
        print("arm",name,"groups",len(self.keys),"patches",len(self.patches),"mined",len(self.hard))

    def start(self,order,seed):
        self.rng = random.Random(seed+101)
        self.views = random.Random(seed+102)
        if self.level>=3:
            for i in range(0,len(order),8):
                order[i] = self.rng.choice(self.groups[self.rng.choice(self.keys)])
        if self.level==4:
            for i in range(5,len(order),20):
                order[i] = self.rng.choice(self.hard)

    def transform(self,batch,part,flip):
        if self.level>=2:
            labels = []
            for i,r in enumerate(part):
                if r["i"] in self.patches and self.rng.random()<.55:
                    im,r = self.patches[r["i"]]
                    tensor = torch.from_numpy(im).to(batch["img"].device).permute(2,0,1).flip(0).float()/255
                    batch["img"][i] = tensor.flip(2) if flip else tensor
                x,y,a,b = r["pad"]
                for u,v,w,h in r["boxes"]:
                    cx = (x+u*a)/320
                    labels.append([i,0,1-cx if flip else cx,(y+v*b)/320,w*a/320,h*b/320])
            z = batch["img"].new_tensor(labels).reshape(-1,6)
            batch.update(batch_idx=z[:,0],cls=z[:,1:2],bboxes=z[:,2:])
        if self.level:
            n = self.views.choice([288,320,352,384])
            if n!=320:
                batch["img"] = torch.nn.functional.interpolate(batch["img"],size=(n,n),mode="bilinear",align_corners=False)


if __name__=="__main__":
    from metrics import dataset
    from smoke import Detector
    d = Detector("baseline",threshold=.001)
    cache = np.load("data/cache320.npy",mmap_mode="r")
    scores = []
    for r in dataset("train"):
        if r["boxes"]:
            continue
        det,_ = d.detect(cache[r["i"]],320)
        scores.append((max((x["score"] for x in det),default=0),r["id"],r["i"]))
    top = sorted(scores,reverse=True)[:96]
    Path("logs/mined-scores.json").write_text(json.dumps(top))
    approved = set(Path("configs/hard.txt").read_text().split())
    chosen = [uid for _,uid,_ in top if uid in approved]
    assert set(chosen)==approved
    Path("logs/mined.json").write_text(json.dumps(chosen))
    images = [cv2.resize(cache[i],(144,144)) for _,_,i in top]
    cv2.imwrite("logs/local-neg.jpg",np.vstack([np.hstack(images[i:i+12]) for i in range(0,96,12)]))

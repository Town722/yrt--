"""Single class, score-ordered greedy matching. AP uses 101 recall levels."""
import json
from pathlib import Path
import numpy as np


def dataset(split):
    with Path("data/frozen.jsonl").open(encoding="utf8") as f:
        return [r for r in map(json.loads,f) if r["split"]==split]


def truth(row):
    a = np.array(row["boxes"],dtype=float).reshape(-1,4)
    return np.column_stack((a[:,:2]-a[:,2:]/2,a[:,:2]+a[:,2:]/2))


def normalized(pred, row, minimum=.001):
    x,y,w,h = row["pad"]
    p = pred[pred[:,4]>=minimum,:5].astype(float)
    p[:,:4] = np.clip((p[:,:4]-[x,y,x,y])/[w,h,w,h],0,1)
    return p[(p[:,2]>p[:,0]) & (p[:,3]>p[:,1])]


def match(boxes, gt, thresholds):
    b = boxes[np.argsort(-boxes[:,4],kind="stable")]
    result = np.full((len(b),len(thresholds)),-1,int)
    if not len(gt) or not len(b):
        return b[:,4],result
    low = np.maximum(b[:,None,:2],gt[:,:2])
    high = np.minimum(b[:,None,2:4],gt[:,2:4])
    inter = (high-low).clip(0).prod(2)
    iou = inter / ((b[:,2:4]-b[:,:2]).prod(1)[:,None]+(gt[:,2:]-gt[:,:2]).prod(1)-inter+1e-12)
    for k,t in enumerate(thresholds):
        v = iou.copy()
        for i in np.flatnonzero((v>=t-1e-10).any(1)):
            j = v[i].argmax()
            if v[i,j] >= t-1e-10:
                result[i,k] = j
                v[:,j] = -1
    return b[:,4], result


def summarize(rows, preds, threshold=.25, fast=False, budget=None):
    thresholds = [.5] if fast else np.arange(.5,.951,.05)
    scores, hits, small = [],[],[]
    n = ns = 0
    for r,p in zip(rows,preds,strict=True):
        gt = truth(r)
        s,m = match(p,gt,thresholds)
        tiny = np.array([w*h<=.01 for _,_,w,h in r["boxes"]]+[False])
        n += len(gt)
        ns += int(tiny.sum())
        scores.append(s)
        hits.append(m>=0)
        small.append(tiny[m[:,0]])
    score = np.concatenate(scores)
    ix = np.argsort(-score,kind="stable")
    hit = np.concatenate(hits)[ix]
    score = score[ix]
    if budget is not None:
        fp = np.flatnonzero(~hit[:,0])
        threshold = float(np.nextafter(score[fp[budget]],np.inf)) if len(fp)>budget else .001
    keep = score>=threshold
    tp = int(hit[keep,0].sum())
    fp = int(keep.sum())-tp
    aps = []
    for col in hit.T:
        t = col.cumsum()
        precision = np.maximum.accumulate((t/np.arange(1,len(t)+1))[::-1])[::-1]
        aps.append(float(np.r_[precision,0][np.searchsorted(t,np.linspace(0,1,101)*n)].mean()))
    return dict(images=len(rows),gt=n,small=ns,threshold=threshold,tp=tp,fp=fp,fn=n-tp,
                precision=tp/(tp+fp) if tp+fp else None,recall=tp/n if n else None,
                small_recall=int(np.concatenate(small)[ix][keep].sum())/ns if ns else None,
                ap50=aps[0] if n else None,ap5095=float(np.mean(aps)) if n and not fast else None)

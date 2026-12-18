"""Train the original YOLO26 detection loss with optional foreground feature KD."""
import argparse
import csv
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import random
import sys
import time

Path(".ultralytics").mkdir(exist_ok=True)
os.environ["YOLO_CONFIG_DIR"] = str(Path(".ultralytics").resolve())
os.environ["YOLO_OFFLINE"] = "true"
import numpy as np
import torch
from torch import nn
from ultralytics import YOLO
from ultralytics.cfg import get_cfg
from ultralytics.nn.tasks import DetectionModel
from metrics import dataset, normalized, summarize


def model_from(cfg, state=None):
    net = DetectionModel(deepcopy(cfg),nc=1,verbose=False)
    net.args = get_cfg()
    net.names = {0:"smoke"}
    if state is not None:
        net.load_state_dict(state)
    return net.float()


def load_model(stage):
    d = torch.load(f"runs/{stage}/best.pt",map_location="cpu",weights_only=True)
    return model_from(d["cfg"],d["model"]).eval()


def build_batch(cache, batch, device, flip=False):
    images = torch.from_numpy(cache[[r["i"] for r in batch]]).to(device)
    images = images.permute(0,3,1,2).flip(1).float().div_(255)
    boxes = []
    for i,r in enumerate(batch):
        x,y,w,h = r["pad"]
        for cx,cy,bw,bh in r["boxes"]:
            boxes.append([i,0,(x+w*cx)/320,(y+h*cy)/320,w*bw/320,h*bh/320])
    a = torch.tensor(boxes,device=device,dtype=torch.float32).reshape(-1,6)
    if flip:
        images = images.flip(3)
        a[:,2] = 1-a[:,2]
    return {"img":images,"batch_idx":a[:,0],"cls":a[:,1:2],"bboxes":a[:,2:]}


def mask_for(batch, features):
    b,_,h,w = features.shape
    p = batch["bboxes"]
    mask = p.new_zeros((b,1,h,w))
    if not len(p):
        return mask
    lo,hi = p[:,:2]-p[:,2:]/2,p[:,:2]+p[:,2:]/2
    x = torch.arange(w,device=p.device)
    y = torch.arange(h,device=p.device)
    xok = (x+1>lo[:,0:1]*w) & (x<hi[:,0:1]*w)
    yok = (y+1>lo[:,1:2]*h) & (y<hi[:,1:2]*h)
    return mask.index_add_(0,batch["batch_idx"].long(),(xok[:,None,:]&yok[:,:,None]).float()[:,None]).clamp_(max=1)


@torch.no_grad()
def validate(net,cache,rows,device,bs):
    net.eval()
    preds = []
    for k in range(0,len(rows),bs):
        part = rows[k:k+bs]
        y = net(build_batch(cache,part,device)["img"])[0].cpu().numpy()
        preds.extend(normalized(p,r,.005) for p,r in zip(y,part))
    return summarize(rows,preds,fast=True)


def atomic(obj,path):
    torch.save(obj,path.with_suffix(".part"))
    path.with_suffix(".part").replace(path)


def train(args):
    seed = 20261217
    torch.manual_seed(seed)
    torch.set_num_threads(4)
    device = "cuda" if torch.cuda.is_available() else "cpu"
    out = Path("runs")/args.stage
    out.mkdir(parents=True,exist_ok=True)
    run = vars(args).copy()
    run.update(seed=seed,device=device,frozen=hashlib.sha256(Path("data/frozen.jsonl").read_bytes()).hexdigest())
    run.pop("resume")
    if args.resume and run != json.loads((out/"args.json").read_text()):
        raise ValueError("resume settings or data changed")
    if not args.resume and (out/"last.pt").exists():
        raise FileExistsError("previous run exists; use --resume or archive run first")
    (out/"args.json").write_text(json.dumps(run,indent=2))
    (out/"command.txt").write_text("python "+" ".join(sys.argv)+"\n")
    rows,val = dataset("train"),dataset("val")
    cache = np.load("data/cache320.npy",mmap_mode="r")
    intervention = args.stage in ("control","multi","context","groups","hard")
    if intervention:
        from interventions import Curriculum
        curriculum = Curriculum(args.stage,rows,cache)
    if args.stage=="overfit":
        rows = [r for r in rows if r["boxes"]][:8]
        val = rows
    elif args.limit:
        rows,val = rows[:args.limit],val[:min(args.limit,512)]
    weights = "yolo26s.pt" if args.stage in ("teacher","teacher11") else "yolo26n.pt"
    source = Path("weights/pretrained")/weights
    if not source.exists():
        raise FileNotFoundError(source)
    pretrained = YOLO(str(source)).model
    cfg = deepcopy(pretrained.yaml)
    if args.stage=="tiny":
        # C2PSA requires at least 64 hidden channels (128 before splitting).
        cfg["scales"]["n"] = [.33,.125,1024]
        cfg["head"][6][2] = "DWConv"
        cfg["head"][9][2] = "DWConv"
    net = model_from(cfg)
    net.load(pretrained,verbose=False)
    if intervention:
        parent = torch.load("runs/direct30/best.pt",map_location="cpu",weights_only=True)
        assert parent["frozen"]==run["frozen"]
        net.load_state_dict(parent["model"])
    net.args.epochs = args.epochs
    net = net.to(device)
    params = list(net.parameters())
    features = {}
    teacher = project = None
    if args.stage == "distill" and args.kd:
        d = torch.load("runs/teacher/best.pt",map_location="cpu",weights_only=True)
        if d["ap50"]<=0 or d["frozen"]!=run["frozen"]:
            raise ValueError("teacher has no validated signal or different dataset")
        teacher = load_model("teacher").to(device).requires_grad_(False)
        for key,model in [("s",net),("t",teacher)]:
            model.model[16].register_forward_hook(lambda m,a,y,k=key: features.update({k:y}))
        project = nn.Conv2d(64,128,1,bias=False).to(device)
        params.extend(project.parameters())
    opt = torch.optim.AdamW(params,lr=args.lr,weight_decay=.0005,fused=device=="cuda")
    start,best,best_epoch = 0,-1,0
    if args.resume:
        d = torch.load(out/"last.pt",map_location=device,weights_only=True)
        net.load_state_dict(d["model"])
        opt.load_state_dict(d["opt"])
        start,best = d["epoch"],d["best"]
        best_epoch = d.get("best_epoch",start)
        if project is not None:
            project.load_state_dict(d["project"])
    net.criterion = net.init_criterion()
    for _ in range(start):
        net.criterion.update()
    print(run,len(rows),len(val),sum(p.numel() for p in net.parameters()),flush=True)
    for epoch in range(start,args.epochs):
        begin = time.monotonic()
        rng = random.Random(seed+epoch)
        order = rng.sample(rows,len(rows))
        if intervention:
            curriculum.start(order,seed+epoch)
        net.train()
        totals = []
        peak_grad = 0
        for k in range(0,len(order),args.batch):
            part = order[k:k+args.batch]
            flip = args.stage!="overfit" and rng.random()<.5
            batch = build_batch(cache,part,device,flip)
            if intervention:
                curriculum.transform(batch,part,flip)
            opt.zero_grad(set_to_none=True)
            scale = min(1,(epoch*len(rows)+k+args.batch)/(args.batch*30)) if args.stage!="overfit" else 1.
            opt.param_groups[0]["lr"] = args.lr*scale*(1-.8*epoch/args.epochs)
            with torch.autocast(device,dtype=torch.bfloat16,enabled=device=="cuda"):
                det = net(batch)[0].sum()/len(part)
                kd = det.new_zeros(())
                if teacher is not None:
                    with torch.no_grad():
                        teacher(batch["img"])
                    f = project(features["s"]).float()
                    target = features["t"].float()
                    mask = mask_for(batch,f)
                    kd = ((f-target).square().mean(1,keepdim=True)*mask).sum()/mask.sum().clamp_min(1)
            loss = det+args.kd*kd
            loss.backward()
            if project is not None:
                peak_grad = max(peak_grad,project.weight.grad.norm().item())
            nn.utils.clip_grad_norm_(params,10,error_if_nonfinite=True)
            opt.step()
            totals.append([det.item(),kd.item(),loss.item()])
            if k%(args.batch*100)==0 and args.stage!="overfit":
                print(epoch+1,k,totals[-1],round(time.monotonic()-begin,2),flush=True)
        net.criterion.update()
        result = validate(net,cache,val,device,args.batch)
        rec = dict(epoch=epoch+1,**dict(zip(["det","kd","total"],np.mean(totals,0))),
                   projection_grad=peak_grad,seconds=round(time.monotonic()-begin,3),**result)
        print(json.dumps(rec),flush=True)
        with (out/"curve.csv").open("a" if epoch else "w",newline="") as f:
            w = csv.DictWriter(f,fieldnames=rec)
            if not epoch:
                w.writeheader()
            w.writerow(rec)
        saved = dict(model=net.state_dict(),cfg=cfg,epoch=epoch+1,ap50=result["ap50"],frozen=run["frozen"])
        if result["ap50"] > best:
            best = result["ap50"]
            best_epoch = epoch+1
            atomic(saved,out/"best.pt")
        atomic(dict(**saved,opt=opt.state_dict(),project=project.state_dict() if project is not None else None,best=best,best_epoch=best_epoch),out/"last.pt")
        if args.patience and epoch+1-best_epoch>=args.patience:
            print("early stop",best_epoch,best,flush=True)
            break


if __name__=="__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("--stage",choices=["overfit","baseline","teacher","distill","tiny","direct30","teacher11",
                                           "control","multi","context","groups","hard"],required=True)
    parser.add_argument("--patience",type=int,default=0)
    parser.add_argument("--epochs",type=int,default=5)
    parser.add_argument("--batch",type=int,default=24)
    parser.add_argument("--lr",type=float,default=.0006)
    parser.add_argument("--limit",type=int,default=0)
    parser.add_argument("--kd",type=float,default=.4)
    parser.add_argument("--resume",action="store_true")
    train(parser.parse_args())

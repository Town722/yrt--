import argparse
from collections import Counter
import hashlib
import json
from pathlib import Path
import zipfile

import cv2
import numpy as np
import onnx
import onnxruntime as ort
from onnxruntime.quantization import CalibrationDataReader, QuantFormat, QuantType, quantize_static
import torch

from train import load_model
from metrics import dataset
from scripts.prepare_data import letterbox


def session(p):
    opt = ort.SessionOptions()
    opt.intra_op_num_threads = 2
    opt.inter_op_num_threads = 1
    return ort.InferenceSession(str(p),opt,providers=["CPUExecutionProvider"])


class Calib(CalibrationDataReader):
    def __init__(self,n,rows):
        self.rows = iter(rows)
        self.n = n
        self.z = zipfile.ZipFile("data/raw/dfire/dfire.zip")

    def get_next(self):
        r = next(self.rows,None)
        if r is None:
            self.z.close()
            return None
        assert r["split"]=="train"
        raw = self.z.read(r["path"]) if r["source"]=="dfire" else Path(r["path"]).read_bytes()
        im = cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR|cv2.IMREAD_IGNORE_ORIENTATION)
        return {"images":np.ascontiguousarray(letterbox(im,self.n)[0][:,:,::-1].transpose(2,0,1)[None],dtype=np.float32)/255}


def graph_info(p):
    graph = onnx.load(p)
    onnx.checker.check_model(graph)
    types = Counter(x.op_type for x in graph.graph.node)
    producers = {out:x.op_type for x in graph.graph.node for out in x.output}
    qconv = sum(x.op_type=="Conv" and all(producers.get(k)=="DequantizeLinear" for k in x.input[:2]) for x in graph.graph.node)
    info = dict(path=p.as_posix(),bytes=p.stat().st_size,sha256=hashlib.sha256(p.read_bytes()).hexdigest(),
                ops=types,qdq_conv=qconv,float_conv=types["Conv"]-qconv)
    print(json.dumps(info),flush=True)
    return info


def export(stage,n,int8,count):
    net = load_model(stage)
    params = sum(p.numel()*p.element_size() for p in net.parameters())
    net.fuse(verbose=False)
    head = net.model[-1]
    head.export,head.format,head.max_det = True,"onnx",100
    p = Path(f"models/{stage}-{n}.onnx")
    train = dataset("train")
    sample = Calib(n,train[:1])
    x = sample.get_next()
    sample.get_next()
    t = torch.from_numpy(x["images"])
    with torch.no_grad():
        ref = net(t).numpy()
        torch.onnx.export(net,t,str(p),opset_version=17,input_names=["images"],output_names=["detections"],
                          dynamo=False,do_constant_folding=True)
    info = graph_info(p)
    info.update(parameter_bytes=params,fused_parameter_bytes=sum(a.numel()*a.element_size() for a in net.parameters()))
    pred = session(p).run(None,x)[0]
    info["max_score_delta"] = float(abs(ref[:,:,4]-pred[:,:,4]).max())
    keep = ref[:,:,4]>.01
    info["max_xy_delta"] = float(abs(ref[:,:,:4]-pred[:,:,:4])[keep].max()) if keep.any() else None
    assert info["max_score_delta"]<1e-3 and (info["max_xy_delta"] or 0)<.2
    records = [info]
    if int8:
        # Stratify across backgrounds, small smoke and other positive examples.
        bins = [[],[],[]]
        for r in train:
            bins[0 if not r["boxes"] else 1 if any(w*h<=.01 for _,_,w,h in r["boxes"]) else 2].append(r)
        chosen = [r for group in zip(*bins) for r in group][:count]
        q = p.with_stem(p.stem+"-int8")
        quantize_static(str(p),str(q),Calib(n,chosen),quant_format=QuantFormat.QDQ,
                        activation_type=QuantType.QUInt8,weight_type=QuantType.QInt8,
                        per_channel=True,op_types_to_quantize=["Conv"])
        record = graph_info(q)
        assert record["qdq_conv"]>0
        record["calibration"] = [r["id"] for r in chosen]
        out = session(q).run(None,x)[0]
        assert np.isfinite(out).all()
        record["max_score_delta"] = float(abs(ref[:,:,4]-out[:,:,4]).max())
        records.append(record)
    Path(f"logs/export-{stage}-{n}.json").write_text(json.dumps(records,indent=2))


if __name__=="__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--int8",action="store_true")
    ap.add_argument("--count",type=int,default=48)
    ap.add_argument("--stage",nargs="+",default=["baseline","teacher","distill","tiny"])
    args = ap.parse_args()
    torch.set_num_threads(2)
    Path("models").mkdir(exist_ok=True)
    Path("logs").mkdir(exist_ok=True)
    for stage in args.stage:
        for n in ([320] if stage=="teacher" else [320,640]):
            export(stage,n,args.int8 and stage in ("distill","tiny"),args.count)

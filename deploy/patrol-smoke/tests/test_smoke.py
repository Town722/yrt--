import os
from pathlib import Path
import subprocess
import threading
import time
import av
import cv2
import numpy as np
import pytest
from smoke import Book,Detector,NS,Tracker,check_event,decode,expand,preprocess
from demo import bounded,frames,replay
from metrics import match,summarize
from scripts.prepare_data import dedup,voc,yolo

def test_labels():
    assert yolo("")==[]
    assert yolo("0 .5 .5 .5 .5\n1 .5 .5 .5 .5")==[[.5]*4]
    for s in ("1 .5 .5 .5 .5","0 0 0 1 1","0 1 0","2 .5 .5 .5 .5","0 .5 .5 nan .2"):
        with pytest.raises(ValueError):
            yolo(s)
    xml = "<annotation><size><width>100</width><height>40</height></size><object><name>smoke</name><bndbox><xmin>25</xmin><ymin>10</ymin><xmax>75</xmax><ymax>30</ymax></bndbox></object></annotation>"
    assert voc(xml,100,40)==[[.5]*4]
    with pytest.raises(ValueError):
        voc(xml,80,40)


def test_leakage():
    rows = [dict(id=i,source="dfire",sha=str(i),phash=h,groups=g,split=s)
            for i,(h,g,s) in enumerate([(1,[],"train"),(7,["A"],"val"),(2**64-1,["A"],"test")])]
    for r in rows:
        r["id"]=str(r["id"])
    kept,bad = dedup(rows)
    assert [r["split"] for r in kept]==["test"] and len(bad)==2


def test_inverse_and_color():
    im = np.zeros((120,240,3),np.uint8)
    im[:,:,2] = 255
    x,meta = preprocess(im,320,(-10,20,200,150))
    assert x.shape==(1,3,320,320) and list(x[0,:,100,100])==[1,0,0]
    boxes = decode(np.array([[-3,0,321,321,.9,0],[0,0,20,10,.3,0]]),meta,.2)
    assert len(boxes)==1 and boxes[0]["xyxy"]==[0,20,200,120]
    assert expand([0,0,10,10],80,60)==(0,0,80,60)
    with pytest.raises(ValueError):
        preprocess(im,320,(300,0,320,1))


def test_matching():
    g = np.array([[0,0,.1,.1]])
    p = np.array([[0,0,.1,.1,.4],[0,0,.1,.1,.8]])
    assert match(p,g,[.5])[1].tolist()==[[0],[-1]]
    r = summarize([{"boxes":[[.05,.05,.05,.05]]}],[np.array([[.025,.025,.075,.075,.8]])])
    assert r["small_recall"]==1 and r["ap50"]==1


BOX = dict(xyxy=[3,2,14,18],score=.77)
OTHER = dict(xyxy=[71,70,91,98],score=.88)


def send(tr,t,boxes=(BOX,),valid=True,mode="moving"):
    return [v["event"] for v in tr.update(round(t*NS),boxes,(100,100),mode,valid)]


def test_single_multiple_variable_rate_and_cooldown():
    tr = Tracker()
    assert not send(tr,.1)
    assert not send(tr,1.2,[])
    events = []
    for t in (2,2.25,2.65,3.1,3.9,4.2,5,5.8,6.5,7.1):
        events.extend(send(tr,t,[BOX,OTHER]))
    assert [e["state"] for e in events]==["suspected"]*2+["review"]*2+["escalate"]*2
    assert len({r["event_id"] for r in events})==2
    for t in (7.5,8,9,10):
        assert not send(tr,t,[])
    cleared = send(tr,10.6,[])
    assert len(cleared)==2 and cleared[0]["version"]==4
    assert not send(tr,11)
    for t in (12,12.25):
        assert not send(tr,t)
    assert send(tr,12.7)[0]["event_id"] not in {r["event_id"] for r in events}


def test_outage():
    tr = Tracker()
    for t in (1,1.4,1.8):
        send(tr,t)
    key = tr.tracks[0].eid
    for t,valid in [(2,True),(2.3,False),(10,False),(15,True),(15.5,True)]:
        assert not send(tr,t,[],valid)
    assert not send(tr,16)
    assert tr.tracks[0].eid==key
    with pytest.raises(ValueError):
        send(tr,16)


def record():
    t = Tracker()
    send(t,.1)
    send(t,.35)
    return send(t,.75)[0]


def test_protocol():
    event = record()
    book = Book()
    assert book.accept(event) and not book.accept(event)
    assert book.accept(dict(event,state="cleared",version=2,sampled_at_ns=NS))
    assert not book.accept(dict(event,state="review",version=3,sampled_at_ns=2*NS))
    for k,v in (("event_id",0),("event_id",2**64),("version",65536),("sampled_at_ns",0),
                ("device_id","é"),("device_id","a"*17),("confidence_pct",101),("temp_c",0)):
        with pytest.raises(ValueError):
            check_event(dict(event,**{k:v}))


def test_real_alert_event():
    path = os.getenv("ALERT_SOURCE_REPO")
    if not path:
        pytest.skip("optional trusted alert repository not provided")
    ref = "b2337bb1c37320280c0b87520b35ae7707810376:deploy/patrol-alert/patrol_alert/event.py"
    src = subprocess.check_output(["git","-C",path,"show",ref])
    scope = {"__name__":__name__}
    exec(compile(src,ref,"exec"),scope)
    event = scope["AlertEvent"](**record())
    import json
    assert scope["AlertEvent"].from_record(json.loads(json.dumps(event.record())))==event
    assert event.smoke_pct==0 and 'smoke_pct' not in record()
    book = scope["EventBook"]()
    assert book.accept(event)==(True,"new")
    assert book.accept(event)==(False,"duplicate")


def test_onnx_real(tmp_path):
    with pytest.raises(FileNotFoundError):
        Detector(root=tmp_path)
    det = Detector()
    assert det.process(None,0,1)["state"]=="unavailable"
    assert det.process(np.zeros((0,0,3),np.uint8),1,2)["state"]=="unavailable"
    assert det.process(np.zeros((60,60,3),np.uint8),2,3)["state"]=="unavailable"
    cap = cv2.VideoCapture("samples/demo.mp4")
    cap.set(1,60)
    ok,im = cap.read()
    cap.release()
    assert ok
    a = det.process(im,60,NS,"unknown")
    b = det.process(im,61,NS+1,"stopped")
    assert len(a["stages"])==1 and len(b["stages"])==2
    assert b["stages"][-1]["size"]==640
    assert det.process(im,62,NS+2,occluded=True)["state"]=="unavailable"
    assert any(det.process(im,i+63,NS+3+i,"moving")["boxes"] for i in range(2)) or any(
        det.detect(fr,320)[0] for _,_,fr in frames("samples/demo.mp4",NS,2))


def test_bad_video(tmp_path):
    p = tmp_path/"bad.mp4"
    p.write_bytes(b"bad")
    with pytest.raises((ValueError,av.error.FFmpegError)):
        replay(p,tmp_path/"bad")
    assert "unavailable" in (tmp_path/"bad/detections.jsonl").read_text()


def test_async():
    stats = {"dropped":0}
    items = bounded(((i,i+1,None) for i in range(500)),stats)
    for _ in items:
        time.sleep(.002)
    assert stats["dropped"]>0
    assert not any(t.name=="smoke-reader" for t in threading.enumerate())

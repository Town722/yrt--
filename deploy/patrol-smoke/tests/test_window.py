import json
from itertools import cycle
import pytest
import cv2
import numpy as np
from smoke import Tracker,NS,Detector
from demo import replay,frames


def box(x=10,score=.9):
    return dict(xyxy=[x,10,x+15,30],score=score,weak=score<.25)


def step(t,i,items,valid=True):
    return [v['event'] for v in t.update(1+round(i*NS),items,(100,100),'moving',valid)]


@pytest.mark.parametrize('score',[.26,.9])
def test_sparse(score):
    t=Tracker()
    for i in range(61):
        assert not step(t,i/10,[dict(xyxy=[10,10,40,40],score=score)] if i%9==0 else [])


@pytest.mark.parametrize('intervals',[[.2],[.1],[.04],[.04,.2,.12,.15]])
def test_lifecycle(intervals):
    t=Tracker()
    at=0
    events=[]
    for i,dt in enumerate(cycle(intervals)):
        events+=step(t,at,[box(10+i%3)] if at<6 else [])
        at+=dt
        if at>10: break
    assert [e['state'] for e in events]==['suspected','review','escalate','cleared']
    assert [e['version'] for e in events]==[1,2,3,4]
    assert len({e['event_id'] for e in events})==1
    assert step(t,11,[box()])==step(t,11.3,[box()])==[]
    assert step(t,11.6,[box()])[0]['event_id']!=events[0]['event_id']


def test_weak_and_disconnect():
    t=Tracker()
    for i in range(20): assert not step(t,i/10,[box(score=.18+i*.003)])
    events=[e for i in range(20,31) for e in step(t,i/10,[box()])]
    assert len(events)==1
    assert not step(t,3.1,[],False) and not step(t,30,[],False)
    for i in range(301,321): assert not step(t,i/10,[box()])
    assert step(t,32.1,[box()])[0]['state']=='review'
    for at in [32.1,30]:
        with pytest.raises(ValueError): step(t,at,[])
    assert [e['state'] for i in range(322,365) for e in step(t,i/10,[box(score=.18)])]==['cleared']


def test_sources_and_dropout():
    t=Tracker()
    events=[]
    for i in range(70):
        dx=min(i,69-i)*.78
        events+=step(t,i/10,[] if i==23 else [box(10+dx),box(76-dx)])
    assert len({e['event_id'] for e in events})==2
    assert [e['state'] for e in events].count('escalate')==2


def test_black_or_occluded():
    d=Detector()
    im=np.zeros((100,100,3),np.uint8)
    assert d.process(im,0,1)['reason']=='invalid_frame'
    assert d.process(None,1,2)['reason']=='stream_lost'
    assert d.process(im,2,3,occluded=True)['reason']=='occluded'


def test_failed_evidence(tmp_path,monkeypatch):
    monkeypatch.setattr(cv2,'imencode',lambda *args:(False,None))
    with pytest.raises(IOError): replay('samples/demo.mp4',tmp_path,video=False)
    assert not (tmp_path/'events.jsonl').read_bytes()
    assert not any(json.loads(s)['changes'] for s in (tmp_path/'detections.jsonl').read_text().splitlines())


@pytest.mark.parametrize('name,mode',[('ascii','moving'),('path space','unknown'),('\u4e2d\u6587','stopped')])
@pytest.mark.parametrize('video',[True,False])
def test_outputs(tmp_path,name,mode,video):
    out=tmp_path/name
    result=replay('samples/demo.mp4',out,mode,video=video)
    print(name.encode('ascii','backslashreplace'),mode,video,result)
    assert result['processed']==407 and result['events']>0
    assert (out/'demo.mp4').exists()==video
    if video: assert sum(1 for _ in frames(out/'demo.mp4',NS))==407
    for row in (out/'events.jsonl').read_text().splitlines():
        assert cv2.imdecode(np.frombuffer((out/json.loads(row)['media_ref']).read_bytes(),np.uint8),1) is not None

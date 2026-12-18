import argparse
import contextlib
from fractions import Fraction
import json
from pathlib import Path
import queue
import threading
import time
from smoke import Detector, MODES, NS
import av
import cv2
import numpy as np


def save_evidence(path,image):
    ok,data = cv2.imencode(".jpg",image)
    if not ok:
        raise IOError(f"JPEG encoding failed: {path}")
    path.write_bytes(data.tobytes())
    raw = path.read_bytes()
    if raw!=data.tobytes() or cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR) is None:
        raise IOError(f"evidence verification failed: {path}")


def frames(path,base,rate=0):
    if base<=0 or rate<0:
        raise ValueError("base must be positive; sample rate nonnegative")
    if not Path(path).is_file():
        raise FileNotFoundError(path)
    if Path(path).suffix.lower() in (".jpg",".png",".jpeg",".bmp"):
        yield 0,base,cv2.imdecode(np.frombuffer(Path(path).read_bytes(),np.uint8),cv2.IMREAD_COLOR)
        return
    with av.open(str(path)) as source:
        stream = source.streams.video[0]
        first = last = None
        for i,frame in enumerate(source.decode(stream)):
            if frame.pts is None:
                if not stream.average_rate:
                    raise ValueError("no PTS or frame rate")
                t = int(NS*i/stream.average_rate)
            else:
                t = int(frame.pts*frame.time_base*NS)
            if first is None:
                first = t
            ts = base+t-first
            if last is not None and ts<=last:
                raise ValueError("invalid video PTS")
            if rate and last is not None and ts-last+1<NS/rate:
                continue
            last = ts
            yield i,ts,frame.to_ndarray(format="bgr24")
        if first is None:
            raise ValueError("empty video")


def bounded(source,stats,speed=1.,capacity=2):
    if speed<=0 or capacity<1:
        raise ValueError("bad rate or queue size")
    q = queue.Queue(maxsize=capacity)
    stop,done = threading.Event(),threading.Event()
    errors = []
    def producer():
        start = None
        try:
            for item in source:
                if start is None:
                    start,ts = time.monotonic(),item[1]
                if stop.wait(max(0,start+(item[1]-ts)/NS/speed-time.monotonic())):
                    break
                while True:
                    try:
                        q.put_nowait(item)
                        break
                    except queue.Full:
                        try:
                            q.get_nowait()
                            stats["dropped"] += 1
                        except queue.Empty:
                            pass
        except Exception as e:
            errors.append(e)
        finally:
            if hasattr(source,"close"):
                source.close()
            done.set()
    worker = threading.Thread(target=producer,name="smoke-reader")
    worker.start()
    try:
        while not done.is_set() or not q.empty():
            try:
                item = q.get(timeout=.1)
            except queue.Empty:
                continue
            yield item
        if errors:
            raise errors[0]
    finally:
        stop.set()
        worker.join()


def annotate(im,row):
    out = im.copy()
    for d in row["boxes"]:
        x,y,a,b = map(round,d["xyxy"])
        color = (120,210,255) if d["weak"] else (0,145,255)
        cv2.rectangle(out,(x,y),(a,b),color,2)
        cv2.putText(out,"smoke %.2f"%d["score"],(x,max(16,y-4)),0,.46,color,1,cv2.LINE_AA)
    text = f'{row["mode"]} | {row["state"]} | #{row["frame_no"]}'
    cv2.putText(out,text,(7,20),0,.47,(0,0,0),3,cv2.LINE_AA)
    cv2.putText(out,text,(7,20),0,.47,(255,255,255),1,cv2.LINE_AA)
    return out


def replay(path,out,mode="moving",model="baseline",base=NS,rate=0,speed=0,threshold=.25,threads=2,video=True,device="sim01",scan="off"):
    det = Detector(model,threads,threshold,device=device,scan=scan)
    root = Path(out)
    (root/"evidence").mkdir(parents=True,exist_ok=True)
    stats = dict(processed=0,dropped=0,events=0,source=Path(path).name,base_ns=base)
    items = frames(path,base,rate)
    if speed:
        items = bounded(items,stats,speed)
    stream = writer = None
    previous = base-1
    index = -1
    with contextlib.closing(items), (root/"detections.jsonl").open("w") as detections,(root/"events.jsonl").open("w") as events:
        try:
            for index,ts,im in items:
                row = det.process(im,index,ts,mode)
                previous = ts
                stats["processed"] += 1
                if im is None:
                    raise ValueError("bad image")
                drawn = annotate(im,row)
                for change in row["changes"]:
                    event = change["event"]
                    save_evidence(root/event["media_ref"],drawn)
                print(json.dumps(row),file=detections)
                for change in row["changes"]:
                    event = change["event"]
                    print(json.dumps(event),file=events,flush=True)
                    stats["events"] += 1
                    stats[event["state"]] = stats.get(event["state"],0)+1
                if not video:
                    continue
                if stream is None:
                    writer = av.open(str(root/"demo.mp4"),"w")
                    stream = writer.add_stream("libx264",rate=30)
                    stream.width,stream.height = im.shape[1]//2*2,im.shape[0]//2*2
                    stream.pix_fmt = "yuv420p"
                    stream.codec_context.time_base = Fraction(1,90000)
                    stream.options = {"preset":"veryfast","crf":"20"}
                frame = av.VideoFrame.from_ndarray(drawn,format="bgr24")
                frame.pts = round((ts-base)*90000/NS)
                frame.time_base = Fraction(1,90000)
                writer.mux(stream.encode(frame))
        except Exception as e:
            stats["error"] = str(e)
            if previous<base or index>0:
                bad = det.process(None,index+1,previous+1,mode)
                bad["reason"] = "input_or_processing_error:"+type(e).__name__
                print(json.dumps(bad),file=detections)
            raise
        finally:
            stats["drop_rate"] = stats["dropped"]/max(1,stats["processed"]+stats["dropped"])
            stats["duration_observed_s"] = max(0,(previous-base)/NS)
            (root/"summary.json").write_text(json.dumps(stats,indent=2))
            if writer:
                try:
                    if stream:
                        writer.mux(stream.encode())
                finally:
                    writer.close()
    return stats


if __name__=="__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--input",dest="path",required=True)
    p.add_argument("--out",required=True)
    p.add_argument("--mode",choices=MODES,default="unknown")
    p.add_argument("--scan",choices=["off","low","high"],default="off")
    p.add_argument("--device",default="sim01")
    p.add_argument("--model",default="baseline")
    p.add_argument("--threads",type=int,default=2)
    p.add_argument("--threshold",type=float,default=.25)
    p.add_argument("--base",type=int,default=NS)
    p.add_argument("--rate",type=float,default=0)
    p.add_argument("--speed",type=float,default=0)
    p.add_argument("--no-video",dest="video",action="store_false")
    print(replay(**vars(p.parse_args())))

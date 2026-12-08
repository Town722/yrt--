import time
from pathlib import Path
import tkinter as tk
from tkinter import filedialog
import cv2
from ultralytics import YOLO

def main():
    root=tk.Tk(); root.withdraw()
    folder=filedialog.askdirectory(title='选择地面站本次采集的 YRT-frames 文件夹', mustexist=True)
    root.destroy()
    if not folder: return
    model=YOLO('D:/YRT/models/lower_leg/best-public.pt')
    last=None; last_time=0; window='Lower leg preview - Q to quit'
    cv2.namedWindow(window, cv2.WINDOW_NORMAL)
    while True:
        files=list(Path(folder).glob('*.jpg'))
        if files:
            newest=max(files,key=lambda p:p.stat().st_mtime_ns)
            if newest != last:
                frame=cv2.imread(str(newest))
                if frame is not None:
                    result=model.predict(frame,imgsz=640,conf=0.25,device='cpu',verbose=False)[0]
                    cv2.imshow(window,result.plot()); last=newest; last_time=time.monotonic()
        if last and time.monotonic()-last_time>2:
            stale=cv2.imread(str(last))
            if stale is not None:
                cv2.putText(stale,'NO NEW FRAME', (20,45),cv2.FONT_HERSHEY_SIMPLEX,1,(0,0,255),2)
                cv2.imshow(window,stale)
        key=cv2.waitKey(100)&255
        if key in (27,ord('q')) or cv2.getWindowProperty(window,cv2.WND_PROP_VISIBLE)<1: break
    cv2.destroyAllWindows()
if __name__ == '__main__': main()

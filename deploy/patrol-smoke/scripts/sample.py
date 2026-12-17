from pathlib import Path
import av
from fractions import Fraction


def sample():
    path = Path("data/raw/videos/firesense/pos/testpos01.817.avi")
    Path("samples").mkdir(exist_ok=True)
    with av.open(str(path)) as src,av.open("samples/demo.mp4","w") as dst:
        track = src.streams.video[0]
        stream = dst.add_stream("libx264",rate=track.average_rate)
        stream.width,stream.height = track.width,track.height
        stream.pix_fmt = "yuv420p"
        stream.options = {"crf":"16","preset":"fast"}
        for i,frame in enumerate(src.decode(track)):
            frame.pts = i
            frame.time_base = Fraction(1,track.average_rate)
            dst.mux(stream.encode(frame))
        dst.mux(stream.encode())


if __name__=="__main__":
    sample()

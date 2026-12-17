"""Allow-list packages. Keep restricted media and training checkpoints local."""
import argparse
import hashlib
from pathlib import Path
import shutil
import subprocess
import zipfile


DEST = Path("release")
DOCS = ["README.md","MODEL_CARD.md","HANDOFF.md","TEST_REPORT.md","LICENSE","LICENSES.md"]


def sha(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def pack(name,items):
    target = DEST/f"smoke-{name}.zip"
    with zipfile.ZipFile(target,"w",zipfile.ZIP_DEFLATED,compresslevel=5) as z:
        for p in sorted(set(map(Path,items))):
            if not p.is_file() or p.is_symlink() or p.is_absolute() or ".." in p.parts:
                raise ValueError(p)
            z.write(p,p.as_posix())
    with zipfile.ZipFile(target) as z:
        assert z.testzip() is None
        print(target,len(z.namelist()),target.stat().st_size)
    return target


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--runtime-only",action="store_true")
    args = ap.parse_args()
    DEST.mkdir(exist_ok=True)
    runtime = ["smoke.py","demo.py","benchmark.py","requirements-runtime.txt","run.ps1","run.sh","arm64.sh",
               "configs/runtime.json","configs/board.csv","samples/demo.mp4","LICENSE","LICENSES.md","README.md","MODEL_CARD.md"]
    for stage in ("baseline","distill"):
        runtime.extend(Path("models").glob(stage+"-*.onnx"))
    assert len([p for p in runtime if str(p).endswith(".onnx")])==6
    bundles = [pack("runtime",runtime)]
    if args.runtime_only:
        return
    tracked = subprocess.check_output(["git","ls-files","-z","--","."],text=True).strip("\0").split("\0")
    assert "train.py" in tracked and not any(p.endswith((".onnx",".pt",".zip",".mp4",".avi",".webm")) for p in tracked)
    bundles.append(pack("source",tracked))
    evidence = DOCS+["data/frozen.jsonl","manifest.csv","configs/video_events.csv"]
    for p in Path("logs").rglob("*"):
        if p.is_file() and (p.suffix in {".stdout",".stderr",".log",".txt",".csv",".json",".png"} or p.name in ("pos.jpg","neg.jpg","drive.jpg","drive-review.jpg")):
            evidence.append(p)
    for run in ("moving","stopped","async","drive","video-baseline-moving","clean-moving","clean-stopped",
                "overfit","baseline","teacher","distill","tiny","video-distill-moving","video-distill-int8-moving"):
        for p in (Path("runs")/run).rglob("*"):
            if p.is_file() and p.suffix in (".jpg",".mp4",".jsonl",".csv",".json",".txt"):
                evidence.append(p)
    local = [Path("logs/train.jpg"),Path("logs/val.jpg"),*Path("logs/cases").glob("*.jpg")]
    with (DEST/"LOCAL_MEDIA.txt").open("w",encoding="utf8") as f:
        for p in local:
            print(sha(p),p.resolve(),file=f)
    evidence.append(DEST/"LOCAL_MEDIA.txt")
    bundles.append(pack("evidence",evidence))
    for name in DOCS:
        shutil.copy2(name,DEST/name)
    (DEST/"COMMIT.txt").write_text(subprocess.check_output(["git","rev-parse","HEAD"],text=True))
    with (DEST/"SHA256SUMS").open("w",encoding="utf8",newline="\n") as f:
        for p in [*bundles,*[DEST/name for name in [*DOCS,"COMMIT.txt","LOCAL_MEDIA.txt"]]]:
            print(sha(p),p.name,sep="  ",file=f)


if __name__=="__main__":
    main()

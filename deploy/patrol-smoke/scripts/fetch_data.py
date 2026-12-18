"""Run from the module root. Never store signed redirect URLs or cookies."""
import argparse
import csv
import hashlib
import os
from pathlib import Path
import subprocess
import sys
import zipfile

DF = "https://1drv.ms/f/c/c0bd25b6b048b01d/"
DRIVE = "https://drive.google.com/drive/folders/1IKXN2-hxTrEQsIIKOxiUAuLgoxubA9Wq"
ASSETS = "https://github.com/ultralytics/assets/releases/download/v8.4.0/"
FILES = [
    ("data/raw/videos/i270.webm", "https://upload.wikimedia.org/wikipedia/commons/d/db/Driving_southbound_on_I-270_from_Shady_Grove_Road_to_the_I-270_Spur_%281_June_2026%29.webm", "Illegitimate Barrister 2026-06-01", "CC BY-SA 4.0", "drive", "4ba849da58528bd18df86d6ef4407e08351bef669eddccdcab22d12a92433420"),
    ("data/raw/dfire/dfire.zip", "https://www.kaggle.com/api/v1/datasets/download/sayedgamal99/smoke-fire-detection-yolo", "D-Fire Kaggle split", "mirror lists CC0; verify original rights", "detector", "65d81b602991261b47ddc71281e99108362a30336a448e1f8d21352c825c6d83"),
    ("data/raw/videos/firesense.zip", "https://zenodo.org/records/836749/files/smoke_videos.1407.zip", "FIRESENSE 836749", "CC BY 4.0", "video", "md5:5ee6bc867c4a9332b4e75f308c26fc23"),
    ("weights/pretrained/yolo26n.pt", ASSETS+"yolo26n.pt", "8.4.0", "AGPL-3.0", "student", "9b09cc8bf347f0fc8a5f7657480587f25db09b34bf33b0652110fb03a8ad4fef"),
    ("weights/pretrained/yolo26s.pt", ASSETS+"yolo26s.pt", "8.4.0", "AGPL-3.0", "teacher", "646f8bc3fe0a656803d95c294f7852321748cb29d13466a1af8862e2db384a1b"),
]


def digest(p, name="sha256"):
    with p.open("rb") as f:
        return hashlib.file_digest(f, name).hexdigest()


def download(path, url):
    part = path.with_suffix(path.suffix+".part")
    cmd = ["curl", "-fsSL", "--connect-timeout", "15", "--speed-time", "45",
           "--speed-limit", "512", "--retry", "2", "-C", "-", "-o", str(part), url]
    if os.name == "nt":
        cmd.insert(1, "--ssl-revoke-best-effort")
    subprocess.run(cmd, check=True)
    part.replace(path)


def extract(path, dest):
    with zipfile.ZipFile(path) as z:
        for member in z.infolist():
            target = (dest/member.filename).resolve()
            if not target.is_relative_to(dest.resolve()):
                raise ValueError("unsafe archive path")
            if not member.is_dir() and not target.exists():
                z.extract(member, dest)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--only", choices=["detector", "student", "teacher", "video", "wildfire","drive"])
    args = ap.parse_args()
    manifest = Path("manifest.csv")
    old = {}
    if manifest.exists():
        with manifest.open(encoding="utf8") as f:
            old = {r["path"]: r for r in csv.DictReader(f)}
    rows = []
    failed = 0
    for name, url, version, license_, purpose, expected in FILES:
        p = Path(name)
        p.parent.mkdir(parents=True, exist_ok=True)
        error = sha = ""
        try:
            if not p.exists() and not args.check and args.only in (None, purpose):
                download(p, url)
            if not p.exists():
                raise FileNotFoundError("missing")
            if purpose=="drive" and p.stat().st_size!=137892159:
                raise ValueError("incomplete video")
            sha = digest(p)
            known = old.get(name, {}).get("sha256")
            if known and known != sha:
                raise ValueError("SHA256 changed")
            if expected and (digest(p, "md5") != expected[4:] if expected.startswith("md5:") else sha != expected):
                raise ValueError("publisher checksum mismatch")
            if p.suffix == ".zip":
                with zipfile.ZipFile(p) as z:
                    if purpose == "detector" and "data.yaml" not in z.namelist():
                        raise ValueError("unexpected archive")
                if purpose == "video" and not args.check:
                    extract(p, p.parent/"firesense")
        except Exception as e:
            error = str(e)
            sha = old.get(name, {}).get("sha256", "")
            failed += int(args.only in (None, purpose))
        print(name, error or sha, flush=True)
        rows.append([name,url,version,license_,purpose,sha,p.stat().st_size if p.exists() else 0,error])
    wf = Path("data/raw/wildfire_v2")
    wf.mkdir(parents=True, exist_ok=True)
    failure = "incomplete; Google Drive connection timed out on reference PC"
    if not args.check and args.only in (None, "wildfire") and not any(wf.rglob("*.xml")):
        try:
            subprocess.run([sys.executable, "-m", "gdown", "--folder", DRIVE, "-O", str(wf)], check=True, timeout=1800)
            for p in wf.rglob("*.zip"):
                extract(p, p.with_suffix(""))
        except Exception as e:
            failure = type(e).__name__ + ": see gdown stderr"
    files = sorted(p for p in wf.rglob("*") if p.is_file())
    complete = len(list(wf.rglob("*.xml"))) == 2192 and sum(p.suffix.lower() in (".jpg",".png",".jpeg") for p in files) >= 2192
    failed += int(not complete and args.only in (None, "wildfire"))
    if not complete:
        print("Wildfire V2:",failure,file=sys.stderr)
    for p in files or [wf]:
        rows.append([p.as_posix(),DRIVE,"AI For Mankind HPWREN V2.0","CC BY-NC-SA 4.0","wildfire",
                     digest(p) if p.is_file() else "", p.stat().st_size if p.is_file() else 0,"" if complete else failure])
    for url, purpose in [("Ema8FFze8mFIlM1Hn81BUUgBE3vnnmK4SQxybS-nHRt2pA?e=6rk0aN","split"),("EhT2Jy6L-YlGvZv-gXH2SnYBENQsnUW96LpZtv_6PngjYQ","surveillance")]:
        rows.append(["manual/"+purpose, DF+url,"D-Fire","verify before sharing",purpose,"",0,"OneDrive failed on reference PC; manual folder"])
    for r in old.values():
        if r["purpose"]=="road-eval":
            path = Path(r["path"])
            ok = path.is_file() and digest(path)==r["sha256"]
            r["failure"] = "" if ok else "missing or wrong hash; run python scripts/roads.py"
            failed += int(not ok and args.only is None)
            rows.append(list(r.values()))
    with manifest.open("w",newline="",encoding="utf8") as f:
        w = csv.writer(f)
        w.writerow("path,url,version,license,purpose,sha256,bytes,failure".split(","))
        w.writerows(rows)
    return int(failed > 0)


if __name__ == "__main__":
    sys.exit(main())

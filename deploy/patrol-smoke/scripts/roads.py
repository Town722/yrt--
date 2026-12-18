"""Supplementary video, evaluation only. Validate publisher SHA1 before accepting."""
from concurrent.futures import ThreadPoolExecutor
import csv
from pathlib import Path
import subprocess
from fetch_data import digest

FILES = [
    ("beaver","f/fb/Driving_in_The_Beaver_Dam_Wash_National_Conservation_Area.webm",
     "Thomas Farley","CC0",440221980,"8d22b52aedc32fa90871dea84f2ae1564c031a5d"),
    ("mountain","c/cd/Volkswagen_Touareg_2014_3.0_V6_TDI_-_Mountain_drive_POV.webm",
     "Miha Lesjak","CC BY 3.0",1732986986,"7d0112825e0e32461d5993a48acb657044b24095")
]


def get(row):
    name,key,author,license_,size,sha = row
    p = Path("data/raw/videos")/(name+".webm")
    p.parent.mkdir(parents=True,exist_ok=True)
    url = "https://upload.wikimedia.org/wikipedia/commons/"+key
    part = p.with_suffix(".webm.part")
    status = "verified"
    try:
        if not p.exists():
            for _ in range(180):
                length = part.stat().st_size if part.exists() else 0
                if length>=size:
                    break
                result = subprocess.run(["curl","-fsSL","--connect-timeout","12","--max-time","180",
                                         "-C","-","-o",str(part),url])
                if result.returncode not in (0,18,28):
                    result.check_returncode()
                if part.stat().st_size<=length:
                    raise IOError("no progress")
        src = p if p.exists() else part
        if src.stat().st_size!=size or digest(src,"sha1")!=sha:
            raise ValueError("publisher checksum mismatch")
        if not p.exists():
            part.replace(p)
    except Exception as exc:
        status = str(exc)
    print(name,status,flush=True)
    return [p.as_posix(),url,author,license_,size,sha,digest(p) if p.exists() else "",status]


if __name__=="__main__":
    with ThreadPoolExecutor(2) as pool,open("logs/roads.csv","w",newline="") as out:
        w = csv.writer(out)
        w.writerow(["file","url","author","license","bytes","sha1","sha256","status"])
        results = list(pool.map(get,FILES))
        w.writerows(results)
        raise SystemExit(int(any(r[-1]!="verified" for r in results)))

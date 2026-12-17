"""Optional parallel range downloader for slow public file hosts."""
from concurrent.futures import ThreadPoolExecutor
import argparse
import os
from pathlib import Path
import shutil
import subprocess
from fetch_data import FILES, digest


def fetch(purpose, size, jobs):
    name, url, _, _, _, expected = next(r for r in FILES if r[4] == purpose)
    target = Path(name)
    work = target.parent / (target.name+".chunks")
    work.mkdir(exist_ok=True, parents=True)
    step = 1024 * 1024

    def block(start):
        p = work / str(start)
        stop = min(start + step, size)
        if p.exists() and p.stat().st_size == stop-start:
            return p
        cmd = ["curl", "-fsSL", "--retry", "3", "--max-time", "150", "--connect-timeout", "12",
               "--max-filesize", str(stop-start), "-r", f"{start}-{stop-1}", "-o", str(p), url]
        if os.name == "nt":
            cmd.insert(1,"--ssl-revoke-best-effort")
        subprocess.run(cmd, check=True)
        if p.stat().st_size != stop-start:
            raise ValueError(p)
        print(start, flush=True)
        return p

    with ThreadPoolExecutor(jobs) as pool:
        blocks = list(pool.map(block, range(0, size, step)))
    part = work/"complete"
    with part.open("wb") as f:
        for p in blocks:
            with p.open("rb") as b:
                shutil.copyfileobj(b, f)
    if not expected or digest(part, "md5" if ":" in expected else "sha256") != expected.split(":")[-1]:
        raise ValueError("checksum mismatch")
    part.replace(target)


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("purpose", choices=["teacher","student","video"])
    ap.add_argument("size", type=int)
    ap.add_argument("--jobs", type=int, default=6)
    fetch(**vars(ap.parse_args()))

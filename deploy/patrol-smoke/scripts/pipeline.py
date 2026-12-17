"""Record exact commands, stdout, stderr and exit status."""
import csv
import datetime
from pathlib import Path
import subprocess
import sys


def execute(key,args):
    Path("logs").mkdir(exist_ok=True)
    cmd = [sys.executable,"-u",*args]
    print(key,*cmd,flush=True)
    with open(f"logs/{key}.stdout","w",encoding="utf8") as out,open(f"logs/{key}.stderr","w",encoding="utf8") as err:
        p = subprocess.run(cmd,stdout=out,stderr=err)
    with open("logs/commands.csv","a",newline="",encoding="utf8") as f:
        csv.writer(f).writerow([datetime.datetime.now().isoformat(),key,subprocess.list2cmdline(cmd),p.returncode])
    if p.returncode:
        raise SystemExit(p.returncode)


if __name__=="__main__":
    if len(sys.argv)>2:
        execute(sys.argv[1],sys.argv[2:])
    else:
        for stage in ("overfit","baseline","teacher","distill","tiny"):
            a = ["train.py","--stage",stage]
            if stage=="overfit":
                a += ["--epochs","100","--batch","8"]
            if stage=="teacher":
                a += ["--batch","12"]
            if Path(f"runs/{stage}/last.pt").exists():
                a.append("--resume")
            execute(stage,a)
            with open(f"runs/{stage}/curve.csv") as f:
                best = max(float(r["ap50"]) for r in csv.DictReader(f))
            if best < (.8 if stage=="overfit" else .05):
                raise SystemExit(f"{stage} validation gate failed: {best}")

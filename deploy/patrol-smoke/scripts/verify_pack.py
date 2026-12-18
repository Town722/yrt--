"""Fresh runtime install. Run launcher outside the extracted directory."""
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import zipfile
import av
import cv2
import numpy as np

base = Path("release").resolve()
out = Path(tempfile.mkdtemp(prefix="check \u4e2d\u6587 ",dir=base))
archive = base/"smoke-runtime-v11.zip"
with zipfile.ZipFile(archive) as z:
    assert z.testzip() is None
    z.extractall(out)
print("verified archive",out.name.encode("ascii","backslashreplace"),hashlib.sha256(archive.read_bytes()).hexdigest())
py = out/".venv-runtime/Scripts/python.exe"
subprocess.run(["uv","venv","--python","3.12",str(py.parents[1])],check=True)
subprocess.run(["uv","pip","install","--offline","--index","https://download.pytorch.org/whl/cu130","--index-strategy","unsafe-best-match","--python",str(py),"-r",str(out/"requirements-runtime.txt")],check=True)
(py.parents[1]/"ready").touch()
subprocess.run([str(py),"-c","import importlib.util; assert importlib.util.find_spec('torch') is None"],check=True,cwd=out)
for mode,model in [("moving","candidate"),("stopped","candidate"),("unknown","baseline")]:
    dst = out/("result "+mode)
    subprocess.run(["powershell.exe","-NoProfile","-ExecutionPolicy","Bypass","-File",str(out/"run.ps1"),
                    "-Mode",mode,"-Model",model,"-Output",str(dst)],cwd=base,check=True)
    with av.open(str(dst/"demo.mp4")) as media:
        assert sum(1 for _ in media.decode(video=0))==407
    summary = json.loads((dst/"summary.json").read_text())
    assert summary["processed"]==407 and not summary["dropped"]
    events = (dst/"events.jsonl").read_text().splitlines()
    assert len(events)==summary["events"]
    for row in events:
        raw = (dst/json.loads(row)["media_ref"]).read_bytes()
        assert cv2.imdecode(np.frombuffer(raw,np.uint8),1) is not None
    print("PASS",mode,model,summary,flush=True)

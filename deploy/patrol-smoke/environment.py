"""Windows runtime preflight. Only load the OS copy, never modify the search path."""
import ctypes
import os
from pathlib import Path
import sys

if sys.platform=="win32":
    buffer = ctypes.create_unicode_buffer(32768)
    size = ctypes.windll.kernel32.GetSystemDirectoryW(buffer,len(buffer))
    if 0<size<len(buffer):
        dll = Path(buffer.value)/"msvcp140.dll"
        if dll.is_file():
            try:
                runtime = ctypes.WinDLL(str(dll))
            except OSError as exc:
                print("MSVC preload failed:",exc,file=sys.stderr)
try:
    import onnxruntime as ort
except (ImportError,OSError) as exc:
    raise SystemExit(f"{sys.executable}: ONNX Runtime failed: {exc}. Use isolated CPython 3.12 x64, "
                     "install requirements-runtime.txt and on Windows repair Microsoft VC++ x64 "
                     "https://aka.ms/vs/17/release/vc_redist.x64.exe") from exc

if __name__=="__main__":
    import av,cv2,numpy,psutil
    print(sys.executable,sys.version,ort.__version__,ort.get_available_providers())
    if "CPUExecutionProvider" not in ort.get_available_providers():
        raise SystemExit("Missing CPUExecutionProvider")
    if len(sys.argv)>1:
        from smoke import Detector
        detector = Detector(sys.argv[1])
        detector.session(640)
        print(detector.ids)

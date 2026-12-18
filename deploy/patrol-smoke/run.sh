#!/bin/sh
set -eu
cd "$(dirname "$0")"
if [ ! -x .venv-runtime/bin/python ]; then
    python3 -m venv .venv-runtime
fi
if [ ! -f .venv-runtime/ready ]; then
    .venv-runtime/bin/python -m pip install -r requirements-runtime.txt
    touch .venv-runtime/ready
fi
.venv-runtime/bin/python environment.py "${3:-candidate}"
exec .venv-runtime/bin/python demo.py --input "${1:-samples/demo.mp4}" --mode "${2:-moving}" --model "${3:-candidate}" --out "${4:-runs/playback}" --scan "${5:-off}"

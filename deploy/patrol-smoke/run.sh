#!/bin/sh
set -eu
cd "$(dirname "$0")"
if [ ! -x .venv/bin/python ]; then
    python3 -m venv .venv
    .venv/bin/python -m pip install -r requirements-runtime.txt
fi
exec .venv/bin/python demo.py --input "${1:-samples/demo.mp4}" --mode "${2:-moving}" --model "${3:-baseline}" --out "${4:-runs/playback}"

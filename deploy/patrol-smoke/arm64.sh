#!/bin/sh
set -eu
cd "$(dirname "$0")"
case "$(uname -m)" in aarch64|arm64) ;; *) echo "ARM64 hardware required" >&2; exit 2 ;; esac
mkdir -p logs
uname -a > logs/arm64-host.txt
lscpu >> logs/arm64-host.txt
for model in baseline distill distill-int8; do
    .venv/bin/python benchmark.py --device cpu --model "$model" --input "${1:-samples/demo.mp4}"
done

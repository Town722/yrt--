#!/bin/bash
set -eu
base=$HOME/smoke-review/luna-20261218a
cd "$(dirname "$0")"
src=$PWD
out=$(mktemp -d "$src/run.XXXXXX")
echo "$out"
cd "$out"
export OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1
(
 cd "$base/smoke-runtime-v11"
 taskset -c 6,7 .venv-runtime/bin/python -B -c 'import luna,sys; luna.R=luna.P(sys.argv[1]); luna.run("smoke",duration=20)' "$out"
) >smoke.log 2>&1 &
s=$!
timeout 22s taskset -c 1 "$base/build/vnav_replay" --config "$base/config/default.cfg" --frames "$base/scene" --out "$out/nav" >nav.log 2>&1 &
n=$!
sleep 2
taskset -c 1 python3 "$src/link.py" >stats
wait "$s"
wait "$n" || test "$?" = 124
cat stats

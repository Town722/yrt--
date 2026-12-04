#!/bin/sh
# 在 ECS 上部署改造后的 h264_gateway.py。
# 备份 -> 语法检查 -> 安装 -> 重启 -> 健康检查 -> 失败自动回滚。
set -eu

SRC=${1:-$(dirname "$0")/h264_gateway.py}
DST=/opt/yrt-mobile-gateway/h264_gateway.py
SERVICE=yrt-mobile-gateway.service
STAMP=$(date +%Y%m%d-%H%M%S)
BAK=/var/backups/yrt-h264-gateway-$STAMP.py

[ -f "$SRC" ] || { echo "找不到 $SRC"; exit 1; }
[ -f "$DST" ] || { echo "找不到 $DST"; exit 1; }

python3 - "$SRC" <<'PY' || { echo "语法检查失败，未做任何改动"; exit 1; }
import sys
path = sys.argv[1]
compile(open(path, encoding='utf-8').read(), path, 'exec')
print('语法检查通过')
PY

cp -a "$DST" "$BAK"
echo "已备份 $DST -> $BAK"

install -m 644 "$SRC" "$DST"
systemctl restart "$SERVICE"
sleep 3

healthy=1
python3 - <<'PY' || healthy=0
from urllib.request import urlopen
with urlopen('http://127.0.0.1:8765/health', timeout=3) as response:
    assert response.status == 200, response.status
print('健康检查通过')
PY

if [ "$healthy" -eq 1 ]; then
    echo "部署完成。回滚命令：install -m 644 $BAK $DST && systemctl restart $SERVICE"
else
    echo "健康检查失败，正在回滚"
    install -m 644 "$BAK" "$DST"
    systemctl restart "$SERVICE"
    exit 1
fi

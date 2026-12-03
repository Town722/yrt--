#!/bin/sh
set -eu

source=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
target=/opt/yrt-fusion
service=yrt-fusion-rx.service
config=/etc/yrt-fusion/receive.json

test "$(id -u)" -eq 0
test -f "$target/fusion.py"
test -f "$target/data_link.py"
gps=$(/usr/bin/python3 -B - "$source" "$config" <<'PY'
import json
from pathlib import Path
import sys

folder = Path(sys.argv[1])
for name in ('fusion.py', 'gps_distance.py'):
    path = folder / name
    compile(path.read_bytes(), str(path), 'exec')
sys.path.insert(0, str(folder))
from gps_distance import VEHICLE_GPS
config = json.loads(Path(sys.argv[2]).read_text())
print(config.get('gps_port', VEHICLE_GPS))
PY
)

receiver_pid=$(systemctl show "$service" --property=MainPID --value)
if [ -c "$gps" ]; then
    for pid in $(fuser "$gps" 2>/dev/null || :); do
        if [ "$pid" != "$receiver_pid" ]; then
            echo '车端 GPS 串口仍被占用。请关闭旧版地面站，再运行安装包。' >&2
            exit 1
        fi
    done
fi

backup=$(mktemp -d /var/backups/yrt-gps-XXXXXXXX)
cp -p "$target/fusion.py" "$backup/"
if [ -f "$target/gps_distance.py" ]; then
    cp -p "$target/gps_distance.py" "$backup/"
fi

rollback() {
    status=$?
    trap - EXIT
    if [ "$status" -ne 0 ]; then
        set +e
        cp -p "$backup/fusion.py" "$target/fusion.py"
        if [ -f "$backup/gps_distance.py" ]; then
            cp -p "$backup/gps_distance.py" "$target/gps_distance.py"
        else
            rm -f "$target/gps_distance.py"
        fi
        if systemctl restart "$service" && systemctl is-active --quiet "$service"; then
            printf '更新失败，原接收服务已恢复。备份 %s\n' "$backup" >&2
        else
            printf '更新失败，请检查接收服务。备份 %s\n' "$backup" >&2
        fi
    fi
    exit "$status"
}
trap rollback EXIT
trap 'exit 1' HUP INT TERM
install -m 0644 "$source/gps_distance.py" "$source/fusion.py" "$target/"
systemctl restart "$service"
pid=$(systemctl show "$service" --property=MainPID --value)
sleep 3
systemctl is-active --quiet "$service"
test "$pid" -gt 0
test "$pid" = "$(systemctl show "$service" --property=MainPID --value)"
if [ -c "$gps" ]; then
    owners=$(fuser "$gps" 2>/dev/null || :)
    case " $owners " in
        *" $pid "*) echo '新接收服务已打开 GPS 串口。' ;;
        *) echo '新接收服务尚未打开 GPS 串口，请查看服务日志。' >&2; exit 1 ;;
    esac
else
    printf 'GPS 串口尚未连接，服务会自动重试。%s\n' "$gps"
fi
printf '车端更新完成，接收服务已运行。备份 %s\n' "$backup"

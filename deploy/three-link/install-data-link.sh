#!/bin/sh
set -eu

here=$(CDPATH= cd -- "$(dirname "$0")" && pwd)
fusion=/opt/yrt-fusion
control=/opt/yrt-remote-control
rx=yrt-fusion-rx.service
remote=yrt-remote-control.service
socket=/run/yrt-remote-control/lora.sock

test "$(id -u)" -eq 0
test -d /sys/class/udc/fc000000.usb
test -f "$fusion/fusion.py"
test -f "$control/control_receiver.py"
/usr/bin/python3 -B - "$here" <<'PY'
from pathlib import Path
import sys
import serial
for name in ('fusion.py', 'data_link.py', 'control_receiver.py'):
    path = Path(sys.argv[1]) / name
    compile(path.read_bytes(), str(path), 'exec')
PY

was_rx=$(systemctl is-active "$rx" || :)
was_remote=$(systemctl is-active "$remote" || :)
backup=$(mktemp -d /var/backups/yrt-data-link-XXXXXXXX)
mkdir "$backup/fusion" "$backup/control"
cp -p "$fusion/fusion.py" "$backup/fusion/"
cp -p "$control/control_receiver.py" "$backup/control/"
for item in fusion control; do
    eval 'directory=$'"${item}"
    if test -f "$directory/data_link.py"; then
        cp -p "$directory/data_link.py" "$backup/$item/"
    fi
done

restore() {
    error=$?
    trap - EXIT
    if test "$error" -ne 0; then
        set +e
        systemctl stop "$rx" "$remote"
        cp -p "$backup/fusion/fusion.py" "$fusion/fusion.py"
        cp -p "$backup/control/control_receiver.py" "$control/control_receiver.py"
        for item in fusion control; do
            eval 'directory=$'"${item}"
            if test -f "$backup/$item/data_link.py"; then
                cp -p "$backup/$item/data_link.py" "$directory/data_link.py"
            else
                rm -f "$directory/data_link.py"
            fi
        done
        if test "$was_remote" = active; then systemctl start "$remote"; fi
        if test "$was_rx" = active; then systemctl start "$rx"; fi
        printf 'Installation failed. Backup: %s\n' "$backup" >&2
    fi
    exit "$error"
}
trap restore EXIT

systemctl stop "$rx" "$remote"
install -m 0644 "$here/fusion.py" "$here/data_link.py" "$fusion/"
install -m 0644 "$here/control_receiver.py" "$here/data_link.py" "$control/"
systemctl start "$remote"
systemctl start "$rx"
for _ in 1 2 3 4 5; do
    if test -S "$socket"; then break; fi
    sleep 1
done
test -S "$socket"
systemctl is-active "$remote"
systemctl is-active "$rx"
printf 'YRT data and LoRa control installed. Backup: %s\n' "$backup"

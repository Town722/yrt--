#!/bin/sh
# Dedicated SSH key permits only these three existing, fixed entry points.
case "$SSH_ORIGINAL_COMMAND" in
  yrt-control) exec /usr/bin/python3 /opt/yrt-remote-control/control_receiver.py bridge ;;
  yrt-video) exec /usr/bin/python3 /home/ztl/.local/lib/yrt-camera/vehicle_camera.py bridge ;;
  yrt-health) exec /usr/bin/printf 'yrt-rk-relay-ready\n' ;;
  *) exit 126 ;;
esac

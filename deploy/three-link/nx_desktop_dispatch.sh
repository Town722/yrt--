#!/bin/sh
case "$SSH_ORIGINAL_COMMAND" in
  yrt-control) exec /usr/bin/python3 /home/nx36680001/yrt-relay/nx_forward.py control ;;
  yrt-video) exec /usr/bin/python3 /home/nx36680001/yrt-relay/nx_forward.py video ;;
  *) exit 126 ;;
esac

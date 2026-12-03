# 2026-11-29 LTE unlock trace

The ECS journal shows continuous HTTP 200 responses from the RK3588 vehicle poller. Successful control requests are intentionally omitted by `Handler.log_request`, so ordinary journal output cannot show whether the PC's unlock frame reached the gateway or whether it was returned to the vehicle.

This temporary diagnostic replaces only `control_gateway.py`. It logs unlock state transitions from the PC (`RC trace pc`) and the frame transitions returned to the vehicle (`RC trace vehicle`), including challenge/frame age and whether the PC frame was accepted. It does not log tokens, stick axes, or change control decisions. Installation restarts `yrt-mobile-gateway.service`; the installer makes a timestamped backup and rolls back automatically if the auth health check fails.

On ECS Workbench:

```bash
stage=$(mktemp -d) && tar -xzf /root/YRT-Control-Trace-20261129.tar.gz -C "$stage" && sudo python3 "$stage/deploy/mobile-gateway/install-control-trace.py"
```

With the vehicle safely immobilized, start the desktop's 4G remote link, keep all sticks/triggers neutral, press and release the unlock key once, then stop remote control. Read only trace lines:

```bash
sudo journalctl -u yrt-mobile-gateway.service --since "5 minutes ago" --no-pager | grep 'RC trace'
```

The installer prints the backup directory. Restore it after collecting the trace:

```bash
sudo python3 "$stage/deploy/mobile-gateway/install-control-trace.py" --rollback /var/backups/yrt-control-trace-YYYYMMDD-HHMMSS
```

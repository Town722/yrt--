# 2026-11-29 4G latency, video switching, and unlock follow-up

## Later update: independent control and fast switching

Desktop v37 has independent video and remote-control route selectors and controls; stopping/switching video no longer stops the remote or requires a picture. The previous preview's socket is actively shut down before starting the new preview, bridge shutdown first sends EOF, and a six-second release timeout allows retry. The RK3588 camera files were updated and `yrt-camera.service` restarted as PID 14848; backup `low-latency-bbc0134393b3` was created. A bridge lease asks LTE capture to release the camera and prevents LTE from immediately reacquiring it. These changes still require an actual two-way switching observation with the user; the previous v35 remains running until closed.

The camera's USB descriptors advertise 1280x720 MJPEG at 30 fps. The deployed LTE pipeline stays at 640x480/15 fps for now, but raises H.264 from 320/420 kbit/s to 700/900 kbit/s; 4G performance and perceived quality remain to be measured. The desktop preview now scales images to fit the window. Video display and control are independent, so a failed picture does not automatically stop remote control.

Latest RK3588 control sources match the previously prepared v2 package. The newer v3 package adds a neutral-stick requirement before output resumes after a stale input gap while retaining the unlock latch. A final LTE disconnect frame is always neutral and marked disconnected, although delivery cannot be guaranteed during a network failure. The v3 package is prepared but not installed. Isolated logic checks covered unlocking, stale output neutral, recentering, subsequent input, and explicit disconnect without sending physical control commands.

## Scope

Investigated the Windows ground station and RK3588. The ECS/server was not modified. No motor/drive scaling, original vehicle settings, unlock key mapping, or unlock pulse values were changed. No drive command was sent during this investigation.

## Windows ground station

- v33 fixed a missing `time` import. Follow-up v35 adds deterministic preview teardown and route switching. It is at `D:\YRT\three-link\YRT-ThreeLink-Station-v35.exe`; the desktop shortcut now targets v35. v31–v34 remain available, and `windows.json` was preserved. The application was not launched, so no serial ports or links were opened by the build process.
- The old preview shutdown only set a stop flag. The 4G HTTPS stream was local to the reader thread, so switching routes could leave the gateway viewer/publisher and RK3588 camera lock alive while the next route started. v35 tracks and closes the HTTPS socket, sends EOF/terminates the bridge SSH process, waits for the old reader thread to exit, then starts the selected route. A transient camera-lock conflict is shown as “正在释放上一条图传…” and retried at 200 ms.
- The desktop control loop targets 60 Hz. TCP_NODELAY remains enabled. 4G video reconnect backoff is 200 ms and the socket timeout is 1 second.

## RK3588 camera after reboot

- Before the user rebooted the board, the camera UVC capture thread and two diagnostic `v4l2-ctl --get-fmt-video` processes were stuck in kernel D-state. The diagnostics were started during this investigation; that was my mistake. Reboot cleared the stalled threads and diagnostic processes.
- Latest read-only check: `yrt-camera.service` is active, PID 1881, `NRestarts=0`. Its `v4l2src0` and `mpph264enc` threads are running; the UVC thread is in `do_sys_poll`, not D-state. The Astra camera remains at `/dev/video41`/`/dev/video42`; the 4G modem is on a separate USB bus.
- The staged camera source is loaded by the restarted service. It captures 640x480 MJPEG and produces 640x480 H.264 at 15 fps, 320 kbit/s (420 kbit/s maximum), GOP 5, one-frame leaky queue, TCP_NODELAY, and a 1-second socket timeout. Old samples beyond 300 ms are discarded. The current journal had no `sent=...` entries in the last 20 minutes; this is consistent with no active 4G viewer and does not alone prove a camera failure.

## 4G unlock behavior

- Root cause in the local receiver logic: when a control frame arrived after its 450 ms freshness deadline, `FreeDrive.update()` reset both output and `armed`. A brief LTE gap could therefore revoke the unlock latch.
- Updated `FreeDrive` behavior: a stale frame still makes HID output neutral, but no longer clears `armed`. A disconnected controller, USB loss, control-owner/session change, or explicit Stop still disarms. The LTE desktop now sends a final disconnected neutral frame on Stop, matching the Wi-Fi shutdown behavior.
- The vehicle state is reported as `armed_stale` during a brief stale interval: the latch remains set while output is neutral. This avoids presenting a temporary packet gap as an actual relock.
- The 450 ms freshness limit remains in place. Axis/trigger mapping and unlock pulse are unchanged.
- The rebuilt RK3588 update package is `C:\Users\29376\Downloads\YRT-install-Low-Latency-Control-RK3588-20261129-v2.pyz`. The root-owned service still runs its previous source; source hashes do not match the new local package. Installation requires disconnecting the RK3588-to-chassis USB cable, entering the board sudo password, and reconnecting the cable after success. This update has not been installed yet.
- The prepared lower-latency receiver also removes the 15 ms active-heartbeat wait, retries LTE after 250 ms, checks inactive heartbeat every 100 ms, reduces bridge polling from 25 ms to 8 ms, and repeats identical HID reports at 125 Hz. It does not change input values.

## LTE measurements from the previous investigation

Read-only HTTPS requests from RK3588 over LTE measured about 390 ms for the first TCP/TLS connection and about 83–101 ms per request/response on a persistent HTTP/1.1 connection. From the PC, persistent request/response was about 29–31 ms. A fresh connection cost about 377–455 ms. Prior control traces showed challenge age median 337–354 ms, max 416–449 ms, and about 13 accepted frames/s. This is consistent with multi-step control relay plus scheduling delay; video is a one-way long-lived stream. The HTTP front-end was keep-alive in the probe; server-side timing remains uninvestigated as requested.

## Current status

- Desktop: v35 is built and the shortcut points to it. It still needs the user to launch it and judge the route-switch behavior.
- Camera: reboot cleared the UVC D-state; the restarted H.264 pipeline is active. No current 4G viewer send activity was observed during the latest 20-minute log window.
- 4G control: the unlock-latch fix and prepared latency improvements are in the local package, but have not been installed on the root-owned RK3588 service.
- ECS/server: unchanged.

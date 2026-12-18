# RK3588 IPC prototype: 2 smoke workers + navigation + controller

This is a short Linux userspace prototype for task-priority CPU allocation and process-to-process command exchange on the RK3588 board. It is **not** hardware AMP/RPMsg validation: the current board image has no enabled remoteproc endpoint or `/dev/rpmsg*` device, and the test uses synthetic playback/input data rather than a live camera or vehicle.

## Captured run

- Original result directory: `run.Y59jFS/`
- IPC loop: 1,500 messages at a nominal 100 Hz.
- IPC latency: mean 516.56 us, P99 1,485.17 us, max 4,784.5 us; 0 samples exceeded 10 ms.
- The receiver rejects stale commands and returns a zero command in the invalid-command check.
- Navigation timing: P95 18.42 ms over 338 samples; one sample exceeded 50 ms.
- Smoke pipeline: 97 output rows. CPU affinity in the run script assigns smoke workers to CPUs 6-7, navigation to CPU 1, and the controller to CPU 2.
- `amp-board.txt` records the kernel/config/device-tree observations from the same board image.

These numbers describe this captured prototype run only. They do not establish real-time guarantees, hardware inter-core messaging, smoke recognition accuracy, live-camera throughput, motor control, or readiness for deployment. No motor was operated and network settings were not changed for this test.

## Files

- `link.py`: shared-memory dual-process IPC simulation and stale-command check.
- `run.sh`: launcher and CPU affinity setup for the board-side smoke/navigation/controller prototype.
- `run.Y59jFS/`: captured CSVs, summaries, and smoke event artifacts.
- `amp-board.txt`: board/kernel/AMP/RPMsg capability observations.

The launcher expects the existing smoke runtime at `$HOME/smoke-review/luna-20261218a`; copy the runtime to that path on the board before rerunning. Preserve the original environment and report any differences in a new run directory.

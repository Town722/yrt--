"""Drive timed forward/turn pulses through the NX chassis service for calibration."""

import argparse
import signal
import sys
import time

from auto_client import AutoClient, DEFAULT_SOCKET

RATE = 0.05


def parse_plan(text):
    plan = []
    for part in text.split(','):
        part = part.strip()
        if not part:
            continue
        forward, separator, seconds = part.partition(':')
        if not separator:
            raise ValueError('Each segment looks like 0.15:3')
        plan.append((float(forward), float(seconds)))
    if not plan:
        raise ValueError('Empty plan')
    return plan


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--plan', required=True,
                        help='comma separated forward:seconds, for example 0.10:3,0.15:3')
    parser.add_argument('--turn', type=float, default=0.0)
    parser.add_argument('--pause', type=float, default=2.0)
    parser.add_argument('--socket', default=DEFAULT_SOCKET)
    args = parser.parse_args()
    plan = parse_plan(args.plan)
    client = AutoClient(args.socket)
    stop = []

    def end(*_):
        stop.append(True)

    signal.signal(signal.SIGINT, end)
    signal.signal(signal.SIGTERM, end)
    print('PROBE plan={} turn={:+.2f} pause={:.1f}s'.format(plan, args.turn, args.pause), flush=True)
    print('PROBE keep the gamepad centred: any stick movement takes the car back', flush=True)
    client.arm()
    try:
        for forward, seconds in plan:
            print('PULSE_START forward={:.2f} turn={:+.2f} seconds={:.2f} wall={}'.format(
                forward, args.turn, seconds, time.strftime('%H:%M:%S')), flush=True)
            end_at = time.monotonic() + seconds
            while time.monotonic() < end_at and not stop:
                client.send(forward, args.turn)
                time.sleep(RATE)
            client.send(0.0, 0.0)
            print('PULSE_END forward={:.2f} wall={}'.format(forward, time.strftime('%H:%M:%S')),
                  flush=True)
            end_at = time.monotonic() + args.pause
            while time.monotonic() < end_at and not stop:
                client.send(0.0, 0.0)
                time.sleep(RATE)
    finally:
        client.send(0.0, 0.0)
        client.close()
        print('PROBE released', flush=True)
    return 0


if __name__ == '__main__':
    sys.exit(main())

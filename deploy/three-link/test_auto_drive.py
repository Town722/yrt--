"""Self-check for the automatic drive arbitration."""

import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import auto_drive

AXES = struct.Struct('<4h')
SESSION = 'a' * 32


def check(label, condition):
    print('{} {}'.format('PASS' if condition else 'FAIL', label))
    if not condition:
        raise SystemExit(1)


def human(forward=0, turn=0, unlock=False, trigger=0):
    report = bytearray(auto_drive.NEUTRAL)
    if unlock:
        report[2] = 0x10
    report[4] = trigger
    AXES.pack_into(report, 6, 0, int(forward * 32767), int(turn * 32767), 0)
    return bytes(report)


def command(auto, now, sequence, forward=0.2, turn=0.1):
    return auto.apply({'session': SESSION, 'seq': sequence, 'forward': forward,
                       'turn': turn, 'ttl_ms': 300}, now)


def main():
    auto = auto_drive.AutoDrive()
    check('idle produces nothing', auto.report(1.0) is None)
    check('command before arm ignored', not command(auto, 0.5, 1))
    check('arm accepted', auto.arm(SESSION, 1.0))
    check('first command accepted', command(auto, 1.1, 1))
    report = auto.report(1.1)
    axes = AXES.unpack_from(report, 6)
    check('forward encoded', abs(axes[1] - 6553) <= 1)
    check('turn encoded', abs(axes[2] - 3277) <= 1)
    check('expires after ttl', auto.report(1.5) is None)
    check('stale sequence ignored', not command(auto, 1.2, 1))
    check('new sequence accepted', command(auto, 1.2, 2))

    auto2 = auto_drive.AutoDrive()
    auto2.arm(SESSION, 0.0)
    auto2.apply({'session': SESSION, 'seq': 1, 'forward': -0.5, 'turn': 3.0}, 0.1)
    negative = AXES.unpack_from(auto2.report(0.1), 6)
    check('reverse clamped to zero', negative[1] == 0)
    check('turn clamped', negative[2] == 32767)

    auto3 = auto_drive.AutoDrive()
    auto3.arm(SESSION, 0.0)
    auto3.apply({'session': SESSION, 'seq': 1, 'forward': 0.2, 'turn': 0.0}, 0.1)
    auto3.observe_human(human(unlock=True), True, 0.1)
    check('Start press alone is still neutral', auto3.report(0.1) is not None)
    auto3.observe_human(human(forward=0.5), True, 0.12)
    check('human stick disarms', auto3.report(0.12) is None)
    check('lockout blocks rearm', not auto3.arm(SESSION, 0.5))
    check('lockout still silent', auto3.report(0.9) is None)

    auto4 = auto_drive.AutoDrive()
    auto4.arm(SESSION, 0.0)
    auto4.apply({'session': SESSION, 'seq': 1, 'forward': 0.2, 'turn': 0.0}, 0.1)
    auto4.observe_human(human(forward=0.0), True, 0.2)
    check('centred human keeps automatic drive', auto4.report(0.2) is not None)

    print('ALL PASS')


if __name__ == '__main__':
    main()

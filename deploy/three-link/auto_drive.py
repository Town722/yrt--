"""Automatic drive reports for the NX chassis gadget, with human override.

The chassis only accepts the Flydigi HID reports handled by nx_chassis_usb.py.
This module adds a second, explicitly armed source for those reports. Human
stick input always wins and permanently disarms the automatic source.
"""

import struct

NEUTRAL = b'\x00\x14' + bytes(18)
AXES = struct.Struct('<4h')
DEADBAND = 4096
MAX_TTL = 0.35        # longest a single automatic command may stay valid
ARM_WINDOW = 8.0      # an armed session survives this long without commands
HUMAN_LOCKOUT = 1.0   # no automatic output for this long after human input


def encode(forward, turn):
    """Build the 20-byte report. Forward is clamped to 0: the car never reverses."""
    report = bytearray(NEUTRAL)
    AXES.pack_into(report, 6,
                   0,
                   int(round(max(0.0, min(1.0, forward)) * 32767)),
                   int(round(max(-1.0, min(1.0, turn)) * 32767)),
                   0)
    return bytes(report)


def neutral(report):
    """True when the human report has centred sticks and released triggers."""
    if not report or len(report) < 14:
        return True
    return all(abs(value) <= DEADBAND for value in AXES.unpack_from(report, 6)) \
        and max(report[4:6]) <= 8


class AutoDrive(object):
    def __init__(self):
        self.session = None
        self.armed_until = 0.0
        self.expires = 0.0
        self.sequence = 0
        self.forward = 0.0
        self.turn = 0.0
        self.lockout_until = 0.0

    def arm(self, session, now):
        if not isinstance(session, str) or len(session) != 32:
            return False
        if now < self.lockout_until:
            return False
        self.session = session
        self.armed_until = now + ARM_WINDOW
        self.expires = 0.0
        self.sequence = 0
        self.forward = self.turn = 0.0
        return True

    def disarm(self):
        self.session = None
        self.expires = 0.0
        self.forward = self.turn = 0.0

    def observe_human(self, report, fresh, now):
        """Any fresh non-neutral human report takes the car back."""
        if fresh and report is not None and not neutral(report):
            self.disarm()
            self.lockout_until = now + HUMAN_LOCKOUT

    def apply(self, message, now):
        if self.session is None or now > self.armed_until or now < self.lockout_until:
            return False
        if message.get('session') != self.session:
            return False
        sequence = message.get('seq')
        if not isinstance(sequence, int) or sequence <= self.sequence:
            return False
        ttl = message.get('ttl_ms', 300)
        if not isinstance(ttl, (int, float)) or ttl <= 0:
            return False
        try:
            forward = float(message.get('forward', 0.0))
            turn = float(message.get('turn', 0.0))
        except (TypeError, ValueError):
            return False
        self.sequence = sequence
        self.forward = max(0.0, min(1.0, forward))
        self.turn = max(-1.0, min(1.0, turn))
        self.expires = now + min(MAX_TTL, ttl / 1000.0)
        self.armed_until = max(self.armed_until, now + 1.0)
        return True

    def report(self, now):
        if self.session is None or now >= self.expires or now < self.lockout_until:
            return None
        return encode(self.forward, self.turn)

    def state(self, now):
        if self.session is None:
            return 'off'
        if now < self.lockout_until:
            return 'human'
        if now >= self.expires:
            return 'stale'
        return 'auto'

"""Pick the nearest pair of legs and turn distance/offset into a slow follow command.

This module stays free of OpenCV and NumPy so the same file runs on the NX
(Python 3.6) and on the workstation. All constants are stick fractions of the
Flydigi report that the chassis already accepts; full stick is not a speed in
metres per second until it is measured on the bench.
"""

TARGET_MM = 2000          # preferred distance to the nearest legs
TOO_CLOSE_MM = 1700       # closer than this: no forward command at all
RESUME_MM = 2200          # farther than this: start closing the gap again
DEPTH_CLUSTER_MM = 300    # legs within this depth belong to the same person
OBSTACLE_MM = 1200        # anything closer than this inside the ROI stops the car

MAX_FORWARD = 0.25        # fraction of full forward stick
MIN_FORWARD = 0.07        # smallest command that still moves the car
FORWARD_PER_M = 0.22      # extra stick per metre beyond RESUME_MM
MAX_TURN = 0.35
TURN_DEADBAND = 0.06      # normalised horizontal offset ignored as "straight"
TURN_PER_OFFSET = 1.8
SLEW_PER_S = 1.2          # maximum change of any stick per second
HOLD_LOST_S = 0.30        # keep the previous zero for brief detection gaps
REACQUIRE_FRAMES = 2      # valid frames required before driving again


def select_nearest(distances, boxes, width=1280, cluster_mm=DEPTH_CLUSTER_MM):
    """Return (indices, distance_mm, offset, box) for the nearest leg cluster.

    ``distances`` holds per-detection millimetres or None; ``boxes`` holds
    (x0, y0, x1, y1) pixels. Other people in the frame are ignored.
    """
    valid = [(index, value) for index, value in enumerate(distances) if value]
    if not valid:
        return None
    nearest = min(value for _, value in valid)
    indices = [index for index, value in valid if value <= nearest + cluster_mm]
    x0 = min(boxes[index][0] for index in indices)
    y0 = min(boxes[index][1] for index in indices)
    x1 = max(boxes[index][2] for index in indices)
    y1 = max(boxes[index][3] for index in indices)
    offset = (x0 + x1) / 2.0 / width * 2.0 - 1.0
    return indices, nearest, offset, (x0, y0, x1, y1)


def _slew(previous, target, dt):
    limit = SLEW_PER_S * dt
    return max(previous - limit, min(previous + limit, target))


class FollowController(object):
    """Distance and lateral offset in, slow forward/turn stick out."""

    def __init__(self):
        self.forward = 0.0
        self.turn = 0.0
        self.distance = None
        self.offset = None
        self.misses = 0
        self.acquire = REACQUIRE_FRAMES
        self.last_valid = None
        self.state = 'waiting'

    def _zero(self, dt, state):
        self.forward = _slew(self.forward, 0.0, dt)
        self.turn = _slew(self.turn, 0.0, dt)
        self.state = state
        return self.report()

    def report(self):
        return {'forward': round(self.forward, 3), 'turn': round(self.turn, 3),
                'state': self.state, 'distance_mm': self.distance,
                'offset': None if self.offset is None else round(self.offset, 3)}

    def update(self, distance_mm, offset, closer_mm, now):
        dt = 0.0 if self.last_valid is None else max(0.0, min(0.5, now - self.last_valid))
        self.last_valid = now
        if distance_mm is None:
            self.distance, self.offset = None, None
            self.misses += 1
            self.acquire = REACQUIRE_FRAMES
            state = 'target_lost' if self.misses >= 2 else 'holding'
            return self._zero(dt, state)
        self.misses = 0
        self.distance, self.offset = distance_mm, offset
        if self.acquire > 0:
            self.acquire -= 1
            return self._zero(dt, 'reacquiring')

        if closer_mm is not None and closer_mm < OBSTACLE_MM:
            self.forward = _slew(self.forward, 0.0, dt)
            self.turn = _slew(self.turn, 0.0, dt)
            self.state = 'obstacle'
            return self.report()

        if distance_mm < TOO_CLOSE_MM:
            desired_forward = 0.0
            self.state = 'too_close'
        elif distance_mm <= RESUME_MM:
            desired_forward = 0.0
            self.state = 'holding'
        else:
            gap = (distance_mm - RESUME_MM) / 1000.0
            desired_forward = min(MAX_FORWARD, max(MIN_FORWARD, FORWARD_PER_M * gap))
            self.state = 'approach'

        error = abs(offset) - TURN_DEADBAND
        desired_turn = 0.0
        if error > 0:
            desired_turn = max(-MAX_TURN, min(MAX_TURN, offset * TURN_PER_OFFSET))
        self.forward = _slew(self.forward, desired_forward, dt)
        self.turn = _slew(self.turn, desired_turn, dt)
        return self.report()

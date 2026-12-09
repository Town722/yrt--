"""Self-check for the nearest-leg selection and the shadow follow law."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from follow_control import FollowController, select_nearest


def check(label, condition):
    print('{} {}'.format('PASS' if condition else 'FAIL', label))
    if not condition:
        raise SystemExit(1)


def main():
    indices, distance, offset, box = select_nearest(
        [3200, 2050, 2180],
        [(100, 300, 200, 700), (600, 300, 700, 700), (760, 300, 860, 700)])
    check('nearest pair merged', indices == [1, 2] and distance == 2050)
    check('offset from merged box', abs(offset - 0.1406) < 0.001)

    controller = FollowController()
    now = 0.0
    command = controller.update(3000, 0.0, None, now)
    check('first frame only reacquires', command['forward'] == 0.0 and command['state'] == 'reacquiring')
    now += 0.12
    controller.update(3000, 0.0, None, now)
    now += 0.12
    command = controller.update(3000, 0.0, None, now)
    check('far target moves forward', command['forward'] > 0 and command['state'] == 'approach')
    check('slew limited', command['forward'] <= 1.2 * 0.24 + 0.001)

    now += 0.12
    command = controller.update(2000, 0.0, None, now)
    check('inside band holds still', command['forward'] == 0.0 and command['state'] == 'holding')

    now += 0.12
    command = controller.update(1400, 0.0, None, now)
    check('too close never reverses', command['forward'] == 0.0 and command['state'] == 'too_close')

    now += 0.12
    command = controller.update(2000, 0.5, None, now)
    check('offset steers right', command['turn'] > 0)

    now += 0.12
    command = controller.update(3000, 0.0, 900, now)
    check('closer foreground stops', command['forward'] == 0.0 and command['state'] == 'obstacle')

    now += 0.12
    command = controller.update(None, None, None, now)
    check('lost target stops', command['forward'] == 0.0)
    now += 0.12
    command = controller.update(None, None, None, now)
    check('lost target reported', command['state'] == 'target_lost')

    print('ALL PASS')


if __name__ == '__main__':
    main()

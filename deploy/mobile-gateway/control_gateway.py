"""Relay the freshest PC input and vehicle challenge. No commands are queued."""

from collections import deque
import json
import threading
import time

from control_protocol import LIMIT, LTE_MAX_AGE, PREFIX, identifier, valid_frame


condition = threading.Condition()
challenges = deque(maxlen=32)
latest = None
status = None
pc_seen = -10
viewers = 0


def watch_vehicle(handler):
    global viewers
    with condition:
        busy = viewers >= 2
        if not busy:
            viewers += 1
        previous = latest
    if busy:
        return handler.send_json(429, {'error': 'too many vehicle control streams'})
    try:
        handler.close_connection = True
        handler.connection.settimeout(1)
        handler.send_response(200)
        handler.send_header('Content-Type', 'application/octet-stream')
        handler.send_header('Cache-Control', 'no-store')
        handler.send_header('X-Accel-Buffering', 'no')
        handler.send_header('Connection', 'close')
        handler.end_headers()
        packet = b'{}\n'
        while True:
            handler.wfile.write(packet)
            handler.wfile.flush()
            with condition:
                condition.wait_for(lambda: latest is not None and latest is not previous, 0.20)
                current = latest
                if (current is None or current is previous
                        or time.monotonic() - current[2] >= LTE_MAX_AGE):
                    packet = b'{}\n'
                else:
                    packet = json.dumps({'nonce': current[0], 'frame': current[1]},
                                        separators=(',', ':')).encode('ascii') + b'\n'
                previous = current
    except OSError:
        pass
    finally:
        with condition:
            viewers -= 1


def handle_control(handler, route, authorized, method='POST'):
    global latest, status, pc_seen
    endpoint = route.path.removeprefix(PREFIX)
    if method == 'GET':
        if endpoint != 'vehicle-stream':
            return handler.send_json(404, {'error': 'unknown control route'})
        if not authorized(handler, 'vehicle'):
            return handler.send_json(401, {'error': 'unauthorized'})
        return watch_vehicle(handler)
    if endpoint not in ('pc', 'vehicle', 'vehicle-heartbeat'):
        return handler.send_json(404, {'error': 'unknown control route'})
    role = 'pc' if endpoint == 'pc' else 'vehicle'
    if not authorized(handler, role):
        handler.close_connection = True
        return handler.send_json(401, {'error': 'unauthorized'})
    try:
        if not 1 <= int(handler.headers.get('Content-Length', 0)) <= LIMIT:
            handler.close_connection = True
            raise ValueError
        body = handler.read_json()
        nonce = body.get('nonce')
        if role == 'vehicle':
            if not identifier(nonce) or not isinstance(body.get('state'), str):
                raise ValueError
        elif nonce is not None and (not identifier(nonce) or not valid_frame(body.get('frame'))):
            raise ValueError
    except (ValueError, TypeError):
        return handler.send_json(400, {'error': 'invalid control message'})

    with condition:
        now = time.monotonic()
        while challenges and now - challenges[0][1] >= LTE_MAX_AGE:
            challenges.popleft()
        if latest is not None and now - latest[2] >= LTE_MAX_AGE:
            latest = None
        if role == 'vehicle':
            challenges.append((nonce, now))
            status = body['state'][:32], now
            reply = {'active': now - pc_seen < 1}
            if endpoint == 'vehicle':
                if reply['active']:
                    condition.wait_for(lambda: latest is not None and latest[2] >= now, 0.12)
                if latest and time.monotonic() - latest[2] < LTE_MAX_AGE:
                    reply.update(nonce=latest[0], frame=latest[1])
        else:
            pc_seen = now
            if nonce is not None and any(candidate == nonce for candidate, _ in challenges):
                frame = body['frame']
                if (latest is None or (frame['session'] == latest[1]['session']
                                       and frame['seq'] > latest[1]['seq'])):
                    latest = nonce, frame, now
                    condition.notify_all()
            reply = {'nonce': challenges[-1][0] if challenges else None,
                     'state': status[0] if status and now - status[1] < LTE_MAX_AGE else 'offline'}
    return handler.send_json(200, reply)

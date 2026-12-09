"""Arm and stream automatic drive commands to the NX chassis service."""

import json
import secrets
import socket

DEFAULT_SOCKET = '/run/yrt-nx-chassis/auto.sock'


class AutoClient(object):
    def __init__(self, path=DEFAULT_SOCKET, ttl_ms=300):
        self.path = str(path)
        self.ttl_ms = int(ttl_ms)
        self.session = secrets.token_hex(16)
        self.sequence = 0
        self.sock = socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM)

    def _send(self, message):
        self.sock.sendto(json.dumps(message).encode('utf-8'), self.path)

    def arm(self):
        self._send({'session': self.session, 'arm': True})

    def send(self, forward, turn):
        self.sequence += 1
        self._send({'session': self.session, 'seq': self.sequence,
                    'forward': float(forward), 'turn': float(turn),
                    'ttl_ms': self.ttl_ms})

    def release(self):
        self._send({'session': self.session, 'arm': False})

    def close(self):
        self.release()
        self.sock.close()

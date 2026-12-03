#!/usr/bin/env python3
"""Loopback-only TCP relay to the RK3588 SSH service; carries encrypted bytes."""
import argparse
import select
import socket
import socketserver


class Relay(socketserver.BaseRequestHandler):
    def handle(self):
        try:
            with socket.create_connection((self.server.target, self.server.port), timeout=3) as upstream:
                self.request.setblocking(False)
                upstream.setblocking(False)
                peers = {self.request: upstream, upstream: self.request}
                buffers = {self.request: bytearray(), upstream: bytearray()}
                eof = set()
                shutdown = set()
                while True:
                    for source in eof:
                        target = peers[source]
                        if not buffers[target] and target not in shutdown:
                            target.shutdown(socket.SHUT_WR)
                            shutdown.add(target)
                    if len(eof) == 2 and not any(buffers.values()):
                        return
                    readable = [s for s in peers if s not in eof and len(buffers[peers[s]]) < 262144]
                    writable = [s for s in peers if buffers[s]]
                    ready, writes, _ = select.select(readable, writable, [], 30)
                    for source in ready:
                        try:
                            data = source.recv(65536)
                        except (BlockingIOError, InterruptedError):
                            continue
                        if not data:
                            eof.add(source)
                            continue
                        buffers[peers[source]].extend(data)
                    for target in writes:
                        try:
                            sent = target.send(buffers[target])
                        except (BlockingIOError, InterruptedError):
                            continue
                        if not sent:
                            return
                        del buffers[target][:sent]
        except (OSError, ValueError):
            return


class Server(socketserver.ThreadingTCPServer):
    allow_reuse_address = True
    daemon_threads = True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--target', default='192.168.137.246')
    parser.add_argument('--target-port', type=int, default=22)
    parser.add_argument('--listen-port', type=int, default=22246)
    args = parser.parse_args()
    with Server(('127.0.0.1', args.listen_port), Relay) as server:
        server.target, server.port = args.target, args.target_port
        server.serve_forever(poll_interval=0.25)


if __name__ == '__main__':
    main()

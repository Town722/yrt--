"""Authenticated desktop-to-NX entry points for the temporary relay."""
import ipaddress
from pathlib import Path


def command(ssh, config, mode):
    if mode not in ('video', 'control'):
        raise ValueError('无效的 NX 转发模式')
    host = str(ipaddress.IPv4Address(config.get('nx_host', '192.168.55.1')))
    keys = Path.home() / '.ssh'
    key = keys / 'id_ed25519_yrt_nx_relay_v2'
    known = keys / 'known_hosts_yrt_nx'
    if not key.is_file() or not known.is_file():
        raise OSError('NX 转发身份未配置，请先完成 NX 配对')
    return [ssh, '-T', '-o', 'BatchMode=yes', '-o', 'IdentitiesOnly=yes',
            '-o', 'StrictHostKeyChecking=yes', '-o', 'ConnectTimeout=4',
            '-o', 'ServerAliveInterval=2', '-o', 'ServerAliveCountMax=2',
            '-o', 'UserKnownHostsFile=' + str(known), '-i', str(key),
            'nx36680001@' + host, 'yrt-' + mode]

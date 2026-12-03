"""NMEA fixes and distance for the three-link experiment logs."""

from bisect import bisect_right
from datetime import datetime, timezone
import json
import math
import threading
import time

import serial
from serial.tools import list_ports


MAX_FIX_AGE_NS = 3_000_000_000
VEHICLE_GPS = '/dev/serial/by-id/usb-1a86_USB_Single_Serial_5B0B031162-if00'
GROUND_GPS_SERIAL = '5B0B032217'


def coordinate(value, hemisphere, positive, negative, digits, limit):
    degrees = int(value[:digits])
    minutes = float(value[digits:])
    result = degrees + minutes / 60
    if hemisphere not in (positive, negative) or not 0 <= minutes < 60 or not 0 <= result <= limit:
        raise ValueError('invalid NMEA coordinate')
    return -result if hemisphere == negative else result


def parse_rmc(line):
    try:
        body, checksum = line.strip()[1:].split(b'*', 1)
        check = 0
        for byte in body:
            check ^= byte
        if not line.startswith(b'$') or len(checksum) != 2 or check != int(checksum, 16):
            return None
        fields = body.decode('ascii').split(',')
        if len(fields[0]) != 5 or fields[0][2:] != 'RMC' or fields[2] != 'A':
            return None
        date, clock = fields[9], fields[1]
        seconds, _, fraction = clock.partition('.')
        if len(date) != 6 or len(seconds) != 6 or (fraction and not fraction.isdigit()):
            return None
        utc = datetime.strptime(date + seconds, '%d%m%y%H%M%S').replace(tzinfo=timezone.utc)
        fix_time = int(utc.timestamp()) * 1_000_000_000 + int(fraction[:9].ljust(9, '0'))
        return {
            'utc_ns': fix_time,
            'lat': coordinate(fields[3], fields[4], 'N', 'S', 2, 90),
            'lon': coordinate(fields[5], fields[6], 'E', 'W', 3, 180),
        }
    except (ValueError, IndexError):
        return None


class GpsReader:
    def __init__(self, find_port, on_fix=None, on_error=None):
        self.find_port = find_port
        self.on_fix = on_fix
        self.on_error = on_error
        self.stop = threading.Event()
        self.latest = None
        self.worker = threading.Thread(target=self.read, daemon=True)
        self.worker.start()

    def read(self):
        while not self.stop.is_set():
            try:
                port = serial.Serial(baudrate=9600, timeout=0.5)
                port.port = self.find_port()
                port.dtr = port.rts = False
                with port:
                    while not self.stop.is_set():
                        line = port.read_until(size=256)
                        if line.startswith(b'$') and line[3:7] == b'RMC,':
                            fix = parse_rmc(line)
                            now = time.monotonic_ns()
                            if fix is None:
                                self.latest = None
                            elif self.latest is None or self.latest[0]['utc_ns'] != fix['utc_ns']:
                                self.latest = (fix, now)
                                if self.on_fix:
                                    self.on_fix(fix)
            except OSError as error:
                self.latest = None
                if self.on_error:
                    self.on_error(error)
                self.stop.wait(3)

    def at(self, now):
        latest = self.latest
        if latest is not None:
            fix, received = latest
            age = now - received
            if 0 <= age <= MAX_FIX_AGE_NS:
                return dict(fix, age_ns=age)
        return None

    def close(self):
        self.stop.set()


class GroundGpsLog:
    def __init__(self, serial_number=GROUND_GPS_SERIAL):
        self.serial_number = serial_number
        self.lock = threading.Lock()
        self.file = None
        self.error = None
        self.reader = GpsReader(self.find_port, self.record)

    def find_port(self):
        for port in list_ports.comports():
            if (port.vid, port.pid, port.serial_number) == (0x1a86, 0x55d4, self.serial_number):
                return port.device
        raise OSError('ground GPS unavailable')

    def begin(self, path):
        with self.lock:
            self.error = None
            try:
                self.file = path.open('a', encoding='utf-8', buffering=1)
                fix = self.reader.at(time.monotonic_ns())
                if fix is not None:
                    self.write(fix)
            except OSError as error:
                self.error = str(error)
            return self.error

    def write(self, fix):
        self.file.write(json.dumps(fix, separators=(',', ':')) + '\n')

    def record(self, fix):
        with self.lock:
            if self.file is not None:
                try:
                    self.write(fix)
                except OSError as error:
                    self.error = str(error)

    def end(self):
        with self.lock:
            if self.file is not None:
                file, self.file = self.file, None
                try:
                    file.close()
                except OSError as error:
                    self.error = str(error)
            return self.error

    def close(self):
        self.reader.close()
        self.end()


def ground_track(path):
    samples = {}
    if path.is_file():
        with path.open(encoding='utf-8') as file:
            for line in file:
                try:
                    fix = json.loads(line)
                    if isinstance(fix['utc_ns'], int):
                        samples[fix['utc_ns']] = fix
                except (ValueError, KeyError, TypeError):
                    continue
    return sorted(samples), samples


def distance_at(vehicle, track):
    times, samples = track
    try:
        age = vehicle['age_ns']
        utc = vehicle['utc_ns']
        if not isinstance(utc, int) or not isinstance(age, int) or not 0 <= age <= MAX_FIX_AGE_NS:
            return None
        arrival = utc + age
        index = bisect_right(times, arrival) - 1
        if index < 0 or arrival - times[index] > MAX_FIX_AGE_NS:
            return None
        ground = samples[times[index]]
        lat1, lon1, lat2, lon2 = (ground['lat'], ground['lon'], vehicle['lat'], vehicle['lon'])
        if not all(math.isfinite(value) and abs(value) <= limit
                   for value, limit in zip((lat1, lon1, lat2, lon2), (90, 180, 90, 180))):
            return None
    except (KeyError, TypeError, OverflowError):
        return None
    lat1, lon1, lat2, lon2 = map(math.radians, (lat1, lon1, lat2, lon2))
    a = math.sin((lat2 - lat1) / 2) ** 2
    a += math.cos(lat1) * math.cos(lat2) * math.sin((lon2 - lon1) / 2) ** 2
    return round(12_742_000 * math.asin(min(1, math.sqrt(a))), 2)

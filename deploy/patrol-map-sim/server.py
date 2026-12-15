import argparse
import csv
import io
import json
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import urlsplit

from planner import plan
import amap_api
import threading
area_lock = threading.Lock()

WEB = Path(__file__).parent / "web"
TYPES = {".html": "text/html", ".css": "text/css", ".mjs": "text/javascript",
         ".svg": "image/svg+xml", ".json": "application/json"}


def parse_csv(text):
    reader = csv.DictReader(io.StringIO(text.lstrip("\ufeff")), strict=True)
    fields = reader.fieldnames or []
    if not {"t_ns", "valid", "e", "n"} <= set(fields) or len(fields) != len(set(fields)):
        raise ValueError("缺少 t_ns、valid、e、n 或存在重复表头")
    keep = set(fields) & {"t_ns", "valid", "e", "n", "heading_valid", "psi", "truth_e",
                          "truth_n", "source_version", "crs", "origin_lat", "origin_lon"}
    rows = []
    for row in reader:
        if None in row or None in row.values() or len(rows) >= 30000:
            raise ValueError("CSV 列数不匹配或超过 30000 行")
        rows.append({key: row[key].strip() for key in keep})
    return rows


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, body, status=200, mime="application/json"):
        if not isinstance(body, bytes):
            body = json.dumps(body, ensure_ascii=False, allow_nan=False).encode()
        self.send_response(status)
        self.send_header("Content-Type", mime + "; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        if urlsplit(self.path).path == "/campus.html":
            self.send_header("Content-Security-Policy", "default-src 'self' https://*.amap.com https://*.autonavi.com blob: data:; script-src 'self' https://*.amap.com 'unsafe-eval' 'unsafe-inline' blob:; style-src 'self' 'unsafe-inline' https://*.amap.com; frame-ancestors 'none'")
        else:
            self.send_header("Content-Security-Policy", "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'")
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path.startswith(("/amap/", "/_AMapService/")):
            return amap_api.handle(self)
        name = urlsplit(self.path).path.lstrip("/") or "index.html"
        if name not in {p.name for p in WEB.iterdir() if p.suffix in TYPES}:
            return self.reply({}, 404)
        path = WEB / name
        self.reply(path.read_bytes(), mime=TYPES[path.suffix])

    def do_POST(self):
        if self.path not in ("/plan", "/replay", "/area") or self.headers.get_content_type() != "application/json":
            return self.reply({}, 400)
        try:
            size = int(self.headers["Content-Length"])
            if not 0 < size <= 2_000_000:
                raise ValueError("文件过大")
            request = json.loads(self.rfile.read(size))
            if self.path == "/area":
                host = '127.0.0.1:' + str(self.server.server_port)
                if (self.headers.get("Host") != host or self.headers.get("Origin") != "http://"+host
                        or self.headers.get("X-Patrol") != "campus"):
                    return self.reply({},403)
                if not area_lock.acquire(blocking=False):
                    return self.reply(dict(error="上次规划还在进行，请稍后再试"),429)
                try:
                    from area import patrol
                    return self.reply(patrol(request))
                except ImportError:
                    return self.reply(dict(error="请安装 requirements.txt 中的依赖"),503)
                except OSError:
                    return self.reply(dict(error="高德连接失败，请重试"),502)
                finally:
                    area_lock.release()
            if self.path == "/replay":
                return self.reply(parse_csv(request["text"]))
            self.reply(plan(request["map"], request.get("polygon"), request.get("retained")))
        except (ValueError, TypeError, AttributeError, KeyError, RecursionError, OverflowError, IndexError, csv.Error) as exc:
            msg = str(exc) if isinstance(exc, ValueError) else "路网字段或类型有误"
            self.reply({"error": msg}, 400)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=8765)
    parser.add_argument("--open", action="store_true")
    args = parser.parse_args()
    with ThreadingHTTPServer(("127.0.0.1", args.port), Handler) as server:
        url = f"http://127.0.0.1:{server.server_port}/"
        print(url, flush=True)
        if args.open:
            webbrowser.open(url)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass

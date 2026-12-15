import os
import json
import time
import threading
import urllib.request
import urllib.parse
from pathlib import Path

def config():
    path = Path(__file__).with_name('.env')
    values = {}
    if path.is_file():
        for line in path.read_text(encoding='utf-8-sig').splitlines():
            k, _, v = line.partition('=')
            values[k.strip()] = v.strip()
    return [os.getenv(k) or values.get(k, '') for k in
            ('AMAP_JS_KEY', 'AMAP_JS_SECURITY_CODE', 'AMAP_WEB_SERVICE_KEY')]

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None

def get(path, params):
    url = 'https://restapi.amap.com/' + path + '?' + urllib.parse.urlencode(params)
    with urllib.request.build_opener(NoRedirect).open(url, timeout=8) as r:
        return r.read(2000000)

query_lock=threading.Lock()
requests_at=[]

def query(path,q):
    key=config()[2]
    if not key:
        raise ValueError('请配置 Web 服务 Key')
    with query_lock:
        for attempt in range(2):
            now=time.monotonic()
            requests_at[:]=[t for t in requests_at if t>now-60]
            if len(requests_at)>=30:
                raise ValueError("高德错误 本机每分钟限 30 次，请稍后再试")
            if requests_at and path.endswith("walking"):
                time.sleep(max(0,0.65+requests_at[-1]-now))
            requests_at.append(time.monotonic())
            raw=json.loads(get(path,dict(q,key=key)))
            if str(raw.get("infocode"))!="10021" or attempt:
                break
            time.sleep(1.2)
    if raw.get('status')!='1':
        raise ValueError('高德错误 '+str(raw.get('infocode'))[:8])
    return raw


def call(action, data):
    key = config()[2]
    if not key:
        raise ValueError('请配置 Web 服务 Key')
    def point(name):
        x,y = map(float, data[name])
        if not (119 < x < 122 and 35 < y < 38):
            raise ValueError('仅支持青岛附近坐标')
        return f'{x:.6f},{y:.6f}'
    if action == 'station':
        from campus_roads import convert
        return dict(position=convert([tuple(map(float,point('a').split(',')))])[0])
    if action == 'search':
        path = 'v3/place/text'
        q = dict(keywords=str(data['q'])[:60], city='370200', citylimit='true', offset=8)
    elif action == 'check':
        path = 'v3/geocode/regeo'
        q = dict(location=point('a'), extensions='all', radius=150)
    elif action == 'walk':
        path = 'v3/direction/walking'
        q = dict(origin=point('a'), destination=point('b'))
    else:
        raise ValueError('操作无效')
    raw = query(path,q)
    code = raw.get("infocode")
    result = dict(code=code)
    if action == 'station':
        from campus_roads import convert
        return dict(position=convert([tuple(map(float,point('a').split(',')))])[0])
    if action == 'search':
        result['places'] = [[p['name'], list(map(float,p['location'].split(',')))] for p in raw['pois'] if p.get('location')]
    elif action == 'check':
        r = raw['regeocode']
        result['locations'] = [list(map(float,i['location'].split(','))) for i in (r.get('roadinters') or []) if i.get('location')]
        result.update(address=r['formatted_address'], roads=len(r.get('roads') or []), roadinters=len(r.get('roadinters') or []))
    else:
        paths = raw['route'].get('paths') or []
        result['line'] = []
        if paths:
            result.update(distance=paths[0]['distance'], line=[list(map(float,p.split(','))) for s in paths[0]['steps'] for p in s['polyline'].split(';') if p])
    return result
lock = threading.Lock()
hits = []

def handle(h):
    host = '127.0.0.1:' + str(h.server.server_port)
    if h.headers.get('Host') != host or h.headers.get('Sec-Fetch-Site','same-origin') != 'same-origin':
        return h.reply({},403)
    u = urllib.parse.urlsplit(h.path)
    js, secret, web = config()
    if u.path == '/amap/config':
        return h.reply(dict(key=js if secret else '', web=bool(web)))
    with lock:
        now = time.monotonic()
        hits[:] = [t for t in hits if t > now-60]
        if len(hits) >= 30:
            return h.reply(dict(error='请求频繁，请稍后重试'),429)
        hits.append(now)
    try:
        params = dict(urllib.parse.parse_qsl(u.query, max_num_fields=32))
        if u.path.startswith('/_AMapService/'):
            path = u.path[len('/_AMapService/'):]
            if not js or not secret or path not in {'v4/map/styles','v3/config/district','v3/ip','v3/log/init','v3/assistant/coordinate/convert'}:
                return h.reply({},403)
            params.update(key=js,jscode=secret)
            return h.reply(get(path,params),mime='application/javascript' if 'callback' in params else 'application/json')
        if h.headers.get('X-Patrol') != 'campus':
            return h.reply({},403)
        data = {k: v.split(',') if k in ('a','b') else v for k,v in params.items()}
        return h.reply(call(u.path[6:],data))
    except ValueError as exc:
        msg = str(exc)
        return h.reply(dict(error=msg if msg.startswith(('高德错误','请配置','仅支持')) else '参数或响应格式错误'),400)
    except (OSError, KeyError, TypeError, IndexError, AttributeError):
        return h.reply(dict(error='高德连接或数据异常，请重试或返回离线仿真'),502)

"""Local campus OSM extract. Keep the raw snapshot outside the web root."""
import json
import urllib.request
from pathlib import Path
from functools import lru_cache
from shapely import LineString, box
import amap_api

CACHE = Path(__file__).with_name('downloads') / 'campus-osm.json'
BOUNDS = (120.007,35.756,120.037,35.778)
KINDS = set('residential unclassified service living_street tertiary secondary primary pedestrian footway path track cycleway'.split())


def refresh():
    url='https://api.openstreetmap.org/api/0.6/map.json?bbox='+','.join(map(str,BOUNDS))
    req=urllib.request.Request(url,headers={'User-Agent':'YRT-Campus-Prototype/1.1'})
    with urllib.request.urlopen(req,timeout=18) as res:
        data=json.loads(res.read(16000000))
    if not data.get('elements'):
        raise ValueError('开放路网为空')
    CACHE.parent.mkdir(exist_ok=True)
    tmp=CACHE.with_suffix('.tmp')
    tmp.write_text(json.dumps(data),encoding='utf8')
    tmp.replace(CACHE)


def convert(points):
    out=[]
    for i in range(0,len(points),30):
        batch=points[i:i+30]
        raw=amap_api.query('v3/assistant/coordinate/convert',dict(coordsys='gps',
            locations='|'.join(f'{x:.6f},{y:.6f}' for x,y in batch)))
        coords=[tuple(map(float,p.split(','))) for p in raw['locations'].split(';')]
        if len(coords)!=len(batch) or any(abs(x-a)>.02 or abs(y-b)>.02 for (x,y),(a,b) in zip(coords,batch)):
            raise ValueError('高德坐标转换失败')
        out.extend(coords)
    return out


@lru_cache(maxsize=6)
def extract(stamp,bounds):
    items=json.loads(CACHE.read_text(encoding='utf8'))['elements']
    nodes={n['id']:(n['lon'],n['lat']) for n in items if n['type']=='node'}
    lines=[]
    # Conservative prefilter only. Exact clipping follows conversion.
    window=box(*bounds)
    for way in items:
        t=way.get('tags',{})
        if (way['type']!='way' or t.get('highway') not in KINDS or t.get('area')=='yes'
            or t.get('access') in ('no','private') or t.get('oneway') in ('yes','1','-1','true')
            or t.get('junction')=='roundabout'):
            continue
        line=[nodes[n] for n in way['nodes']]
        if len(line)>1 and window.intersects(LineString(line)):
            lines.append(line)
    unique=list(dict.fromkeys(p for line in lines for p in line))
    coords=dict(zip(unique,convert(unique)))
    return [[coords[p] for p in line] for line in lines]


def campus(poly):
    x,y,X,Y=poly.bounds
    if not box(120.0125,35.7565,120.042,35.7775).covers(poly):
        raise ValueError('超出校区开放路网范围，请导入本地道路')
    if not CACHE.exists():
        refresh()
    return extract(CACHE.stat().st_mtime_ns,(x-.006,y-.001,X-.004,Y+.001))


if __name__=='__main__':
    refresh()
    print('Updated',CACHE)

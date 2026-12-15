"""Area patrol preview. All coordinates here are GCJ-02, longitude first."""
from collections import defaultdict
from itertools import pairwise, permutations
from math import hypot
from shapely import LineString, Point, Polygon, get_parts
from shapely.ops import unary_union
from planner import require, traverse
import networkx as nx
import amap_api as api


def point(p):
    require(len(p) == 2 and all(type(v) in (int, float) for v in p)
            and 119 < p[0] < 122 and 35 < p[1] < 38, '需要青岛附近的 GCJ-02 经纬度')
    return tuple(p)


def meters(a, b):
    return hypot((a[0]-b[0])*90400, (a[1]-b[1])*111000)


def zone(points):
    require(3 <= len(points) <= 80, '请框选一个范围')
    poly = Polygon([point(p) for p in points])
    require(poly.is_valid and poly.area > 1e-8, '范围太小或边界自交，请重新框选')
    x,y,X,Y = poly.bounds
    require(meters((x,y),(X,Y)) <= 3500, '请缩小范围，对角线不超过 3.5 公里')
    return poly


def forks(lines):
    # Only shared vertices, so a flyover with no common node is not a junction.
    adj = defaultdict(set)
    for line in lines:
        for a,b in pairwise(map(tuple,line)):
            if a != b:
                adj[a].add(b)
                adj[b].add(a)
    return [p for p,ns in adj.items() if len(ns) >= 3]


def owned(poly, data, start):
    require(data['crs']=='GCJ-02' and data['source']=='owned', '仅支持自有 GCJ-02 路网')
    lines = data['lines']
    require(0 < len(lines) <= 500 and sum(map(len,lines)) <= 5000, '请使用 500 条、5000 点以内的路网')
    cuts=[]
    for line in lines:
        require(len(line)>=2, '道路至少需要两个点')
        cuts.extend(g for g in get_parts(LineString([point(p) for p in line]).intersection(poly))
                    if g.geom_type=='LineString' and g.length>0)
    require(cuts,'区域内没有自有道路')
    # Only enable geometric noding for explicitly confirmed at-grade inputs.
    if data.get('at_grade') is True:
        cuts = get_parts(unary_union(cuts))
    edges, ids, seen = {}, {}, set()
    for cut in cuts:
        for a,b in pairwise(cut.coords):
            key=tuple(sorted((a,b)))
            if key in seen or meters(a,b)<0.01:
                continue
            seen.add(key)
            u=ids.setdefault(a,len(ids))
            v=ids.setdefault(b,len(ids))
            edges[len(edges)] = dict(u=u,v=v,length=meters(a,b),line=[a,b])
            require(len(edges)<=3000,'区域内路段过多，请缩小范围')
    require(edges,'范围内无有效路段')
    root=min(ids,key=lambda p:meters(p,start))
    walk,method=traverse(ids[root],edges)
    # End patrol immediately after the last first-time traversal.
    used=set()
    cut=0
    for i,(key,_,_) in enumerate(walk):
        if key not in used:
            used.add(key)
            cut=i+1
    walk=walk[:cut]
    graph=nx.Graph()
    for key,e in edges.items():
        graph.add_edge(e['u'],e['v'],weight=e['length'],key_id=key)
    path=nx.dijkstra_path(graph,walk[-1][2],ids[root],weight='weight')
    back=[(graph[a][b]['key_id'],a,b) for a,b in pairwise(path)]
    walk.extend(back)
    route=[edges[k]['line'][::1 if edges[k]['u']==u else -1] for k,u,_ in walk]
    missing=[e['line'] for k,e in edges.items() if k not in used]
    return dict(mode='owned',method=method,route=route,missing=missing,
                return_index=cut,return_m=sum(edges[k]['length'] for k,a,b in back),
                junctions=forks([e['line'] for e in edges.values()]),
                total=sum(e['length'] for e in edges.values()),
                covered=sum(edges[k]['length'] for k in used),
                distance=sum(edges[k]['length'] for k,_,_ in walk),
                stops=[['起点 / 返航',root]],closed=True)


def destinations(poly):
    x,y,X,Y=poly.bounds
    raw=api.query('v5/place/polygon',dict(polygon=f'{x},{Y}|{X},{y}',
        types='140000|090000|080000|120000|050000|060000|150000|190000',page_size=25))
    stops=[]
    for item in raw['pois']:
        if not item.get('location') or item.get('typecode')=='190302':
            continue
        p=point(list(map(float,item['location'].split(','))))
        if poly.covers(Point(p)) and all(meters(p,q)>35 for _,q in stops):
            stops.append((item['name'],p))
    return stops


def patrol(data):
    poly=zone(data['polygon'])
    start=point(data.get('start') or data['polygon'][0])
    if data.get('network'):
        return owned(poly,data['network'],start)
    manual=data.get('stops',[])
    require(len(manual)<=6,'最多六个自选巡查点')
    pool=[(f'巡查点 {i+1}',point(p)) for i,p in enumerate(manual)] if manual else destinations(poly)
    require(all(poly.covers(Point(p)) for _,p in pool),'自选点必须在范围内')
    require(len(pool)>=2,'范围内不足两个可用地点，请扩大范围、补选巡查点或导入自有路网')
    first=min(pool,key=lambda s:meters(s[1],start))
    chosen=[first]
    while len(chosen)<min(len(pool),6):
        chosen.append(max((s for s in pool if s not in chosen),
                          key=lambda s:min(meters(s[1],t[1]) for t in chosen)))
    def cost(order):
        return sum(meters(a[1],b[1]) for a,b in pairwise((first,*order,first)))
    stops=[first,*min(permutations(chosen[1:]),key=cost)]
    route=[]
    for a,b in pairwise(stops):
        line=api.call('walk',dict(a=a[1],b=b[1]))['line']
        require(len(line)>=2,'部分巡查点没有步行路径，请调整范围或自选点')
        route.append(line)
    # Use the actual snapped endpoints, not the POI centres, for the return.
    if route[-1][-1]!=route[0][0]:
        back=api.call('walk',dict(a=route[-1][-1],b=route[0][0]))['line']
        require(len(back)>=2,'无可用的点到点返航路线')
    else:
        back=[route[-1][-1],route[0][0]]
    route.append(back)
    gaps=[meters(a[-1],b[0]) for a,b in pairwise(route+[route[0]])]
    # Collapse small numerical differences at route transitions only inside the fence.
    for a,b,g in zip(route,route[1:]+route[:1],gaps):
        if g<=2 and poly.covers(LineString([a[-2],b[0]])):
            a[-1]=b[0]
    vertices=[]
    def cluster(p):
        for q in vertices:
            if meters(p,q)<2:
                return q
        vertices.append(p)
        return p
    branches=forks([[cluster(p) for p in line] for line in route])
    outside=[line for line in route if not poly.covers(LineString(line))]
    return dict(mode='poi',route=route,stops=stops,available=len(pool),
                return_index=len(route)-1,return_m=sum(meters(a,b) for a,b in pairwise(route[-1])),
                distance=sum(meters(a,b) for line in route for a,b in pairwise(line)),
                junctions=[p for p in branches if poly.covers(Point(p))],
                outside=outside,gap=max(gaps),closed=not outside and all(a[-1]==b[0] for a,b in pairwise(route+[route[0]])),
                offsets=[round(meters(s[1],line[0])) for s,line in zip(stops,route)])

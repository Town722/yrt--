"""Area patrol preview. All coordinates here are GCJ-02, longitude first."""
from collections import defaultdict
from itertools import pairwise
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


def owned(poly, data, start, station=None):
    require(data['crs']=='GCJ-02' and data['source']=='owned', '仅支持自有 GCJ-02 路网')
    lines = data['lines']
    require(0 < len(lines) <= 500 and sum(map(len,lines)) <= 5000, '请使用 500 条、5000 点以内的路网')
    cuts=[]
    for line in lines:
        require(len(line)>=2, '道路至少需要两个点')
        cuts.extend(g for g in get_parts(LineString([point(p) for p in line]).intersection(poly))
                    if g.geom_type=='LineString' and g.length>0)
    require(cuts,'框内没有已收录道路，请补录或导入路网')
    # Only enable geometric noding for explicitly confirmed at-grade inputs.
    if data.get('at_grade') is True:
        cuts = get_parts(unary_union(cuts))
    edges, ids, seen = {}, {}, set()
    for cut in cuts:
        vertices=list(cut.coords)
        if station and cut.distance(Point(station))<1e-10 and station not in vertices:
            for i,(a,b) in enumerate(pairwise(vertices)):
                if LineString([a,b]).distance(Point(station))<1e-10:
                    vertices.insert(i+1,station)
                    break
        for a,b in pairwise(vertices):
            key=tuple(sorted((a,b)))
            if key in seen or meters(a,b)<0.01:
                continue
            seen.add(key)
            u=ids.setdefault(a,len(ids))
            v=ids.setdefault(b,len(ids))
            edges[len(edges)] = dict(u=u,v=v,length=meters(a,b),line=[a,b])
            require(len(edges)<=3000,'区域内路段过多，请缩小范围')
    require(edges,'范围内无有效路段')
    graph=nx.Graph()
    for e in edges.values():
        graph.add_edge(e['u'],e['v'],weight=e['length'])
    coords=list(ids)
    groups=sorted(nx.connected_components(graph),key=lambda g:min(meters(coords[i],start) for i in g))
    trips=[]
    for group in groups:
        root=min(group,key=lambda i:meters(coords[i],start))
        subset={k:e for k,e in edges.items() if e['u'] in group}
        walk,method=traverse(root,subset)
        used=set()
        for i,(key,_,_) in enumerate(walk):
            if key not in used:
                used.add(key)
                cut=i+1
        require(len(used)==len(subset),'部分路段未纳入规划')
        route=[[coords[u],coords[v]] for k,u,v in walk[:cut]]
        trips.append(dict(route=route,covered=sum(edges[k]['length'] for k in used),
                          count=len(used),method=method))
    main=trips[0]
    route=main['route'].copy()
    cut=len(route)
    end=route[-1][-1]
    reason='未取得地面站位置，暂不规划返航'
    back=[]
    if station:
        reason=''
        if station in ids and ids[station] in groups[0]:
            path=nx.dijkstra_path(graph,ids[end],ids[station],weight='weight')
            back=[[coords[a],coords[b]] for a,b in pairwise(path)]
        else:
            try:
                line=api.call('walk',dict(a=end,b=station))['line']
                if len(line)<2:
                    reason='地面站没有可用返航路径'
                else:
                    gap=meters(end,line[0])
                    offset=meters(station,line[-1])
                    if gap>2 or offset>2:
                        reason=f'返航未接通，起点差 {gap:.1f} 米，距地面站 {offset:.1f} 米'
                    else:
                        line[0],line[-1]=end,station
                    back=[line]
            except (OSError,ValueError,KeyError,IndexError,TypeError):
                reason='地面站返航查询失败，请检查网络和定位'
    route.extend(back)
    missing=[e['line'] for e in edges.values() if e['u'] not in groups[0]]
    length=lambda paths:sum(meters(a,b) for line in paths for a,b in pairwise(line))
    return dict(mode='owned',method=main['method'],route=route,missing=missing,
                return_index=cut,return_m=length(back),station=station,reason=reason,
                junctions=forks([e['line'] for e in edges.values()]),count=len(edges),
                total=sum(e['length'] for e in edges.values()),covered=main['covered'],
                distance=length(route),trips=trips,closed=not reason,complete=not missing)


def join_roads(lines, additions):
    """Snap explicitly drawn endpoints to a nearby edge, never arbitrary crossings."""
    result=[[point(p) for p in line] for line in lines]
    require(len(additions)<=100 and sum(map(len,additions))<=1500,'补录道路过多')
    require(sum(map(len,result))<=5000,'路网过大')
    for raw in additions:
        line=list(map(point,raw))
        require(len(line)>1,'补录道路至少两个点')
        for end in (0,-1):
            x,y=line[end]
            best=None
            limit=3.0
            for path in result:
                for i,(a,b) in enumerate(pairwise(path)):
                    dx,dy=(b[0]-a[0])*90400,(b[1]-a[1])*111000
                    if dx==dy==0:
                        continue
                    t=max(0,min(1,((x-a[0])*90400*dx+(y-a[1])*111000*dy)/(dx*dx+dy*dy)))
                    q=(a[0]+t*(b[0]-a[0]),a[1]+t*(b[1]-a[1]))
                    if meters(q,a)<.1:
                        q=a
                    elif meters(q,b)<.1:
                        q=b
                    gap=meters(q,(x,y))
                    if gap<limit:
                        limit=gap
                        best=path,i,q
            if best:
                path,i,q=best
                line[end]=q
                if q not in path[i:i+2]:
                    path.insert(i+1,q)
        result.append(line)
    return result




def patrol(data):
    poly=zone(data['polygon'])
    station=point(data['station']) if data.get('station') is not None else None
    start=point(data.get('start') or station or data['polygon'][0])
    network=data.get('network')
    additions=data.get('additions',[])
    degraded=False
    if network is None:
        from campus_roads import campus
        try:
            lines=campus(poly)
        except (OSError,ValueError):
            if not additions:
                raise
            degraded=True
            lines=[]
        require(lines or additions,'开放路网未收录此处道路，请导入或补录')
        network=dict(source='owned',crs='GCJ-02',lines=lines)
    if additions:
        network=dict(network,lines=join_roads(network['lines'],additions))
    return dict(owned(poly,network,start,station),degraded=degraded)

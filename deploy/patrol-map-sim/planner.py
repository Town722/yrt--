"""Closed walks on declared, undirected LOCAL_ENU_M edges only."""
import math
import re
from collections import defaultdict
from itertools import pairwise

try:
    import networkx as nx
except ImportError:
    nx = None


def require(condition, message):
    if not condition:
        raise ValueError(message)


def xy(p):
    require(len(p) == 2 and all(type(x) in (int, float) and abs(x) <= 1e6 for x in p),
            "坐标须为有限的局部 ENU 米值")
    return tuple(p)


def identifier(s):
    require(isinstance(s, str) and re.fullmatch(r"[\w][\w.-]{0,39}", s), "编号格式错误")
    return s


def normalize(data):
    require(data["schema_version"] == "1.0" and data["crs"] == "LOCAL_ENU_M",
            "仅支持 1.0 版 LOCAL_ENU_M 路网")
    require(0 < len(data["nodes"]) <= 500 and len(data["edges"]) <= 1000,
            "路网需有 1 至 500 个节点、至多 1000 条边")
    nodes = {identifier(n["id"]): xy([n["e"], n["n"]]) for n in data["nodes"]}
    require(len(nodes) == len(data["nodes"]) and data["start"] in nodes, "节点重复或起点不存在")
    roads = {}
    for edge in data["edges"]:
        key, a, b = identifier(edge["id"]), edge["u"], edge["v"]
        require(key not in roads and a in nodes and b in nodes and a != b, "道路重复或端点错误")
        path = list(map(xy, edge.get("geometry", [nodes[a], nodes[b]])))
        require(2 <= len(path) <= 500 and path[0] == nodes[a] and path[-1] == nodes[b],
                f"{key} 折线需按 u 到 v 排列，包含两个端点")
        lengths = [math.dist(x, y) for x, y in pairwise(path)]
        require(min(lengths) > 1e-6, "折线存在重合点")
        for flag in ("closed", "confirmed", "stairs", "turnaround_required"):
            require(flag not in edge or isinstance(edge[flag], bool), "道路状态须为布尔值")
        confirmed = edge.get("confirmed", data.get("source") == "synthetic")
        roads[key] = dict(edge, geometry=path, length=sum(lengths), confirmed=confirmed,
                          stairs=edge.get("stairs", False) or edge.get("type") in ("stairs", "steps"))
    return roads


def cross(a, b, p):
    return (b[0]-a[0])*(p[1]-a[1]) - (b[1]-a[1])*(p[0]-a[0])


def on_line(a, b, p):
    return abs(cross(a, b, p)) < 1e-8 and all(min(x, y) <= z <= max(x, y) for x, y, z in zip(a, b, p))


def intersects(a, b, c, d):
    return (cross(a, b, c)*cross(a, b, d) < 0 and cross(c, d, a)*cross(c, d, b) < 0
            or on_line(a, b, c) or on_line(a, b, d) or on_line(c, d, a) or on_line(c, d, b))


def boundary(points):
    if not points:
        return []
    p = list(map(xy, points))
    require(3 <= len(p) <= 100 and len(set(p)) == len(p), "请选取 3 至 100 个不同顶点")
    sides = list(pairwise(p + p[:1]))
    require(abs(sum(cross((0, 0), a, b) for a, b in sides)) > 1e-6, "区域面积为零")
    for i, (a, b) in enumerate(sides):
        for c, d in sides[i+2:]:
            require(d == a or not intersects(a, b, c, d), "区域不可自交")
    return sides


def classify(path, sides):
    if not sides:
        return "inside"
    # Conservative whole-edge selection rejects even tangencies.
    if any(intersects(a, b, c, d) for a, b in pairwise(path) for c, d in sides):
        return "boundary"
    x, y = path[0]
    hits = sum((ay > y) != (by > y) and x < ax + (y-ay)*(bx-ax)/(by-ay)
               for (ax, ay), (bx, by) in sides)
    return "inside" if hits % 2 else "outside"


def traverse(start, roads):
    neighbors = defaultdict(list)
    for key, edge in roads.items():
        a, b = edge["u"], edge["v"]
        neighbors[a].append((key, b))
        neighbors[b].append((key, a))
    seen = set()
    walk = []

    def visit():
        stack = [(start, None, None)]
        while stack:
            a, entry, parent = stack[-1]
            if not neighbors[a]:
                stack.pop()
                if entry is not None:
                    walk.append((entry, a, parent))
                continue
            key, b = neighbors[a].pop()
            if key not in seen:
                seen.add(key)
                walk.append((key, a, b))
                stack.append((b, key, a))

    if nx is None:
        visit()
        return walk, "双向遍历（非最优）"
    graph = nx.MultiGraph()
    graph.add_node(start)
    for key, r in roads.items():
        graph.add_edge(r["u"], r["v"], road=key, weight=r["length"])
    graph = graph.subgraph(nx.node_connected_component(graph, start)).copy()
    odd = sorted(n for n, degree in graph.degree if degree % 2)
    if len(odd) > 80:
        visit()
        return walk, "双向遍历（非最优）"
    # Pair odd nodes in the metric closure. Keep original IDs on extra copies.
    pairs = nx.Graph()
    for i, a in enumerate(odd):
        distances, paths = nx.single_source_dijkstra(graph, a)
        for b in odd[i+1:]:
            pairs.add_edge(a, b, weight=distances[b], path=paths[b])
    for a, b in sorted(tuple(sorted(m)) for m in nx.min_weight_matching(pairs)):
        for u, v in pairwise(pairs[a][b]["path"]):
            best = min(graph[u][v].values(), key=lambda r: (r["weight"], r["road"]))
            graph.add_edge(u, v, **best)
    for u, v, k in nx.eulerian_circuit(graph, source=start, keys=True):
        walk.append((graph[u][v][k]["road"], u, v))
    return walk, "中国邮递员算法"


def instructions(steps, roads):
    def path(step):
        edge = roads[step["edge_id"]]
        return edge["geometry"][::1 if step["from"] == edge["u"] else -1]

    turns = []
    for prev, nxt in pairwise(steps):
        a, b = path(prev)[-2:]
        c = path(nxt)[1]
        dot = (b[0]-a[0])*(c[0]-b[0]) + (b[1]-a[1])*(c[1]-b[1])
        angle = math.degrees(math.atan2(cross(a, b, c), dot))
        action = ("掉头" if abs(angle) >= 155 else "直行" if abs(angle) < 25
                  else "左转" if angle > 0 else "右转")
        turns.append(dict(node=prev["to"], entry=prev["edge_id"], exit=nxt["edge_id"],
                          distance_m=prev["end_m"], angle_deg=round(angle, 1), action=action))
    return turns


def plan(data, polygon=None, retained=None):
    roads = normalize(data)
    sides = boundary(polygon)
    start = data["start"]
    selected, usable, missing = [], {}, []
    previous = set(retained or [])
    for key, edge in roads.items():
        edge["zone"] = classify(edge["geometry"], sides)
        if edge["zone"] != "inside" or edge["stairs"] or not edge["confirmed"]:
            continue
        if edge.get("closed"):
            if key not in previous:
                continue
            missing.append(dict(edge_id=key, reason="已封闭"))
        else:
            usable[key] = edge
        selected.append(key)
    walk, method = traverse(start, usable)
    steps, covered = [], set()
    total = 0
    for key, a, b in walk:
        total += roads[key]["length"]
        steps.append({"edge_id": key, "from": a, "to": b, "end_m": total, "repeat": key in covered})
        covered.add(key)
    missing.extend(dict(edge_id=k, reason="与起点不连通") for k in usable if k not in covered)
    target = sum(roads[k]["length"] for k in selected)
    unique = sum(roads[k]["length"] for k in selected if k in covered)
    turns = instructions(steps, roads)
    warnings = []
    if not selected:
        warnings.append("无任务，当前范围内没有可巡道路")
    if missing:
        warnings.append("部分目标不可达，请核实起点、边界和封路状态")
    if any(t["action"] == "掉头" for t in turns) or any(roads[k].get("turnaround_required") for k in covered):
        warnings.append("折返处需核实掉头空间和底盘转弯半径")
    require(total <= 50000, "单次演示规划上限为 50 km")
    task = dict(schema_version="1.0", map_id=identifier(data.get("map_id", "local")),
                crs=data["crs"], origin=data.get("origin"), start=start, polygon=polygon or [],
                target_edge_ids=selected, ordered_traversals=steps, maneuvers=turns,
                uncovered_edges=missing, warnings=warnings, algorithm=method,
                target_m=target, planned_m=total, repeated_m=total-unique,
                coverage=unique/target if target else 0, speed_mps=0.5, duration_s=total/0.5)
    return dict(task=task, edges=list(roads.values()))

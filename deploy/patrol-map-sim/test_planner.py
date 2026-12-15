import json
import unittest
from unittest.mock import patch

import planner
from server import WEB, parse_csv


class PatrolTest(unittest.TestCase):
    def setUp(self):
        self.data = json.loads((WEB / "example.json").read_text(encoding="utf8"))

    def plan(self, **kwargs):
        task = planner.plan(self.data, **kwargs)["task"]
        node = task["start"]
        roads = {e["id"]: e for e in self.data["edges"]}
        for step in task["ordered_traversals"]:
            edge = roads[step["edge_id"]]
            self.assertEqual(node, step["from"])
            self.assertEqual({edge["u"], edge["v"]}, {node, step["to"]})
            node = step["to"]
        self.assertEqual(node, task["start"])
        return task

    @unittest.skipIf(planner.nx is None, "NetworkX optional")
    def test_postman(self):
        task = self.plan()
        self.assertEqual((task["target_m"], task["planned_m"], task["repeated_m"], task["coverage"]),
                         (160, 180, 20, 1))
        self.assertTrue(any(t["action"] == "掉头" and t["node"] == "E" for t in task["maneuvers"]))

    def test_crossing_is_disconnected(self):
        self.data["nodes"].extend([dict(id="X", e=10, n=-10), dict(id="Y", e=10, n=10)])
        self.data["edges"].append(dict(id="XY", u="X", v="Y"))
        task = self.plan()
        self.assertEqual(task["uncovered_edges"][0]["edge_id"], "XY")
        self.assertAlmostEqual(task["coverage"], 160/180)

    def test_closed_retains_target(self):
        original = self.plan()["target_edge_ids"]
        self.data["edges"][-1]["closed"] = True
        task = self.plan(retained=original)
        self.assertEqual(task["target_edge_ids"], original)
        self.assertEqual(task["coverage"], 140/160)
        self.assertEqual(task["uncovered_edges"], [{"edge_id": "BE", "reason": "已封闭"}])
        self.assertNotIn("BE", self.plan()["target_edge_ids"])

    def test_unconfirmed_and_stairs(self):
        self.data["source"] = "local"
        self.data["edges"][0].update(confirmed=True, type="stairs")
        self.assertEqual(self.plan()["target_edge_ids"], [])

    def test_empty(self):
        self.assertFalse(self.plan(polygon=[[70, 0], [80, 0], [80, 20]])["ordered_traversals"])

    def test_concave_and_tangency(self):
        poly = [[-5, -5], [10, -5], [10, 5], [20, 5], [20, -5], [60, -5], [60, 40], [-5, 40]]
        result = planner.plan(self.data, poly)
        self.assertEqual([e["id"] for e in result["edges"] if e["zone"] == "boundary"], ["AB", "BE"])
        self.assertEqual(result["task"]["target_m"], 100)

    def test_parallel(self):
        self.data["edges"].append(dict(id="other", u="B", v="E", geometry=[[40, 0], [50, 5], [60, 0]]))
        task = self.plan()
        self.assertAlmostEqual(task["target_m"], 160+2*125**0.5)
        self.assertEqual({s["edge_id"] for s in task["ordered_traversals"]}, set(task["target_edge_ids"]))

    def test_tangent_not_chord(self):
        self.data["edges"][0]["geometry"] = [[0, 0], [40, -5], [40, 0]]
        turns = planner.instructions([{"edge_id":"AB","from":"A","to":"B","end_m":46},
                                      {"edge_id":"BC","from":"B","to":"C"}], planner.normalize(self.data))
        self.assertEqual(turns[0]["action"], "直行")

    def test_no_dependency(self):
        with patch.object(planner, "nx", None):
            task = self.plan()
            self.assertEqual(task["planned_m"], 320)
            self.assertIn("非最优", task["algorithm"])

    def test_malformed(self):
        for field, value in (("crs", "GCJ-02"), ("start", "missing")):
            with self.assertRaises(ValueError):
                planner.plan({**self.data, field:value})
        with self.assertRaises(ValueError):
            self.plan(polygon=[[0, 0], [0, 0], [1, 1]])

    def test_csv(self):
        rows = parse_csv('t_ns,e,n,valid,reason\n123,1,2,1,"demo, ok"\n')
        self.assertEqual(rows, [dict(t_ns="123", e="1", n="2", valid="1")])
        with self.assertRaises(ValueError):
            parse_csv("t_ns,e,n\n123,1,2\n")

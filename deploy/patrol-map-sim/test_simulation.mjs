import test from "node:test";
import assert from "node:assert/strict";
import { segments, position, sampleRun, integrate } from "./web/simulation.mjs";
import { validate } from "./web/replay.mjs";

const task = {
  duration_s: 160,
  speed_mps: 0.5,
  ordered_traversals: [
    { edge_id: "a", from: "A" },
    { edge_id: "a", from: "B" },
  ],
};
const parts = segments(task, [
  {
    id: "a",
    u: "A",
    geometry: [
      [0, 0],
      [20, 0],
      [20, 20],
    ],
  },
]);
const run = sampleRun(task, parts, []);

test("east zero, north positive, return home", () => {
  assert.equal(position(parts, 1).psi, 0);
  assert.equal(position(parts, 25).psi, Math.PI / 2);
  assert.deepEqual(run.at(-1).truth, [0, 0]);
  assert.deepEqual(integrate([1, 1], { ds: 2, heading: 0 }), [3, 1]);
});
test("reproducible measurements and independent odometry", () => {
  assert.deepEqual(run, sampleRun(task, parts, []));
  assert.notDeepEqual(run[10].gnss, sampleRun(task, parts, [], 5)[10].gnss);
  assert.notDeepEqual(run.at(-1).dr, run.at(-1).truth);
});
test("exact fault windows, ENU east only", () => {
  const rows = sampleRun(task, parts, [
    { kind: "loss", at: 5, duration: 30 },
    { kind: "east", at: 80, duration: 12 },
  ]);
  assert.equal(rows.filter((r) => !r.gnss).length, 30);
  assert.equal(rows.filter((r) => r.fault === "east").length, 12);
  rows.forEach((r, i) => {
    assert.deepEqual(r.dr, run[i].dr);
    if (i >= 80 && i < 92) assert.deepEqual(r.gnss, [run[i].gnss[0] + 50, run[i].gnss[1]]);
    else if (i < 5 || i >= 35) assert.deepEqual(r.gnss, run[i].gnss);
  });
});
const a = { t_ns: "1700000000000000000", valid: "1", e: "1", n: "2" };
const b = { ...a, t_ns: "1700000000000000001" };
test("BigInt timestamps preserve nanoseconds", () => {
  assert.equal(validate([a, b])[1].t, 1e-9);
  assert.throws(() => validate([b, a]));
  assert.throws(() => validate([a, a]));
});
test("invalid samples form gaps, bad fixes rejected", () => {
  assert.equal(validate([a, { ...b, valid: "false", e: "NaN" }])[1].p, null);
  for (const bad of [
    { e: "NaN" },
    { valid: "2" },
    { n: "" },
    { heading_valid: "1", psi: "NaN" },
    { origin_lat: "100", origin_lon: "120" },
    { crs: "WGS84" },
  ])
    assert.throws(() => validate([{ ...a, ...bad }]));
});

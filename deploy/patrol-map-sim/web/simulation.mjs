export function random(seed) {
  return () => {
    seed = (Math.imul(1664525, seed) + 1013904223) >>> 0;
    return seed / 4294967296;
  };
}

export function segments(task, edges) {
  const roads = new Map(edges.map((edge) => [edge.id, edge]));
  const parts = [];
  let end = 0;
  task.ordered_traversals.forEach((step, index) => {
    const edge = roads.get(step.edge_id);
    const path = edge.u === step.from ? edge.geometry : [...edge.geometry].reverse();
    for (let j = 1; j < path.length; j++) {
      const [x, y] = path[j - 1],
        dx = path[j][0] - x,
        dy = path[j][1] - y;
      const length = Math.hypot(dx, dy);
      parts.push({ x, y, dx, dy, length, start: end, end: end + length, index, psi: Math.atan2(dy, dx) });
      end += length;
    }
  });
  return parts;
}

export function position(parts, distance) {
  let lo = 0,
    hi = parts.length - 1;
  while (lo < hi) {
    const m = (lo + hi) >> 1;
    if (parts[m].end <= distance) lo = m + 1;
    else hi = m;
  }
  const p = parts[lo],
    ratio = Math.min(1, Math.max(0, (distance - p.start) / p.length));
  return { e: p.x + p.dx * ratio, n: p.y + p.dy * ratio, psi: p.psi, index: p.index };
}

// No true coordinates or route are available to this estimator.
export function integrate(previous, measurement) {
  const { ds, heading } = measurement;
  return [previous[0] + ds * Math.cos(heading), previous[1] + ds * Math.sin(heading)];
}

export function sampleRun(task, parts, events, seed = 20261215) {
  if (!parts.length) return [];
  const rand = random(seed);
  const noise = () => rand() + rand() + rand() - 1.5;
  const rows = [];
  let last, dr;
  for (let i = 0; i <= Math.ceil(task.duration_s); i++) {
    const t = Math.min(i, task.duration_s);
    const truth = position(parts, t * task.speed_mps);
    const event = events.find((ev) => t >= ev.at && t < ev.at + ev.duration);
    const raw = [truth.e + noise() * 1.5, truth.n + noise() * 1.5];
    const gnss = event?.kind === "loss" ? null : [raw[0] + (event?.kind === "east" ? 50 : 0), raw[1]];
    if (!last) {
      dr = raw; // noisy initial alignment before fault injection
    } else {
      const dx = truth.e - last.e,
        dy = truth.n - last.n;
      const measurement = {
        ds: Math.hypot(dx, dy) * (1.007 + noise() * 0.015),
        heading: Math.atan2(dy, dx) + 0.007 + t * 0.000018 + noise() * 0.012,
      };
      dr = integrate(dr, measurement);
    }
    rows.push({
      t,
      truth: [truth.e, truth.n],
      psi: truth.psi,
      gnss,
      dr,
      fault: event?.kind || "normal",
      edge: task.ordered_traversals[truth.index].edge_id,
    });
    last = truth;
  }
  return rows;
}

export function csv(records) {
  const quote = (value) => `"${String(value ?? "").replaceAll('"', '""')}"`;
  return "\uFEFF" + records.map((row) => row.map(quote).join(",")).join("\r\n");
}

export function runCSV(rows, seed) {
  return csv([
    [
      "t_ns",
      "edge",
      "fault",
      "valid",
      "gnss_e",
      "gnss_n",
      "e",
      "n",
      "truth_e",
      "truth_n",
      "truth_psi",
      "source_version",
      "seed",
      "crs",
    ],
    ...rows.map((r) => [
      Math.round(r.t * 1e9),
      r.edge,
      r.fault,
      Number(!!r.gnss),
      ...(r.gnss || [null, null]),
      ...r.dr,
      ...r.truth,
      r.psi,
      "sim-odo-1.0",
      seed,
      "LOCAL_ENU_M",
    ]),
  ]);
}

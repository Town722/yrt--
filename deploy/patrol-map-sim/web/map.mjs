import { random } from "./simulation.mjs";

const blue = "#3477e5",
  green = "#08a37a",
  purple = "#8662d4";
const point = (n) => [n.e, n.n];
const distance = (a, b) => Math.hypot(a[0] - b[0], a[1] - b[1]);
const marker = (ctx, x, y, r, color, stroke, width = 2) => {
  ctx.beginPath();
  ctx.arc(x, y, r, 0, Math.PI * 2);
  ctx.fillStyle = color;
  ctx.fill();
  if (stroke) {
    ctx.strokeStyle = stroke;
    ctx.lineWidth = width;
    ctx.stroke();
  }
};

// A deterministic raster made entirely from an invented height field.
function landscape() {
  const tile = document.createElement("canvas");
  tile.width = 2000;
  tile.height = 1440;
  const c = tile.getContext("2d"),
    rand = random(72);
  const image = c.createImageData(tile.width, tile.height);
  const hill = (x, y, r) => Math.exp(-(x * x + y * y) / (r * r));
  for (let j = 0, k = 0; j < tile.height; j++) {
    for (let i = 0; i < tile.width; i++, k += 4) {
      const x = i / 4 - 140,
        y = 244 - j / 4;
      const a = x + 3 * Math.sin(y / 9) + 5 * Math.sin(y / 25 + x / 12);
      const b = y + 4 * Math.cos(x / 14) + 2 * Math.cos(x / 8 + y / 10);
      const z =
        82 * hill(a - 5, b - 136, 59) +
        68 * hill(a - 139, b - 30, 41) +
        55 * hill(a - 238, b - 5, 58) +
        68 * hill(a - 198, b - 164, 50) +
        44 * hill(a - 32, b + 18, 48) +
        12 * Math.sin(a / 29 + b / 33);
      const forest =
        Math.sin(a / 12) +
        Math.cos(b / 11) +
        Math.sin(a / 24 + b / 12) +
        0.32 * Math.cos(x / 4 - y / 5) +
        0.1 * Math.sin(x + y);
      const shade = Math.min(1, Math.max(0, (z + 10) / 100));
      const cover = (forest > 0.45 ? 0.34 : 0) + (forest > 1.25 ? 0.24 : 0) + shade * 0.5;
      const level = (z + 120) % 4;
      const ink = (level < 0.24 ? 1 - level / 0.24 : 0) * (z > 0 ? 30 : 17) + rand() * 4;
      const lake =
        hill(x - 66, y - 81, 12) +
        0.73 * hill(x - 76, y - 89, 9) +
        0.55 * hill(x - 59, y - 80, 8) +
        0.03 * Math.sin(x + y);
      const creek = Math.abs(
        y - (-17 + 6 * Math.sin(x / 17) + 2 * Math.cos(x / 7) - 0.00085 * (x - 114) ** 2),
      );
      const water = lake > 0.49 || creek < 1.75;
      image.data[k] = water ? 160 : 239 - cover * 60 - ink;
      image.data[k + 1] = water ? 213 : 243 - cover * 29 - ink;
      image.data[k + 2] = water ? 228 : 222 - cover * 46 - ink;
      image.data[k + 3] = 255;
    }
  }
  c.putImageData(image, 0, 0);
  c.strokeStyle = "#67936b88";
  c.lineWidth = 1.5;
  c.lineJoin = "round";
  for (let i = 0; i < 620; i++) {
    const x = rand() * tile.width,
      y = rand() * tile.height;
    if (image.data[(Math.floor(y) * tile.width + Math.floor(x)) * 4] > 202) continue;
    if (image.data[(Math.floor(y) * tile.width + Math.floor(x)) * 4 + 2] === 228) continue;
    c.beginPath();
    c.moveTo(x, y - 5);
    c.lineTo(x - 4, y + 3);
    c.lineTo(x + 4, y + 3);
    c.closePath();
    c.moveTo(x, y + 3);
    c.lineTo(x, y + 6);
    c.stroke();
  }
  return tile;
}

export class RouteMap {
  constructor(canvas, background, onClick) {
    this.canvas = canvas;
    this.background = background;
    this.center = [0, 0];
    this.scale = 1;
    this.mode = "pan";
    this.draft = [];
    let down;
    canvas.onpointerdown = (e) => {
      canvas.setPointerCapture(e.pointerId);
      down = { x: e.clientX, y: e.clientY, center: this.center };
    };
    canvas.onpointermove = (e) => {
      if (!down || this.mode !== "pan") return;
      this.center = [
        down.center[0] - (e.clientX - down.x) / this.scale,
        down.center[1] + (e.clientY - down.y) / this.scale,
      ];
      this.refresh();
    };
    canvas.onpointercancel = () => (down = null);
    canvas.onpointerup = (e) => {
      if (down && Math.hypot(e.clientX - down.x, e.clientY - down.y) < 6 && this.data) {
        const p = [e.offsetX, e.offsetY];
        const nearest = this.data.map.nodes.find((n) => distance(p, this.screen(point(n))) < 17);
        onClick(this.world(p), nearest);
      }
      down = null;
    };
    canvas.onwheel = (e) => {
      e.preventDefault();
      this.zoom(e.deltaY > 0 ? 0.82 : 1.22, [e.offsetX, e.offsetY]);
    };
    new ResizeObserver(() => this.fit()).observe(canvas);
  }
  screen = ([x, y]) => [
    this.w / 2 + (x - this.center[0]) * this.scale,
    this.h / 2 - (y - this.center[1]) * this.scale,
  ];
  world = ([x, y]) => [
    (x - this.w / 2) / this.scale + this.center[0],
    (this.h / 2 - y) / this.scale + this.center[1],
  ];
  fit() {
    this.w = this.canvas.clientWidth;
    this.h = this.canvas.clientHeight;
    for (const layer of [this.canvas, this.background]) {
      const ratio = Math.min(2, devicePixelRatio);
      layer.width = Math.round(this.w * ratio);
      layer.height = Math.round(this.h * ratio);
      layer.getContext("2d").scale(ratio, ratio);
    }
    if (!this.data) return;
    const pts = this.data.edges.flatMap((e) => e.geometry).concat(this.data.map.nodes.map(point));
    const limits = [0, 1].map((i) =>
      pts.reduce(([a, b], p) => [Math.min(a, p[i]), Math.max(b, p[i])], [Infinity, -Infinity]),
    );
    const [[l, r], [b, t]] = limits,
      mobile = this.w <= 560;
    this.base = this.scale = Math.min(
      (this.w - (mobile ? 90 : 165)) / Math.max(1, r - l),
      (this.h - (mobile ? 210 : 192)) / Math.max(1, t - b),
    );
    this.scale = this.base = Math.max(0.00001, this.scale);
    this.center = [
      (l + r) / 2 + (mobile ? 9 : 0) / this.scale,
      (b + t) / 2 + (mobile ? 12 : 0) / this.scale,
    ];
    this.refresh();
  }
  zoom(mult, p = [this.w / 2, this.h / 2]) {
    if (!this.data) return;
    const old = this.world(p);
    this.scale = Math.min(this.base * 18, Math.max(this.base / 3, this.scale * mult));
    const now = this.world(p);
    this.center = this.center.map((v, i) => v + old[i] - now[i]);
    this.refresh();
  }
  refresh() {
    if (!this.data) return;
    const c = this.background.getContext("2d");
    c.fillStyle = "#e7efdd";
    c.fillRect(0, 0, this.w, this.h);
    if (this.data.scene === "forest") {
      this.tile ??= landscape();
      c.drawImage(this.tile, ...this.screen([-140, 244]), 500 * this.scale, 360 * this.scale);
      if (this.scale > 2.4) {
        c.textAlign = "center";
        c.font = "500 13px Microsoft YaHei, sans-serif";
        for (const [name, x, y] of [
          ["松风岭", 15, 111],
          ["望云坡", 139, 32],
          ["青  湖", 67, 83],
          ["北山林场", 168, 132],
          ["巡护站", 24, 0],
          ["东山谷", 211, 20],
        ]) {
          c.fillStyle = name === "青  湖" ? "#337a99" : "#647f5d";
          c.fillText(name, ...this.screen([x, y]));
        }
      }
    } else {
      c.fillStyle = "#f0f5f3";
      c.fillRect(0, 0, this.w, this.h);
      const gap = 10 ** Math.round(Math.log10(55 / this.scale)) * this.scale;
      const [x, y] = this.screen([0, 0]);
      c.beginPath();
      for (let a = x % gap; a < this.w; a += gap) {
        c.moveTo(a, 0);
        c.lineTo(a, this.h);
      }
      for (let b = y % gap; b < this.h; b += gap) {
        c.moveTo(0, b);
        c.lineTo(this.w, b);
      }
      c.strokeStyle = "#dae3df";
      c.lineWidth = 1;
      c.stroke();
    }
    const scale = document.getElementById("scale");
    const unit = 10 ** Math.floor(Math.log10(110 / this.scale));
    const meters = [5, 2, 1].find((k) => unit * k * this.scale <= 110) * unit;
    scale.style.width = meters * this.scale + "px";
    scale.textContent = Number(meters.toPrecision(2)) + " m";
    this.paint();
  }
  paint() {
    if (!this.data) return;
    const { map, edges, task, polygon, rows, t, pose, layers } = this.data;
    const c = this.canvas.getContext("2d");
    c.clearRect(0, 0, this.w, this.h);
    c.lineCap = "round";
    c.lineJoin = "round";
    const small = this.w < 560,
      size = small ? 4 : 7;
    const line = (pts, color, width, dash = [], fill = false) => {
      c.beginPath();
      let connected = false;
      for (const p of pts) {
        if (!p) {
          connected = false;
          continue;
        }
        const [x, y] = this.screen(p);
        if (connected) c.lineTo(x, y);
        else c.moveTo(x, y);
        connected = true;
      }
      if (fill) {
        c.closePath();
        c.fillStyle = "#088a6512";
        c.fill();
      }
      c.strokeStyle = color;
      c.lineWidth = width;
      c.setLineDash(dash);
      c.stroke();
      c.setLineDash([]);
    };
    const area = this.mode === "draw" ? this.draft : polygon;
    if (area.length) line(area, "#138060", 2, [6, 5], true);
    const steps = task.ordered_traversals;
    const done = new Map(),
      first = new Map();
    for (const s of steps) {
      if (!first.has(s.edge_id)) first.set(s.edge_id, s);
      if (s.end_m <= t * task.speed_mps + 1e-7) done.set(s.edge_id, s.repeat ? purple : green);
    }
    for (const e of edges) line(e.geometry, "#ffffffee", size + 5);
    for (const e of edges) {
      const step = first.get(e.id);
      const color = e.closed
        ? "#dc5249"
        : e.zone === "boundary"
          ? "#e79823"
          : step
            ? done.get(e.id) || blue
            : task.target_edge_ids.includes(e.id)
              ? "#b27b34"
              : "#aab6b5";
      line(e.geometry, color, step ? size : size - 1, step ? [] : [7, 7]);
      if (!step) continue;
      let prev = e.geometry[0],
        remaining = e.length / 2;
      for (const p of e.geometry.slice(1)) {
        const d = distance(prev, p);
        if (d >= remaining) {
          const ratio = remaining / d;
          c.save();
          c.translate(...this.screen(prev.map((v, i) => v + (p[i] - v) * ratio)));
          c.rotate(Math.atan2(prev[1] - p[1], p[0] - prev[0]) + (step.from === e.u ? 0 : Math.PI));
          c.beginPath();
          c.moveTo(-3, -4);
          c.lineTo(2, 0);
          c.lineTo(-3, 4);
          c.lineWidth = 5;
          c.strokeStyle = color;
          c.stroke();
          c.lineWidth = 2;
          c.strokeStyle = "white";
          c.stroke();
          c.restore();
          break;
        }
        remaining -= d;
        prev = p;
      }
    }
    for (const [key, color, width] of [
      ["truth", "#045064", 3],
      ["gnss", "#ef8236", 1.7],
      ["dr", "#cf3d97", 2],
    ]) {
      if (!layers[key]) continue;
      const pts = [];
      for (const r of rows) {
        if (r.t > t) break;
        pts.push(r[key]);
      }
      line(pts, color, width, key === "gnss" ? [3, 4] : []);
    }
    c.textAlign = "center";
    c.textBaseline = "middle";
    c.font = `bold ${small ? 11 : 13}px Segoe UI, sans-serif`;
    for (const node of map.nodes) {
      const [x, y] = this.screen(point(node));
      const start = node.id === map.start;
      const radius = small ? 9 : 12;
      marker(c, x, y, radius, start ? "#087e65" : "white", start ? "white" : "#254a65", 2);
      c.fillStyle = start ? "white" : "#233e55";
      c.fillText(node.id, x, y + 0.4, 2 * radius - 3);
      if (start) {
        const label = "起点 " + node.id,
          w = Math.min(100, c.measureText(label).width + 18);
        const left = Math.max(5, Math.min(this.w - w - 5, x - w - 15));
        const top = y < 110 ? y + 18 : y - 41;
        c.beginPath();
        c.roundRect(left, top, w, 24, 5);
        c.fillStyle = "#087e65";
        c.fill();
        c.fillStyle = "white";
        c.fillText(label, left + w / 2, top + 12, w - 8);
      }
    }
    if (pose) {
      c.save();
      c.translate(...this.screen(point(pose)));
      c.rotate(-pose.psi);
      c.scale(small ? 0.8 : 1, small ? 0.8 : 1);
      marker(c, 0, 0, 21, "#ee8a2633");
      c.beginPath();
      c.moveTo(16, 0);
      c.lineTo(-11, -11);
      c.lineTo(-6, 0);
      c.lineTo(-11, 11);
      c.closePath();
      c.fillStyle = "#ee761a";
      c.fill();
      c.strokeStyle = "white";
      c.lineWidth = 2.5;
      c.stroke();
      c.restore();
    }
    for (const p of area) marker(c, ...this.screen(p), 4, "white", "#138060");
  }
}

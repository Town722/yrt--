import { RouteMap } from "./map.mjs";
import { setupReplay } from "./replay.mjs";
import { segments, position, sampleRun, csv, runCSV } from "./simulation.mjs";

const $ = (id) => document.getElementById(id);
const seed = 20261215;
const icon = (name) => `<svg aria-hidden="true"><use href="icons.svg#${name}"/></svg>`;
for (const node of document.querySelectorAll("[data-icon]")) {
  node.insertAdjacentHTML("afterbegin", icon(node.dataset.icon));
  if (node.title) node.setAttribute("aria-label", node.title);
}
const meters = (x) => x.toFixed(1) + " m";
const clock = (x) =>
  [Math.floor(x / 60), Math.floor(x % 60)].map((n) => String(n).padStart(2, "0")).join(":");
let state,
  playing = false,
  frame,
  previous,
  busy = false,
  notice;
const view = new RouteMap($("roads"), $("terrain"), (p, node) => {
  if (busy) return;
  if (view.mode === "draw") {
    view.draft.push(p);
    $("finish").disabled = view.draft.length < 3;
    $("undo").disabled = false;
    view.paint();
  } else if (view.mode === "pick") {
    if (node) replan({ ...state.map, start: node.id });
    else message("请选择路口编号");
  } else if (node) message(`路口 ${node.id} · E ${node.e} m · N ${node.n} m`);
});
function message(text) {
  clearTimeout(notice);
  $("message").textContent = text;
  $("message").hidden = false;
  notice = setTimeout(() => ($("message").hidden = true), 2600);
}
function mode(name) {
  pause();
  view.mode = name;
  view.draft = [];
  for (const key of ["pan", "draw", "pick"]) $(key).classList.toggle("active", key === name);
  $("editing").hidden = name !== "draw";
  $("undo").disabled = $("finish").disabled = true;
  $("roads").style.cursor = name === "pan" ? "grab" : "crosshair";
  view.paint();
}
for (const name of ["pan", "draw", "pick"])
  $(name).onclick = () => mode(view.mode === name ? "pan" : name);
$("undo").onclick = () => {
  view.draft.pop();
  $("finish").disabled = view.draft.length < 3;
  $("undo").disabled = !view.draft.length;
  view.paint();
};
$("cancel").onclick = () => mode("pan");
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape") mode("pan");
});
$("finish").onclick = () => replan(state.map, view.draft, []);
$("clear").onclick = () => replan(state.map, [], []);
$("in").onclick = () => view.zoom(1.25);
$("out").onclick = () => view.zoom(0.8);
$("fit").onclick = () => view.fit();
$("follow").onclick = () => {
  if (!state?.pose) return;
  view.center = [state.pose.e, state.pose.n];
  view.refresh();
};

async function replan(
  map,
  polygon = state.polygon,
  retained = state.task.target_edge_ids,
  scene = state.scene,
) {
  if (busy) return;
  busy = true;
  pause();
  try {
    const res = await fetch("/plan", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ map, polygon, retained }),
    });
    const data = await res.json();
    if (!res.ok) throw Error(data.error);
    const fit = !state || state.map.nodes !== map.nodes;
    const parts = segments(data.task, data.edges);
    const rows = sampleRun(data.task, parts, [], seed);
    state = { ...data, scene, map, polygon, parts, events: [], checks: [], rows, t: 0, layers: {} };
    $("message").hidden = true;
    view.data = state;
    summary();
    mode("pan");
    if (fit) view.fit();
    render(0);
    if (data.task.uncovered_edges.length || !parts.length) message(data.task.warnings[0]);
  } catch (err) {
    message(err.message);
    if (state) $("start").value = state.map.start;
  } finally {
    busy = false;
    if (state) $("scene").value = state.scene;
  }
}
async function load(scene) {
  try {
    const map = await (await fetch(scene + ".json")).json();
    await replan(map, [], [], scene);
  } catch {
    message("路网读取失败，请检查本地服务");
  }
}
$("scene").onchange = (e) => load(e.target.value);
$("start").onchange = (e) => replan({ ...state.map, start: e.target.value });
$("plan").onclick = () => replan(state.map);
$("import").onclick = () => $("file").click();
$("file").onchange = async (e) => {
  const file = e.target.files[0];
  if (!file) return;
  try {
    if (file.size > 1900000) throw Error();
    await replan(JSON.parse(await file.text()), [], [], "external");
  } catch {
    message("请导入小于 1.9 MB 的路网 JSON");
  }
  e.target.value = "";
};
const tabs = document.querySelectorAll("[data-tab]");
for (const tab of tabs)
  tab.onclick = () => {
    for (const item of tabs) {
      item.classList.toggle("selected", item === tab);
      $(item.dataset.tab).hidden = item !== tab;
    }
    document.querySelector(".scroll").scrollTop = 0;
  };
function row(list, title, subtitle, symbol) {
  const div = document.createElement("div");
  div.className = "row";
  div.innerHTML = icon(symbol) + "<div><b></b><small></small></div>";
  div.querySelector("b").textContent = title;
  div.querySelector("small").textContent = subtitle;
  $(list).append(div);
  return div;
}
function lists() {
  const { map, edges, task } = state;
  $("roadList").replaceChildren();
  for (const edge of edges) {
    const { id, u, v, zone, stairs, closed, confirmed, length } = edge;
    const status = stairs
      ? "楼梯"
      : closed
        ? "已封闭"
        : !confirmed
          ? "未确认"
          : zone === "boundary"
            ? "触边排除"
            : zone === "outside"
              ? "区域外"
              : task.uncovered_edges.some((r) => r.edge_id === id)
                ? "不可达"
                : "已选中";
    const div = row(
      "roadList",
      `${id} · ${u} ↔ ${v}`,
      `${meters(length)} · ${status}`,
      closed ? "ban" : "route",
    );
    div.classList.toggle("blocked", !!closed);
    if (stairs) continue;
    const button = document.createElement("button");
    button.textContent = closed ? "开放" : confirmed ? "封闭" : "确认通行";
    button.onclick = () => {
      const change = closed ? { closed: false } : confirmed ? { closed: true } : { confirmed: true };
      replan({ ...map, edges: map.edges.map((e) => (e.id === id ? { ...e, ...change } : e)) });
    };
    div.append(button);
  }
  $("turnList").replaceChildren();
  const icons = { 直行: "arrow-up", 左转: "corner-up-left", 右转: "corner-up-right", 掉头: "undo-2" };
  state.turns = task.maneuvers.map((m) =>
    row(
      "turnList",
      `${m.node} · ${m.action}  ${m.angle_deg}°`,
      `${meters(m.distance_m)}  ·  ${m.entry} → ${m.exit}${m.action === "掉头" ? " · 需确认空间" : ""}`,
      icons[m.action],
    ),
  );
  if (state.parts.length)
    state.turns.push(row("turnList", `返回 ${task.start}`, meters(task.planned_m), "flag"));
  else $("turnList").textContent = "暂无可行路线";
}
function summary() {
  const { map, scene, task, edges, polygon, parts } = state;
  $("source").textContent = scene === "external" ? "导入路网 · 局部 ENU" : "合成演示，非校园实测";
  $("start").replaceChildren(...map.nodes.map((n) => new Option(n.id, n.id)));
  $("start").value = map.start;
  $("clear").disabled = !polygon.length;
  $("boundary").hidden = !edges.some((e) => e.zone === "boundary");
  $("algorithm").textContent = task.algorithm;
  $("target").textContent = meters(task.target_m);
  $("planned").textContent = meters(task.planned_m);
  $("repeat").textContent = meters(task.repeated_m);
  $("eta").textContent = clock(Math.ceil(task.duration_s));
  const percent = task.uncovered_edges.length
    ? Math.min(99.9, Math.floor(1000 * task.coverage) / 10)
    : task.coverage * 100;
  $("ring").style.setProperty("--p", percent + "%");
  $("percent").textContent = task.target_m ? `${percent}%` : "--";
  $("counts").textContent =
    `目标 ${task.target_edge_ids.length} 段　·　未覆盖 ${task.uncovered_edges.length} 段　·　路口 ${map.nodes.length} 个`;
  $("warning").textContent = task.warnings
    .concat(task.uncovered_edges.map((e) => `${e.edge_id} ${e.reason}`))
    .join("。");
  $("timeline").max = task.duration_s;
  $("duration").textContent = clock(Math.ceil(task.duration_s));
  for (const key of ["play", "reset", "step", "timeline", "follow", "loss", "east", "log"])
    $(key).disabled = !parts.length;
  lists();
}
function render(time) {
  const { task, parts, rows, events, turns } = state;
  const t = (state.t = Math.max(0, Math.min(task.duration_s, time)));
  const ended = t >= task.duration_s;
  const distance = t * task.speed_mps;
  const pose = (state.pose = parts.length ? position(parts, distance) : null);
  const step = pose && task.ordered_traversals[pose.index];
  const sample = ended ? rows.at(-1) : rows[Math.floor(t)];
  $("current").textContent = !step || ended ? "--" : `${step.from} → ${step.to}`;
  $("next").textContent = !step || ended ? "--" : step.to;
  $("distance").textContent = meters(distance);
  $("timeline").value = t;
  $("elapsed").textContent = clock(ended ? Math.ceil(t) : t);
  $("status").lastChild.nodeValue = !step
    ? "无路线"
    : ended
      ? "已返回"
      : playing
        ? "回放中"
        : t
          ? "已暂停"
          : "就绪";
  $("signal").textContent =
    { loss: "失锁", east: "东偏 50 m", normal: "正常噪声" }[sample?.fault] || "--";
  $("signal").classList.toggle("bad", !!sample && sample.fault !== "normal");
  $("eventCount").textContent = `已注入 ${events.length} 次`;
  $("simulate").disabled = !step || ended;
  if (state.highlight !== pose?.index) {
    turns[state.highlight]?.classList.remove("now");
    state.highlight = pose?.index;
    turns[state.highlight]?.classList.add("now");
  }
  for (const key of ["truth", "gnss", "dr"]) state.layers[key] = $(key).checked;
  view.paint();
}
for (const key of ["truth", "gnss", "dr"]) $(key).onchange = () => render(state.t);
function pause() {
  cancelAnimationFrame(frame);
  playing = false;
  $("play").title = "播放";
  $("play").setAttribute("aria-label", "播放");
  $("play").innerHTML = icon("play");
  if (state) render(state.t);
}
function tick(now) {
  const t = state.t + ((now - previous) / 1000) * Number($("rate").value);
  previous = now;
  render(t);
  if (t >= state.task.duration_s) pause();
  else frame = requestAnimationFrame(tick);
}
$("play").onclick = () => {
  if (playing) return pause();
  if (state.t >= state.task.duration_s) render(0);
  playing = true;
  $("play").title = "暂停";
  $("play").setAttribute("aria-label", "暂停");
  $("play").innerHTML = icon("pause");
  previous = performance.now();
  frame = requestAnimationFrame(tick);
};
$("reset").onclick = () => {
  pause();
  state.events = [];
  state.checks = [];
  state.rows = sampleRun(state.task, state.parts, [], seed);
  render(0);
};
$("simulate").onclick = () => {
  pause();
  const step = state.task.ordered_traversals[state.pose.index];
  const event = {
    at: state.t,
    node: step.to,
    edge_id: step.edge_id,
    issue: $("issue").value,
    confirmed: false,
  };
  state.checks.push(event);
  $("problem").textContent =
    `${event.issue} · 当前道路 ${step.edge_id}，下一节点 ${step.to}。回放已暂停，请人工核实计划路线。`;
  $("confirm").showModal();
};
$("confirm").oncancel = (e) => e.preventDefault();
$("ack").onclick = () => {
  state.checks.at(-1).confirmed = true;
  $("confirm").close();
};
$("step").onclick = () => {
  pause();
  render(state.t + 1);
};
$("timeline").oninput = (e) => {
  const t = Number(e.target.value);
  pause();
  render(t);
};
for (const kind of ["loss", "east"])
  $(kind).onclick = () => {
    const { task, parts, events, t } = state;
    const duration = kind === "loss" ? 30 : 12,
      at = Math.floor(t);
    if (at + duration > task.duration_s) return message("剩余时间不足，请回退时间轴");
    if (events.some((ev) => at < ev.at + ev.duration && at + duration > ev.at))
      return message("当前时段与已有异常重叠");
    events.push({ kind, at, duration });
    state.rows = sampleRun(task, parts, events, seed);
    render(t);
  };
function download(name, body) {
  const a = document.createElement("a");
  const json = name.endsWith(".json");
  a.href = URL.createObjectURL(
    new Blob([json ? JSON.stringify(body, null, 2) : body], {
      type: json ? "application/json" : "text/csv",
    }),
  );
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 2000);
}
$("export").onclick = () => {
  $("exports").hidden = !$("exports").hidden;
};
document.addEventListener("click", (e) => {
  if (!e.target.closest("#export")) $("exports").hidden = true;
});
$("network").onclick = () => download("network.json", state.map);
const mission = () => ({
  ...state.task,
  seed,
  events: state.events,
  manual_checks: state.checks,
  source_version: "sim-odo-1.0",
});
$("task").onclick = () => download("mission.json", mission());
$("directions").onclick = () => {
  const keys = ["node", "entry", "exit", "distance_m", "angle_deg", "action"];
  download("maneuvers.csv", csv([keys, ...state.task.maneuvers.map((m) => keys.map((k) => m[k]))]));
};
const recorded = () => state.rows.filter((r) => r.t <= state.t);
$("log").onclick = () => download("run.csv", runCSV(recorded(), seed));
$("report").onclick = () => {
  const rows = recorded();
  function rmse(key) {
    const valid = rows.filter((r) => r[key] && r.truth);
    if (!valid.length) return null;
    return Math.sqrt(
      valid.reduce((sum, r) => sum + (r[key][0] - r.truth[0]) ** 2 + (r[key][1] - r.truth[1]) ** 2, 0) /
        valid.length,
    );
  }
  const completed = new Set(
    state.task.ordered_traversals
      .filter((s) => s.end_m <= state.t * state.task.speed_mps + 1e-7)
      .map((s) => s.edge_id),
  );
  const length = state.edges.reduce((sum, e) => sum + (completed.has(e.id) ? e.length : 0), 0);
  download("report.json", {
    ...mission(),
    elapsed_s: state.t,
    completed_edge_ids: [...completed],
    completed_coverage: state.task.target_m ? length / state.task.target_m : 0,
    gnss_rmse_m: rmse("gnss"),
    odo_rmse_m: rmse("dr"),
    gnss_missing: rows.filter((r) => !r.gnss).length,
  });
};
setupReplay(pause, message);
load("forest");

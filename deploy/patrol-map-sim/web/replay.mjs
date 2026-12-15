const $ = (id) => document.getElementById(id);

function flag(s) {
  if (!/^(0|1|true|false)$/i.test(s)) throw Error("有效位必须为 0/1 或 true/false");
  return /^(1|true)$/i.test(s);
}
function number(s, max = 1e6) {
  if (!s || !Number.isFinite(Number(s)) || Math.abs(Number(s)) > max) throw Error("无效数值或坐标越界");
  return Number(s);
}
export function validate(rows) {
  if (!rows.length) throw Error("定位数据为空");
  let first, previous;
  const result = rows.map((r, index) => {
    if (!/^\d{1,22}$/.test(r.t_ns)) throw Error("t_ns 须为纳秒整数");
    const t = BigInt(r.t_ns);
    if (index && previous >= t) throw Error("时间必须严格递增");
    first ??= t;
    previous = t;
    if (r.crs && r.crs !== "LOCAL_ENU_M") throw Error("仅支持 LOCAL_ENU_M");
    if (r.origin_lat || r.origin_lon) {
      number(r.origin_lat, 90);
      number(r.origin_lon, 180);
    }
    if (r.origin_lat !== rows[0].origin_lat || r.origin_lon !== rows[0].origin_lon)
      throw Error("ENU 原点变化");
    const p = flag(r.valid) ? [number(r.e), number(r.n)] : null;
    const heading = r.heading_valid !== undefined && flag(r.heading_valid) ? number(r.psi) : null;
    const truth = r.truth_e || r.truth_n ? [number(r.truth_e), number(r.truth_n)] : null;
    return { t: Number(t - first) / 1e9, p, truth, heading };
  });
  if (!result.some((r) => r.p)) throw Error("没有有效定位点");
  return result;
}

export function setupReplay(pause, message) {
  let rows, frame, index, offset, project;
  const slider = $("csvTime"),
    c = $("track").getContext("2d");
  function stop() {
    cancelAnimationFrame(frame);
    frame = null;
    $("csvPlay").querySelector("use").setAttribute("href", "icons.svg#play");
  }
  function draw() {
    slider.value = index;
    const current = rows[index];
    $("csvStatus").textContent =
      `${current.t.toFixed(3)} s · ${current.p ? "有效" : "定位无效，待人工确认"}`;
    c.clearRect(0, 0, 900, 480);
    for (const [key, color] of [
      ["truth", "#087e65"],
      ["p", "#3477e5"],
    ]) {
      let connected = false;
      c.lineWidth = 3;
      c.strokeStyle = color;
      c.beginPath();
      for (let i = 0; i <= index; i++) {
        const p = rows[i][key];
        if (!p) {
          connected = false;
          continue;
        }
        const [x, y] = project(p);
        if (connected) c.lineTo(x, y);
        else c.moveTo(x, y);
        connected = true;
      }
      c.stroke();
    }
    if (current.p) {
      c.save();
      c.translate(...project(current.p));
      c.fillStyle = "#2148ac";
      c.beginPath();
      c.arc(0, 0, 7, 0, Math.PI * 2);
      c.fill();
      if (current.heading !== null) {
        c.rotate(-current.heading);
        c.fillRect(0, -2, 22, 4);
      }
      c.restore();
    }
  }
  function tick(now) {
    const start = index;
    while (index + 1 < rows.length && rows[index + 1].t <= (now - offset) / 1000) {
      index++;
      if (!rows[index].p) {
        stop();
        break;
      }
    }
    if (start !== index) draw();
    if (index === rows.length - 1) stop();
    if (frame) frame = requestAnimationFrame(tick);
  }
  $("replay").onclick = () => {
    pause();
    $("csvFile").click();
  };
  $("csvFile").onchange = async (e) => {
    const file = e.target.files[0];
    if (!file) return;
    try {
      if (file.size > 1800000) throw Error("请选择不超过 1.8 MB 的定位 CSV");
      const response = await fetch("/replay", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ text: await file.text() }),
      });
      const data = await response.json();
      if (!response.ok) throw Error(data.error);
      rows = validate(data);
      const pts = rows.flatMap((r) => [r.p, r.truth]).filter(Boolean);
      const [x, y] = [0, 1].map((i) => pts.map((p) => p[i]));
      const a = Math.min(...x),
        b = Math.max(...x),
        d = Math.min(...y),
        f = Math.max(...y);
      const k = Math.min(830 / Math.max(1, b - a), 410 / Math.max(1, f - d));
      project = ([e, n]) => [450 + (e - (a + b) / 2) * k, 240 - (n - (d + f) / 2) * k];
      index = 0;
      slider.max = rows.length - 1;
      const versions = [...new Set(data.map((r) => r.source_version || "版本未知"))];
      $("metadata").textContent =
        `${versions.join("、")} · 局部 ENU (m) · 蓝色定位${rows.some((r) => r.truth) ? " · 绿色真值" : ""} · ${rows.length} 帧`;
      draw();
      $("viewer").showModal();
    } catch (err) {
      message(err.message);
    }
    e.target.value = "";
  };
  $("close").onclick = () => $("viewer").close();
  $("viewer").onclose = stop;
  slider.oninput = () => {
    stop();
    index = Number(slider.value);
    draw();
  };
  $("csvPlay").onclick = () => {
    if (frame) return stop();
    if (index === rows.length - 1) {
      index = 0;
      draw();
    }
    offset = performance.now() - rows[index].t * 1000;
    $("csvPlay").querySelector("use").setAttribute("href", "icons.svg#pause");
    frame = requestAnimationFrame(tick);
  };
}

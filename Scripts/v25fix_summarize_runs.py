#!/usr/bin/env python3
"""Summarize V25_fix branch reproduction runs into CSV/Markdown."""
from __future__ import annotations

import argparse
import csv
import json
import re
from pathlib import Path

BLIND_RE = re.compile(r"盲行\s*([0-9.]+)s/([0-9.]+)m")


def num(r: dict, k: str) -> float:
    try:
        return float(r.get(k, "") or "nan")
    except Exception:
        return float("nan")


def trace_metrics(path: Path) -> dict:
    if not path.exists():
        return {}
    rows = list(csv.DictReader(path.open(encoding="utf-8-sig", newline="")))
    if not rows:
        return {"trace_rows": 0}
    first_stop = next((i for i, r in enumerate(rows) if num(r, "plan_stop") > 0.5), None)
    edge = [i for i, r in enumerate(rows) if num(r, "edge_pressed") > 0.5]
    oob = [i for i, r in enumerate(rows) if num(r, "out_of_bounds") > 0.5]
    blind_resets = 0
    blind_segments = []
    last_t = None
    seg_start = None
    max_blind_t = 0.0
    max_blind_d = 0.0
    status3_run = 0
    max_status3_run = 0
    yaw_max = 0.0
    for r in rows:
        m = BLIND_RE.search(r.get("branch_note", ""))
        t = num(r, "t")
        if m:
            bt, bd = float(m.group(1)), float(m.group(2))
            max_blind_t = max(max_blind_t, bt)
            max_blind_d = max(max_blind_d, bd)
            if last_t is not None and bt + 0.15 < last_t:
                blind_resets += 1
                if seg_start is not None:
                    blind_segments.append(round(last_t, 3))
                seg_start = t
            last_t = bt
        elif last_t is not None:
            blind_segments.append(round(last_t, 3))
            last_t = None
        st = num(r, "vision_status")
        if st == 3:
            status3_run += 1
            max_status3_run = max(max_status3_run, status3_run)
        else:
            status3_run = 0
        yaw_max = max(yaw_max, abs(num(r, "dbg_yaw")))
    if last_t is not None:
        blind_segments.append(round(last_t, 3))

    def ext(k: str, mode: str):
        bi, bv = 0, float("inf") if mode == "min" else -float("inf")
        for i, r in enumerate(rows):
            v = num(r, k)
            if v != v:
                continue
            if (mode == "min" and v < bv) or (mode == "max" and v > bv):
                bi, bv = i, v
        return bv, bi

    env_min, env_i = ext("min_env_clear_m", "min")
    wheel_min, wheel_i = ext("min_wheel_clear_m", "min")
    prog_max, prog_i = ext("branch_progress_m", "max")
    lat_max, lat_i = ext("branch_lat_m", "max")
    return {
        "trace_rows": len(rows),
        "duration_s": num(rows[-1], "t"),
        "first_stop_idx": first_stop if first_stop is not None else "",
        "first_stop_t": num(rows[first_stop], "t") if first_stop is not None else "",
        "first_stop_reason": rows[first_stop].get("stop_reason", "") if first_stop is not None else "",
        "edge_samples_trace": len(edge),
        "edge_first_idx": edge[0] if edge else "",
        "edge_last_idx": edge[-1] if edge else "",
        "oob_samples_trace": len(oob),
        "env_min_trace": env_min,
        "env_min_idx": env_i,
        "wheel_min_trace": wheel_min,
        "wheel_min_idx": wheel_i,
        "progress_max_trace": prog_max,
        "progress_max_idx": prog_i,
        "branch_lat_max_abs_trace": lat_max,
        "yaw_max_trace": yaw_max,
        "blind_max_s": max_blind_t,
        "blind_max_m": max_blind_d,
        "blind_reset_count": blind_resets,
        "blind_segment_max_s": max(blind_segments) if blind_segments else 0.0,
        "status3_max_frames": max_status3_run,
    }


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("root", type=Path)
    args = ap.parse_args()
    records = []
    for run_csv in sorted(args.root.rglob("branch_runs.csv")):
        # Aggregated copied per-case files at round root duplicate case dir.
        if run_csv.parent.name.startswith("J") and run_csv.parent.parent.name.startswith("round"):
            case_dir = run_csv.parent
        else:
            continue
        with run_csv.open(encoding="utf-8-sig", newline="") as f:
            row = next(csv.DictReader(f))
        trace = next(case_dir.glob("branch_trace_*.csv"), None)
        rec = {
            "round": case_dir.parent.name,
            "case": row.get("tag", case_dir.name),
            "progress_m": num(row, "progress_m"),
            "pass": int(num(row, "pass")),
            "clean_pass": int(num(row, "clean_pass")),
            "min_env_clear_m": num(row, "min_env_clear_m"),
            "edge_pressed_samples": int(num(row, "edge_pressed_samples")),
            "oob_samples": int(num(row, "oob_samples")),
            "collisions": int(num(row, "collisions")),
            "blind_time_s": num(row, "blind_time_s"),
            "blind_dist_m": num(row, "blind_dist_m"),
            "stop_reason": row.get("stop_reason", ""),
        }
        rec.update(trace_metrics(trace) if trace else {})
        records.append(rec)

    out_csv = args.root / "run_summary.csv"
    fields = list(records[0].keys()) if records else []
    with out_csv.open("w", encoding="utf-8-sig", newline="") as f:
        w = csv.DictWriter(f, fieldnames=fields)
        w.writeheader()
        w.writerows(records)

    by_case: dict[str, list[dict]] = {}
    for r in records:
        by_case.setdefault(r["case"], []).append(r)
    lines = [f"# {args.root.name} 复现汇总", "", f"总进程数：{len(records)}", ""]
    for case, rs in sorted(by_case.items()):
        lines.append(f"## {case}")
        lines.append("")
        lines.append("| 轮次 | pass | clean | progress | env最小 | 压边帧 | OOB | 首次停车t | 原因 | 盲行峰值s/m | 盲行重置 | 最长盲行段s |")
        lines.append("|---|---:|---:|---:|---:|---:|---:|---:|---|---:|---:|---:|")
        for r in rs:
            lines.append(
                f"| {r['round']} | {r['pass']} | {r['clean_pass']} | {r['progress_m']:.2f} | "
                f"{r['min_env_clear_m']:.3f} | {r['edge_pressed_samples']} | {r['oob_samples']} | "
                f"{r.get('first_stop_t','')} | {r['stop_reason'] or r.get('first_stop_reason','')} | "
                f"{r.get('blind_max_s',0):.1f}/{r.get('blind_max_m',0):.2f} | "
                f"{r.get('blind_reset_count',0)} | {r.get('blind_segment_max_s',0):.1f} |"
            )
        lines.append("")
    out_md = args.root / "run_summary.md"
    out_md.write_text("\n".join(lines), encoding="utf-8")
    (args.root / "run_summary.json").write_text(json.dumps(records, ensure_ascii=False, indent=2), encoding="utf-8")
    print(out_md)
    print("\n".join(lines))


if __name__ == "__main__":
    main()

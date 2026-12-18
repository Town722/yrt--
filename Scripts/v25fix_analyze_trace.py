#!/usr/bin/env python3
"""Summarize V2.5 branch trace CSVs without changing simulator behavior.

Usage:
  python v25fix_analyze_trace.py <branch_trace.csv> [<more.csv>]
  python v25fix_analyze_trace.py --root <evidence-root>
"""
from __future__ import annotations

import argparse
import csv
import math
from pathlib import Path

INTEREST = [
    "t", "s_main", "main_lat", "speed", "steer_cmd_deg", "steer_act_deg",
    "plan_valid", "plan_stop", "avail", "stop_reason", "branch_note",
    "junc_in_range", "branch_progress_m", "branch_lat_m", "branch_half_width_m",
    "min_wheel_clear_m", "min_env_clear_m", "edge_pressed", "out_of_bounds",
    "vision_status", "conf", "dbg_juncx", "dbg_anchor", "dbg_arcx", "dbg_yaw",
    "dbg_done", "raw_junc_n", "raw_cand_x", "raw_cand_conf", "raw_cand_state",
    "raw_cand_hasL", "raw_cand_hasR", "raw_any_x", "raw_any_state",
    "raw_any_conf", "raw_any_hasL", "raw_any_hasR", "seg_quality", "fit_q",
    "vf_factor", "valid_frac", "rms", "vcnt", "vtot", "rows_vis",
]


def fnum(row: dict, key: str, default: float = float("nan")) -> float:
    try:
        v = row.get(key, "")
        if v is None or v == "":
            return default
        return float(v)
    except Exception:
        return default


def event_lines(rows: list[dict]) -> list[str]:
    lines: list[str] = []
    keys = [
        "plan_stop", "stop_reason", "branch_note", "vision_status",
        "dbg_done", "raw_cand_state", "raw_any_state", "avail",
        "junc_in_range", "edge_pressed", "out_of_bounds",
    ]
    last = {}
    for i, r in enumerate(rows):
        changes = []
        for k in keys:
            v = r.get(k, "")
            if k not in last or last[k] != v:
                # Ignore noisy empty->empty and repeated raw state jitter is still useful.
                if k in last or v not in ("", "0"):
                    changes.append(f"{k}={v}")
                last[k] = v
        if changes:
            lines.append(fmt_row(i, r, ",".join(changes)))
    return lines


def fmt_row(i: int, r: dict, change: str = "") -> str:
    vals = []
    for k in INTEREST:
        if k in ("stop_reason", "branch_note", "raw_cand_state", "raw_any_state"):
            v = r.get(k, "")
            if v:
                vals.append(f"{k}='{v}'")
        else:
            x = fnum(r, k)
            if not math.isnan(x):
                if k in ("t", "s_main", "branch_progress_m", "dbg_juncx", "dbg_anchor", "dbg_arcx"):
                    vals.append(f"{k}={x:.2f}")
                elif k in ("speed", "steer_cmd_deg", "steer_act_deg", "branch_lat_m", "min_env_clear_m", "conf", "dbg_yaw", "fit_q", "valid_frac"):
                    vals.append(f"{k}={x:.3f}")
                elif k in ("plan_stop", "avail", "dbg_done", "edge_pressed", "vision_status", "raw_junc_n", "vcnt", "vtot"):
                    vals.append(f"{k}={x:.0f}")
    prefix = f"[{i:04d}] "
    if change:
        prefix += "CHANGE " + change + " | "
    return prefix + " ".join(vals)


def analyze(path: Path, max_events: int = 120) -> str:
    with path.open("r", encoding="utf-8-sig", newline="") as f:
        rows = list(csv.DictReader(f))
    out = [f"=== {path} ===", f"rows={len(rows)}"]
    if not rows:
        return "\n".join(out)

    first_stop = next((i for i, r in enumerate(rows) if fnum(r, "plan_stop") > 0.5), None)
    first_bad_vision = next((i for i, r in enumerate(rows) if fnum(r, "vision_status", 1) != 1 or fnum(r, "conf", 1) < 0.30), None)
    edge_idx = [i for i, r in enumerate(rows) if fnum(r, "edge_pressed") > 0.5]
    oob_idx = [i for i, r in enumerate(rows) if fnum(r, "out_of_bounds") > 0.5]

    def ext(key: str, mode: str = "min") -> tuple[float, int]:
        best_i = 0
        best = math.inf if mode == "min" else -math.inf
        for i, r in enumerate(rows):
            x = fnum(r, key)
            if math.isnan(x):
                continue
            if (mode == "min" and x < best) or (mode == "max" and x > best):
                best, best_i = x, i
        return best, best_i

    pmax, pi = ext("branch_progress_m", "max")
    ymax, yi = ext("dbg_yaw", "max")
    envmin, ei = ext("min_env_clear_m", "min")
    wheelmin, wi = ext("min_wheel_clear_m", "min")
    latmax, li = ext("branch_lat_m", "max")
    steermin, smin_i = ext("steer_cmd_deg", "min")
    steermax, smax_i = ext("steer_cmd_deg", "max")
    out += [
        f"final: {fmt_row(len(rows)-1, rows[-1])}",
        f"progress_max={pmax:.3f}@{pi} yaw_max={ymax:.3f}@{yi} lat_max={latmax:.3f}@{li}",
        f"clear_min env={envmin:.3f}@{ei} wheel={wheelmin:.3f}@{wi}",
        f"steer_cmd range=[{steermin:.2f}@{smin_i},{steermax:.2f}@{smax_i}]",
        f"first_stop_idx={first_stop} first_bad_vision_idx={first_bad_vision} edge_n={len(edge_idx)} edge_range=({edge_idx[0] if edge_idx else '-'},{edge_idx[-1] if edge_idx else '-'}) oob_n={len(oob_idx)}",
    ]
    if first_stop is not None:
        lo, hi = max(0, first_stop - 8), min(len(rows), first_stop + 4)
        out.append(f"-- around first stop [{lo},{hi}) --")
        out.extend(fmt_row(i, rows[i]) for i in range(lo, hi))
    elif first_bad_vision is not None and first_bad_vision > 0:
        lo, hi = max(0, first_bad_vision - 8), min(len(rows), first_bad_vision + 8)
        out.append(f"-- around first bad vision [{lo},{hi}) --")
        out.extend(fmt_row(i, rows[i]) for i in range(lo, hi))

    ev = event_lines(rows)
    if len(ev) > max_events:
        # Keep first 40 and last 80; transition near failure usually at end.
        ev = ev[:40] + [f"... {len(ev)-120} events omitted ..."] + ev[-80:]
    out.append("-- state changes --")
    out.extend(ev[:max_events])
    return "\n".join(out)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("paths", nargs="*", type=Path)
    ap.add_argument("--root", type=Path)
    args = ap.parse_args()
    paths = list(args.paths)
    if args.root:
        paths.extend(sorted(args.root.rglob("branch_trace_*.csv")))
    for p in sorted(set(paths)):
        print(analyze(p))
        print()


if __name__ == "__main__":
    main()

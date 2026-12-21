"""Summarise test runs recorded with  track_box.py --log run01.csv   (Team VisionCore, CO4204 B2).

Run:   python analyse_runs.py run01.csv run02.csv        (or: python analyse_runs.py run*.csv)
Output: a table on screen, results_summary.csv (for Excel) and results_summary.md (for the report).

  measured %   frames where the pose was really measured from markers
  held %       frames bridged by holding the last pose (markers hidden)
  lost %       frames after the first pose where tracking was lost;  losses = how many separate times
  longest gap  longest time without a measured pose
  jitter       spread of the pose in the stillest 1 s of the run (hold the box still for a few seconds!)
               It is only a noise figure if the box really was still in that second.
"""
import argparse
import csv
import glob
import os

import numpy as np


def load(path):
    with open(path, newline="") as f:
        rows = list(csv.DictReader(f))
    if not rows:
        return None
    return {k: np.array([float(r[k]) if r[k] not in ("", None) else np.nan for r in rows]) for k in rows[0]}


def stillest_second(t, pos, quat, ok, fps):
    """Smallest spread over any 1 s window of measured frames: (mm, degrees), or NaN if there is none."""
    best = (np.nan, np.nan)
    for i in range(len(t)):
        j = np.searchsorted(t, t[i] + 1.0)
        if j >= len(t):
            break
        if j - i < max(5, 0.5 * fps) or not ok[i:j].all():
            continue
        mm = np.sqrt(pos[i:j].var(axis=0).sum()) * 1000
        if not mm >= best[0]:                              # also true while best is NaN
            q = quat[i:j] * np.sign(quat[i:j] @ quat[i])[:, None]
            mean = q.mean(axis=0) / np.linalg.norm(q.mean(axis=0))
            ang = 2 * np.degrees(np.arccos(np.clip(np.abs(q @ mean), 0, 1)))
            best = (mm, np.sqrt(np.mean(ang ** 2)))
    return best


def summarise(path):
    d = load(path)
    if d is None or not (d["measured"] == 1).any():
        return None
    first = int(np.argmax(d["measured"] == 1))             # ignore the time before the box is first shown
    d = {k: v[first:] for k, v in d.items()}
    t, measured, valid = d["t"], d["measured"] == 1, d["valid"] == 1
    if len(t) < 2 or t[-1] <= t[0]:
        return None
    lost = ~valid
    seen = np.r_[t[measured], t[-1]]
    fps = (len(t) - 1) / (t[-1] - t[0])
    pos = np.c_[d["x"], d["y"], d["z"]]
    quat = np.c_[d["qx"], d["qy"], d["qz"], d["qw"]]
    jit_mm, jit_deg = stillest_second(t, pos, quat, measured, fps)
    return {"run": os.path.splitext(os.path.basename(path))[0],
            "time s": round(t[-1] - t[0], 1),
            "fps": round(fps, 1),
            "measured %": round(100 * measured.mean(), 1),
            "held %": round(100 * (valid & ~measured).mean(), 1),
            "lost %": round(100 * lost.mean(), 1),
            "losses": int(np.sum(lost[1:] & ~lost[:-1])),
            "longest gap s": round(float(np.diff(seen).max()), 2),
            "markers used": round(float(d["used"][measured].mean()), 2),
            "error px": round(float(np.nanmedian(d["rms_px"])), 2),
            "jitter mm": round(float(jit_mm), 2),
            "jitter deg": round(float(jit_deg), 3)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("logs", nargs="+", help="CSV files from track_box.py --log")
    ap.add_argument("--out", default="results_summary", help="output name without extension")
    args = ap.parse_args()
    # PowerShell does not expand run*.csv, so do it here
    paths = sorted({p for a in args.logs for p in (glob.glob(a) or [a])})
    rows = []
    for p in paths:
        if not os.path.exists(p):
            raise SystemExit("Not found: " + p)
        r = summarise(p)
        if r is None:
            print(f"Skipped {p}: no pose was measured in it")
        else:
            rows.append(r)
    if not rows:
        raise SystemExit("Nothing to summarise.")
    keys = list(rows[0])
    show = [[("-" if r[k] != r[k] else str(r[k])) for k in keys] for r in rows]    # NaN -> "-"
    if len(rows) > 1:
        mean = ["mean"]
        for k in keys[1:]:
            v = [r[k] for r in rows if r[k] == r[k]]
            mean.append(f"{np.mean(v):.2f}" if v else "-")
        show.append(mean)
    lines = ["| " + " | ".join(keys) + " |", "|" + "---|" * len(keys)] + ["| " + " | ".join(r) + " |" for r in show]
    print("\n".join(lines))
    with open(args.out + ".md", "w") as f:
        f.write("\n".join(lines) + "\n")
    with open(args.out + ".csv", "w", newline="") as f:
        csv.writer(f).writerows([keys] + show)
    print(f"\nSaved {args.out}.md and {args.out}.csv")


if __name__ == "__main__":
    main()

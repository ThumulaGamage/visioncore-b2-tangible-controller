"""Learn where each marker sits on the box (the "box model") from a short video.

Why: gluing six markers perfectly is hard. Instead, we film the box while turning it slowly,
measure the pose of every visible marker in each frame, and work out the fixed transform
between markers that are seen together. Averaging over many frames removes the noise.

Run:   python build_box_model.py
       Turn the box slowly so every face is seen together with a neighbouring face.
       Frames with 2+ markers are recorded automatically.  S = compute and save, Q = quit.
Output: box_model.json (3-D corners of every marker in the box frame, metres).
The model is checked first. If it does not look like a box, it goes to box_model_rejected.json and
box_model.json is left alone. The model being replaced is kept as box_model_previous.json.
"""
import argparse
import json
import os
import shutil
from collections import defaultdict, deque

import cv2
import numpy as np

from common import (HERE, average_rotations, detect, load_calibration, load_config, make_detector,
                    marker_object_points, open_camera, to_matrix)


def marker_poses(found, K, dist, size_m, max_err_px=2.0):
    """Pose (4x4, camera <- marker) of each detected marker, skipping poor fits."""
    obj = marker_object_points(size_m)
    poses = {}
    for mid, img in found.items():
        ok, rvec, tvec = cv2.solvePnP(obj, img, K, dist, flags=cv2.SOLVEPNP_IPPE_SQUARE)
        if not ok:
            continue
        proj, _ = cv2.projectPoints(obj, rvec, tvec, K, dist)
        if np.sqrt(np.mean(np.sum((proj.reshape(-1, 2) - img) ** 2, axis=1))) > max_err_px:
            continue
        poses[mid] = to_matrix(rvec, tvec)
    return poses


def add_sample(pairs, poses):
    """Store the relative transform for every pair of markers seen together."""
    ids = sorted(poses)
    for a in ids:
        for b in ids:
            if a != b:
                pairs[(a, b)].append(np.linalg.inv(poses[a]) @ poses[b])   # a <- b


def robust_mean(Ts):
    """Average 4x4 transforms, ignoring outliers (e.g. a flipped marker pose)."""
    t = np.array([T[:3, 3] for T in Ts])
    med = np.median(t, axis=0)
    R0 = average_rotations([T[:3, :3] for T in Ts])
    keep = []
    for T in Ts:
        ang = np.degrees(np.arccos(np.clip((np.trace(R0.T @ T[:3, :3]) - 1) / 2, -1, 1)))
        if ang < 10 and np.linalg.norm(T[:3, 3] - med) < 0.01:
            keep.append(T)
    if len(keep) < 3:
        keep = Ts
    M = np.eye(4)
    M[:3, :3] = average_rotations([T[:3, :3] for T in keep])
    M[:3, 3] = np.mean([T[:3, 3] for T in keep], axis=0)
    return M, len(keep)


def build_model(pairs, size_m, min_samples=5):
    """Chain the pairwise transforms into one frame and return {id: 4x3 corners}."""
    counts = defaultdict(int)
    for (a, b), Ts in pairs.items():
        counts[a] += len(Ts)
    if not counts:
        return None, "no frame showed two markers together"
    ref = max(counts, key=counts.get)                 # best-observed marker is the reference
    T_ref = {ref: np.eye(4)}
    queue = deque([ref])
    while queue:                                       # breadth-first over the "seen together" graph
        a = queue.popleft()
        nbrs = sorted([b for (x, b), Ts in pairs.items() if x == a and len(Ts) >= min_samples],
                      key=lambda b: -len(pairs[(a, b)]))
        for b in nbrs:
            if b not in T_ref:
                M, _ = robust_mean(pairs[(a, b)])
                T_ref[b] = T_ref[a] @ M
                queue.append(b)
    obj = np.c_[marker_object_points(size_m), np.ones(4)]
    corners = {mid: (T @ obj.T).T[:, :3] for mid, T in T_ref.items()}
    centre = np.mean([c.mean(axis=0) for c in corners.values()], axis=0)   # box centre = origin
    corners = {mid: c - centre for mid, c in corners.items()}
    return corners, f"reference marker {ref}"


def rotations(r):
    """Rotation matrices (n x 3 x 3) of n rotation vectors."""
    angle = np.linalg.norm(r, axis=1)[:, None, None] + 1e-12
    x, y, z = (r / angle[:, :, 0]).T
    o = np.zeros_like(x)
    k = np.array([[o, -z, y], [z, o, -x], [-y, x, o]]).transpose(2, 0, 1)
    return np.eye(3) + np.sin(angle) * k + (1 - np.cos(angle)) * k @ k


def refine_model(corners, observations, K, dist, cfg, iters=40, max_frames=400):
    """Bundle adjustment: find the marker poses on the box AND the box pose in every frame together,
    so that all markers are drawn as close as possible to where the camera saw them.

    Every marker stays an exact flat square of the printed size, which also fixes the scale.
    Solved with Levenberg-Marquardt. The box poses are eliminated first (Schur complement), so only a
    small system for the markers is left. Large errors count less, so a few bad detections do no harm."""
    from track_box import BoxTracker, marker_to_box        # local import avoids a cycle
    size_m = cfg["marker_size_mm"] / 1000.0
    square = marker_object_points(size_m)
    ids = sorted(corners)
    if len(observations) > max_frames:
        observations = [observations[i] for i in np.linspace(0, len(observations) - 1, max_frames).astype(int)]

    # Starting values: marker poses from the pairwise model, box poses from the tracker (loose limit)
    tracker = BoxTracker({**cfg, "max_reproj_error_px": 40.0}, K, dist, corners)
    frames, box = [], []
    for found in observations:
        found = {m: p for m, p in found.items() if m in corners}
        tracker.prev = None
        ok, rvec, tvec, *_ = tracker.estimate(found)
        if ok and len(found) >= 2:
            frames.append(found)
            box.append(np.r_[rvec.ravel(), tvec.ravel()])
    if not frames:
        return corners
    start = marker_to_box(corners, size_m)
    marker = np.array([np.r_[cv2.Rodrigues(start[m][:3, :3])[0].ravel(), start[m][:3, 3]] for m in ids])
    box = np.array(box)
    fi = np.array([i for i, found in enumerate(frames) for _ in found])
    mi = np.array([ids.index(m) for found in frames for m in found])
    seen = np.array([p for found in frames for p in found.values()])

    def residuals(marker, box):
        on_box = square @ rotations(marker[:, :3]).transpose(0, 2, 1) + marker[:, None, 3:]
        cam = on_box[mi] @ rotations(box[:, :3])[fi].transpose(0, 2, 1) + box[fi][:, None, 3:]
        px, _ = cv2.projectPoints(cam.reshape(-1, 3), np.zeros(3), np.zeros(3), K, dist)
        return px.reshape(len(fi), 8) - seen.reshape(len(fi), 8)

    def cost(r):
        return np.sum(np.sqrt(1 + r ** 2) - 1)             # grows like r^2 for small errors, like r for large

    nm, nf, damping = len(ids), len(frames), 1e-3
    r = residuals(marker, box)
    for _ in range(iters):
        jm, jb = np.zeros((len(fi), 8, 6)), np.zeros((len(fi), 8, 6))
        for k in range(6):                                 # numerical derivatives, for all frames at once
            step = np.zeros(6)
            step[k] = 1e-6
            jm[:, :, k] = (residuals(marker + step, box) - r) / 1e-6
            jb[:, :, k] = (residuals(marker, box + step) - r) / 1e-6
        w = 1 / np.sqrt(1 + r ** 2)
        wm, wb = jm * w[:, :, None], jb * w[:, :, None]
        A, C, B = np.zeros((nm, 6, 6)), np.zeros((nf, 6, 6)), np.zeros((nf, nm, 6, 6))
        ga, gc = np.zeros((nm, 6)), np.zeros((nf, 6))
        np.add.at(A, mi, wm.transpose(0, 2, 1) @ jm)
        np.add.at(C, fi, wb.transpose(0, 2, 1) @ jb)
        np.add.at(B, (fi, mi), wb.transpose(0, 2, 1) @ jm)
        np.add.at(ga, mi, np.einsum("nij,ni->nj", wm, r))
        np.add.at(gc, fi, np.einsum("nij,ni->nj", wb, r))
        better = False
        while not better and damping < 1e8:
            Ad = A + damping * np.einsum("nii->ni", A)[:, :, None] * np.eye(6)
            Cd = C + damping * np.einsum("nii->ni", C)[:, :, None] * np.eye(6)
            wide = B.transpose(0, 2, 1, 3).reshape(nf, 6, nm * 6)
            solved = np.linalg.solve(Cd, np.concatenate([wide, gc[:, :, None]], axis=2))
            S = -np.einsum("fij,fik->jk", wide, solved[:, :, :-1])
            for m in range(nm):
                S[6 * m:6 * m + 6, 6 * m:6 * m + 6] += Ad[m]
            dm = np.linalg.lstsq(S, -ga.ravel() + np.einsum("fij,fi->j", wide, solved[:, :, -1]), rcond=None)[0]
            db = -solved[:, :, -1] - solved[:, :, :-1] @ dm
            r_new = residuals(marker + dm.reshape(nm, 6), box + db)
            better = cost(r_new) < cost(r)
            damping = damping / 5 if better else damping * 5
        if not better:
            break
        gain = cost(r) - cost(r_new)
        marker, box, r = marker + dm.reshape(nm, 6), box + db, r_new
        if gain < 1e-6 * cost(r):
            break
    R = rotations(marker[:, :3])
    return {m: square @ R[i].T + marker[i, 3:] for i, m in enumerate(ids)}


def outward_normal(c):
    n = np.cross(c[3] - c[0], c[1] - c[0])
    return n / np.linalg.norm(n)


def orient_model(corners, box_length_mm=None):
    """Give the box the same axes and centre every time, whichever marker was seen most.

    In Unity:  +Y runs along the box towards marker 0's end, and marker 3's side faces -Z (the side the
    clipboard's paper is on). Unity mirrors y, so in these OpenCV-style axes the end is at -y.
    Origin = box centre. Along the box that needs a marker opposite marker 0, or box_length_mm in
    config.json; otherwise it is level with the side markers.
    Returns (corners, notes)."""
    if 0 not in corners:
        return corners, ["marker 0 is missing, so the box axes were NOT fixed"]
    notes = []
    normal = {m: outward_normal(c) for m, c in corners.items()}
    mid = {m: c.mean(axis=0) for m, c in corners.items()}
    sides = [m for m in sorted(corners) if abs(normal[m] @ normal[0]) < 0.5]
    if not sides:
        return corners, ["no side markers, so the box axes were NOT fixed"]
    up = normal[0]
    # End flaps are often not square, so take the long axis from the sides when two directions are known.
    _, sv, Vt = np.linalg.svd(np.array([normal[m] for m in sides]))
    if len(sides) >= 2 and sv[1] > 0.5:
        up = Vt[2] * np.sign(Vt[2] @ normal[0])
    front = 3 if 3 in sides else sides[0]
    if front != 3:
        notes.append(f"marker 3 is not on a side, so marker {front} is used as the front")
    y = -up
    z = -(normal[front] - (normal[front] @ up) * up)
    z /= np.linalg.norm(z)
    R = np.array([np.cross(y, z), y, z])                   # rows = new axes
    n = {m: R @ v for m, v in normal.items()}
    p = {m: R @ v for m, v in mid.items()}
    side_mean = np.mean([p[m] for m in sides], axis=0)
    origin = side_mean.copy()
    for axis, name in ((0, "width (X)"), (1, "length (Y)"), (2, "depth (Z)")):
        plus = [p[m][axis] for m in p if n[m][axis] > 0.7]
        minus = [p[m][axis] for m in p if n[m][axis] < -0.7]
        if plus and minus:
            origin[axis] = (np.mean(plus) + np.mean(minus)) / 2
            notes.append(f"{name}: {(np.mean(plus) - np.mean(minus)) * 1000:.0f} mm between markers on opposite faces")
        elif axis == 1 and box_length_mm:
            origin[axis] = p[0][axis] + box_length_mm / 2000.0
    return {m: (R @ c.T).T - origin for m, c in corners.items()}, notes


MAX_TILT = 15      # degrees; the end flaps of a cardboard box are often 10 degrees off


def check_model(corners, observations, K, dist, cfg):
    """Return a list of problems that show the model is wrong (empty = looks like a real box)."""
    from track_box import BoxTracker
    problems = []
    size_mm = cfg["marker_size_mm"]
    normals = {}
    for mid, c in corners.items():
        n = np.cross(c[1] - c[0], c[3] - c[0])
        normals[mid] = n = n / np.linalg.norm(n)
        bend = abs((c[2] - c[0]) @ n) * 1000
        if bend > 0.06 * size_mm:
            problems.append(f"marker {mid}: corners are {bend:.1f} mm out of flat")
        edges = np.array([np.linalg.norm(c[k] - c[(k + 1) % 4]) for k in range(4)]) * 1000
        worst = edges[np.argmax(abs(edges - size_mm))]
        if abs(worst - size_mm) > 0.06 * size_mm:
            problems.append(f"marker {mid}: one side is {worst:.1f} mm, should be {size_mm:.1f} mm")

    # Faces of a box are parallel or at right angles. Blame the marker that disagrees with most others,
    # remove it, and look again, so one bad marker does not make the good ones look bad.
    left = sorted(normals)
    while len(left) > 1:
        off = {}
        for a in left:
            angles = [np.degrees(np.arccos(np.clip(abs(normals[a] @ normals[b]), 0, 1))) for b in left if b != a]
            off[a] = [min(x, 90 - x) for x in angles]
        bad = max(left, key=lambda m: (sum(x > MAX_TILT for x in off[m]), max(off[m])))
        if max(off[bad]) <= MAX_TILT:
            break
        problems.append(f"marker {bad}: tilted {max(off[bad]):.0f} deg from the other faces")
        left.remove(bad)

    # Does each marker agree with the others in the recorded frames?
    tracker = BoxTracker(cfg, K, dist, corners)
    seen, dropped = defaultdict(int), defaultdict(int)
    for found in observations:
        tracker.prev = None
        _, _, _, used, _, _ = tracker.estimate(found)
        for mid in found:
            if mid in corners:
                seen[mid] += 1
                dropped[mid] += mid not in used
    for mid in sorted(corners):
        if seen[mid] < 20:
            problems.append(f"marker {mid}: seen in only {seen[mid]} frames with another marker, show it for longer")
        elif dropped[mid] > 0.3 * seen[mid]:
            problems.append(f"marker {mid}: disagrees with the other markers in {100 * dropped[mid] / seen[mid]:.0f}% of frames")
    return problems


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--camera", help="camera index or video file")
    ap.add_argument("--headless", action="store_true", help="no window; use every frame of a recorded video")
    args = ap.parse_args()
    cfg = load_config()
    K, dist = load_calibration()
    detector, dictionary = make_detector(cfg)
    dictionary_ids = range(dictionary.bytesList.shape[0])
    size_m = cfg["marker_size_mm"] / 1000.0
    ids = set(cfg["marker_ids"])
    cap = open_camera(cfg, args.camera)
    pairs = defaultdict(list)
    observations = []                                      # raw corner detections, for refinement
    frames = 0
    print("Turn the box slowly. S = save model, Q = quit")
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        decoded = detect(detector, gray, dictionary_ids)
        found = {mid: pts for mid, pts in decoded.items() if mid in ids}
        poses = marker_poses(found, K, dist, size_m)
        if len(poses) >= 2:
            add_sample(pairs, poses)
            observations.append({m: found[m] for m in poses})
            frames += 1
        for mid, img in decoded.items():
            color = (0, 255, 0) if mid in poses else (0, 0, 255) if mid in ids else (0, 165, 255)
            cv2.polylines(frame, [img.astype(np.int32)], True, color, 2)
            cv2.putText(frame, str(mid), tuple(img[0].astype(int)), cv2.FONT_HERSHEY_SIMPLEX, 0.8, (255, 0, 0), 2)
        seen = sorted({a for a, _ in pairs})
        cv2.putText(frame, f"frames with 2+ markers: {frames}   markers linked: {seen}   S save  Q quit",
                    (10, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (0, 255, 255), 2)
        if args.headless:
            continue
        if not decoded:
            status = f"No {cfg['aruco_dictionary']} marker detected - show full marker with white margin"
        elif not found:
            status = f"Unexpected IDs {sorted(decoded)} - expected {sorted(ids)}"
        elif not poses:
            status = "Marker detected, pose rejected - hold steady and check focus"
        elif len(poses) == 1:
            status = "One marker ready - show two adjacent faces together"
        else:
            status = f"Recording IDs {sorted(poses)} - rotate slowly"
        cv2.putText(frame, status, (10, 58), cv2.FONT_HERSHEY_SIMPLEX, 0.6, (255, 255, 255), 2)
        cv2.imshow("Build box model", frame)
        k = cv2.waitKey(1) & 0xFF
        if k == ord("s"):
            break
        if k in (ord("q"), 27):
            cap.release(); cv2.destroyAllWindows(); return
    cap.release()
    if not args.headless:
        cv2.destroyAllWindows()

    corners, info = build_model(pairs, size_m)
    if corners is None:
        raise SystemExit("Could not build a model: " + info)
    print("Refining the model with all views together (bundle adjustment)...")
    corners = refine_model(corners, observations, K, dist, cfg)
    corners, notes = orient_model(corners, cfg.get("box_length_mm"))
    for note in notes:
        print("Box: " + note)
    missing = ids - set(corners)
    problems = check_model(corners, observations, K, dist, cfg)
    target = os.path.join(HERE, "box_model.json")
    if problems:
        target = os.path.join(HERE, "box_model_rejected.json")
    elif os.path.exists(target):
        shutil.copyfile(target, os.path.join(HERE, "box_model_previous.json"))
    with open(target, "w") as f:
        json.dump({"marker_size_m": size_m, "info": info,
                   "corners": {str(k): v.round(6).tolist() for k, v in sorted(corners.items())}}, f, indent=2)
    print(f"Saved {os.path.basename(target)} with markers {sorted(corners)} ({info}, {frames} frames).")
    if missing:
        print(f"WARNING: markers {sorted(missing)} were never seen together with another marker - record again.")
    if problems:
        print("\nMODEL REJECTED - box_model.json was not changed:")
        for p in problems:
            print("  - " + p)
        raise SystemExit("Check that these markers are glued flat and that no spare marker is in view, then record again.")
    print("Model check passed.")


if __name__ == "__main__":
    main()

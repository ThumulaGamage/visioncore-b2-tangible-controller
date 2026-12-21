"""Synthetic self-test: renders a virtual marker cube with a KNOWN pose and checks that
the tracker recovers it. No camera needed.   Run:  python tests/synthetic_test.py
"""
import os
import sys
from collections import defaultdict

import cv2
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from build_box_model import add_sample, build_model, check_model, marker_poses, orient_model, refine_model  # noqa: E402
from common import load_config, make_detector, detect, marker_object_points  # noqa: E402
from track_box import BoxTracker                                              # noqa: E402

W, H = 1280, 720
K = np.array([[900.0, 0, 640], [0, 900.0, 360], [0, 0, 1]])
DIST = np.zeros(5)
EDGE, MSIZE = 0.08, 0.06                       # 8 cm cube, 6 cm markers
rng = np.random.default_rng(1)
cfg = load_config()
cfg["marker_size_mm"] = MSIZE * 1000
detector, dictionary = make_detector(cfg)

# face normal (marker z) and marker "up" (y) for IDs 0..5, in the box frame
FACES = {0: ((0, 0, 1), (0, 1, 0)), 1: ((1, 0, 0), (0, 1, 0)), 2: ((0, 0, -1), (0, 1, 0)),
         3: ((-1, 0, 0), (0, 1, 0)), 4: ((0, 1, 0), (0, 0, -1)), 5: ((0, -1, 0), (0, 0, 1))}


def face_frame(mid):
    z, y = np.array(FACES[mid][0], float), np.array(FACES[mid][1], float)
    x = np.cross(y, z)
    return np.c_[x, y, z], z * EDGE / 2


IDEAL = {}
for mid in FACES:
    R, t = face_frame(mid)
    IDEAL[mid] = (R @ marker_object_points(MSIZE).T).T + t

TEX = 400                                      # face texture: white square with the marker in the middle
TEXTURES = {}
for mid in FACES:
    tex = np.full((TEX, TEX), 255, np.uint8)
    m = int(TEX * MSIZE / EDGE)
    off = (TEX - m) // 2
    tex[off:off + m, off:off + m] = cv2.aruco.generateImageMarker(dictionary, mid, m)
    TEXTURES[mid] = tex


def random_rotation():
    q = rng.normal(size=4)
    q /= np.linalg.norm(q)
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def render(R, t, noise=2.0):
    img = np.full((H, W), 110, np.uint8)
    faces = []
    for mid in FACES:
        Rf, tf = face_frame(mid)
        h = EDGE / 2
        corners = (Rf @ np.array([[-h, h, 0], [h, h, 0], [h, -h, 0], [-h, -h, 0]]).T).T + tf
        cam = (R @ corners.T).T + t
        normal = R @ Rf[:, 2]
        if np.dot(normal, -cam.mean(0)) <= 0:          # back face: not visible
            continue
        faces.append((cam.mean(0)[2], mid, cam))
    for _, mid, cam in sorted(faces, reverse=True):     # far faces first
        px = (K @ cam.T).T
        px = (px[:, :2] / px[:, 2:]).astype(np.float32)
        src = np.float32([[0, 0], [TEX, 0], [TEX, TEX], [0, TEX]])
        Hm = cv2.getPerspectiveTransform(src, px)
        warped = cv2.warpPerspective(TEXTURES[mid], Hm, (W, H))
        mask = cv2.warpPerspective(np.full((TEX, TEX), 255, np.uint8), Hm, (W, H))
        img[mask > 0] = warped[mask > 0]
    img = cv2.GaussianBlur(img, (3, 3), 0.8)
    img = np.clip(img + rng.normal(0, noise, img.shape), 0, 255).astype(np.uint8)
    return img


def rot_err_deg(Ra, Rb):
    return np.degrees(np.arccos(np.clip((np.trace(Ra.T @ Rb) - 1) / 2, -1, 1)))


def random_pose():
    return random_rotation(), np.array([rng.uniform(-0.1, 0.1), rng.uniform(-0.06, 0.06), rng.uniform(0.45, 0.8)])


def kabsch(src, dst):
    """4x4 transform that maps src points onto dst points."""
    a, b = src - src.mean(0), dst - dst.mean(0)
    U, _, Vt = np.linalg.svd(a.T @ b)
    D = np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T))])
    R = Vt.T @ D @ U.T
    T = np.eye(4)
    T[:3, :3], T[:3, 3] = R, dst.mean(0) - R @ src.mean(0)
    return T


def test_tracking(model, label):
    ids = sorted(model)
    # the learned model uses its own box frame; find the fixed transform learned <- ideal to compare
    L_T_I = np.linalg.inv(kabsch(np.vstack([model[m] for m in ids]), np.vstack([IDEAL[m] for m in ids])))
    tr = BoxTracker(cfg, K, DIST, model)
    pe, re, fails = [], [], 0
    for _ in range(150):
        R, t = random_pose()
        tr.prev = None                                   # every frame from scratch (hardest case)
        ok, rvec, tvec, used, rej, rms = tr.estimate(detect(detector, render(R, t), set(model)))
        if not ok:
            fails += 1
            continue
        T = np.eye(4)
        T[:3, :3], T[:3, 3] = cv2.Rodrigues(rvec)[0], tvec.ravel()
        T = T @ L_T_I                                    # camera <- ideal box frame
        pe.append(np.linalg.norm(T[:3, 3] - t) * 1000)
        re.append(rot_err_deg(T[:3, :3], R))
    print(f"[{label}] 150 random poses: failed {fails}, position error median {np.median(pe):.2f} mm "
          f"(95% {np.percentile(pe, 95):.2f}), angle error median {np.median(re):.2f} deg "
          f"(95% {np.percentile(re, 95):.2f})")
    return fails, np.median(pe), np.median(re)


def corner_dist_err(model):
    """All corner-to-corner distances vs the true cube (independent of the model's frame), in mm."""
    ids = sorted(FACES)
    A = np.vstack([IDEAL[m] for m in ids])
    B = np.vstack([model[m] for m in ids])
    return np.abs(np.linalg.norm(A[:, None] - A[None], axis=2) - np.linalg.norm(B[:, None] - B[None], axis=2)) * 1000


def test_model_building():
    pairs, obs = defaultdict(list), []
    for _ in range(300):
        R, t = random_pose()
        found = detect(detector, render(R, t), set(FACES))
        poses = marker_poses(found, K, DIST, MSIZE)
        if len(poses) >= 2:
            add_sample(pairs, poses)
            obs.append({m: found[m] for m in poses})
    model, info = build_model(pairs, MSIZE)
    print("[model builder] before refinement: max corner-distance error "
          f"{corner_dist_err(model).max():.2f} mm")
    model = refine_model(model, obs, K, DIST, cfg)
    err = corner_dist_err(model)
    print(f"[model builder] markers found {sorted(model)} ({info}); corner-distance error "
          f"mean {err.mean():.2f} mm, max {err.max():.2f} mm")
    good = check_model(model, obs, K, DIST, cfg)
    moved = {m: c + (np.array([0, 0, -0.2]) if m == 1 else 0) for m, c in model.items()}
    tilt = cv2.Rodrigues(np.radians([0, 20.0, 0]))[0]
    tilted = {m: (c - c.mean(0)) @ tilt.T + c.mean(0) if m == 1 else c for m, c in model.items()}
    caught = [any(p.startswith("marker 1") for p in check_model(bad, obs, K, DIST, cfg)) for bad in (moved, tilted)]
    check_ok = not good and all(caught)
    print(f"[model check] problems in good model: {good}; moved marker caught: {caught[0]}, tilted marker caught: {caught[1]}")
    return model, err.max(), check_ok


def test_jitter():
    """Same still pose, new sensor noise each frame: compare fused vs single-marker stability."""
    R = cv2.Rodrigues(np.array([0.5, 0.6, 0.2]))[0]       # an oblique view showing three faces
    t = np.array([0.0, 0.0, 0.7])
    res = {}
    for single in (False, True):
        tr = BoxTracker(cfg, K, DIST, IDEAL, single=single)
        ps, rs = [], []
        for _ in range(60):
            ok, rvec, tvec, *_ = tr.estimate(detect(detector, render(R, t, noise=4), set(IDEAL)))
            if ok:
                ps.append(tvec.ravel()); rs.append(cv2.Rodrigues(rvec)[0])
        ps = np.array(ps)
        ang = [rot_err_deg(rs[0], r) for r in rs]
        res[single] = (np.linalg.norm(ps.std(0)) * 1000, np.std(ang))
    print(f"[jitter] fused all markers: {res[False][0]:.2f} mm, {res[False][1]:.3f} deg   |   "
          f"single marker: {res[True][0]:.2f} mm, {res[True][1]:.3f} deg")
    return res


def test_occlusion():
    """Hide all but one face with a 'hand' and check the box is still found."""
    tr = BoxTracker(cfg, K, DIST, IDEAL)
    ok_count = 0
    for _ in range(40):
        R, t = random_pose()
        img = render(R, t)
        found = detect(detector, img, set(IDEAL))
        if len(found) < 2:
            continue
        keep = min(found)                                # pretend the hand covers every other marker
        tr.prev = None
        ok, rvec, tvec, *_ = tr.estimate({keep: found[keep]})
        ok_count += ok and np.linalg.norm(tvec.ravel() - t) < 0.01
    print(f"[occlusion] one visible marker only: {ok_count}/40 poses within 1 cm")
    return ok_count


def test_orientation():
    """The box axes must come out the same however the learned model happened to be turned."""
    # a long box like the real one: 0 and 1 on the ends, 2-5 on the sides near marker 0
    def face(z, up, centre):
        z, up = np.array(z, float), np.array(up, float)
        return (np.c_[np.cross(up, z), up, z] @ marker_object_points(0.045).T).T + centre
    box = {0: face((0, -1, 0), (0, 0, 1), (0, -0.15, 0)), 1: face((0, 1, 0), (0, 0, 1), (0, 0.15, 0)),
           2: face((1, 0, 0), (0, -1, 0), (0.05, -0.1, 0)), 4: face((-1, 0, 0), (0, -1, 0), (-0.05, -0.1, 0)),
           3: face((0, 0, -1), (0, -1, 0), (0.01, -0.1, -0.033)), 5: face((0, 0, 1), (0, -1, 0), (0, -0.1, 0.033))}
    worst = 0
    for drop, length in ((None, None), (1, 300)):          # with marker 1, and without it but length known
        for _ in range(50):
            R, t = random_rotation(), rng.uniform(-0.2, 0.2, 3)
            turned = {m: (R @ c.T).T + t for m, c in box.items() if m != drop}
            fixed, _ = orient_model(turned, length)
            worst = max(worst, max(np.abs(fixed[m] - box[m]).max() for m in fixed) * 1000)
    print(f"[orientation] largest difference from the expected box frame: {worst:.4f} mm")
    return worst


def test_single_marker_turn():
    """Turn the box slowly with ONE marker visible: the pose must not flip to the mirror-like second answer."""
    wrong = frames = 0
    for trial in range(40):
        tr = BoxTracker(cfg, K, DIST, IDEAL)
        side = np.radians(rng.uniform(-10, 10))
        for k, a in enumerate(np.radians(np.arange(-40, 41, 4))):
            R = cv2.Rodrigues(np.array([np.pi + side, 0, 0]))[0] @ cv2.Rodrigues(np.array([0, a, 0]))[0]
            t = np.array([0.03, 0.0, 0.7])
            px = cv2.projectPoints(IDEAL[0], cv2.Rodrigues(R)[0], t, K, DIST)[0].reshape(-1, 2)
            ok, rvec, *_ = tr.estimate({0: px + rng.normal(0, 0.5, (4, 2))})
            frames += 1
            wrong += not ok or rot_err_deg(cv2.Rodrigues(rvec)[0], R) > 20
    print(f"[one marker turning] wrong direction in {100 * wrong / frames:.1f}% of {frames} frames")
    return 100 * wrong / frames


def test_recovery():
    """Jump between unrelated poses WITHOUT resetting: an old pose must not cost good markers."""
    tr = BoxTracker(cfg, K, DIST, IDEAL)
    good = dropped = 0
    for _ in range(100):
        R, t = random_pose()
        ok, rvec, tvec, _, rejected, _ = tr.estimate(detect(detector, render(R, t), set(IDEAL)))
        good += bool(ok and np.linalg.norm(tvec.ravel() - t) < 0.02)
        dropped += len(rejected)
    print(f"[recovery] sudden jumps: {good}/100 poses correct, {dropped} good markers rejected")
    return good


if __name__ == "__main__":
    f1, p1, r1 = test_tracking(IDEAL, "ideal model")
    model, merr, check_ok = test_model_building()
    f2, p2, r2 = test_tracking(model, "learned model")
    res = test_jitter()
    occ = test_occlusion()
    rec = test_recovery()
    ori = test_orientation()
    one = test_single_marker_turn()
    ok = f1 <= 3 and p1 < 3 and r1 < 1 and merr < 3 and f2 <= 3 and p2 < 4 and r2 < 1.5 and res[False][0] <= res[True][0] and occ >= 30 and check_ok and rec >= 95 and ori < 0.01 and one < 5
    print("\nRESULT:", "PASS" if ok else "CHECK")

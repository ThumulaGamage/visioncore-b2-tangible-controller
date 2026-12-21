"""Track the marker box and send its pose to Unity  (Team VisionCore, CO4204 B2).

Pipeline per frame:
  detect ArUco markers -> one solvePnP on the corners of ALL visible markers (box model)
  -> reject the marker that disagrees most if the error is high -> One Euro filter
  -> hold the last pose briefly when every marker is hidden -> send over UDP to Unity.

Run:   python track_box.py                     (live webcam)
       python track_box.py --log run01.csv     (also save every frame for testing)
       python track_box.py --single            (comparison: best single marker only)
       python track_box.py --no-filter         (comparison: no smoothing)
Keys:  Q = quit
UDP message (OpenCV camera frame, metres):  valid,x,y,z,qx,qy,qz,qw
"""
import argparse
import csv
import math
import socket
import time

import cv2
import numpy as np

from common import (LatestFrame, detect, load_box_model, load_calibration, load_config, make_detector,
                    marker_object_points, open_camera, quat_to_rot, rot_to_quat, to_matrix)


# ---------------- One Euro filter (Casiez et al., 2012) ----------------
class OneEuro:
    """Low-pass filter whose cut-off rises with speed: smooth when still, responsive when moving."""

    def __init__(self, min_cutoff=1.0, beta=0.05, d_cutoff=1.0):
        self.min_cutoff, self.beta, self.d_cutoff = min_cutoff, beta, d_cutoff
        self.x = self.dx = self.t = None

    @staticmethod
    def _alpha(cutoff, dt):
        tau = 1.0 / (2 * math.pi * cutoff)
        return 1.0 / (1.0 + tau / dt)

    def __call__(self, x, t):
        x = np.asarray(x, dtype=np.float64)
        if self.x is None:
            self.x, self.dx, self.t = x, np.zeros_like(x), t
            return x
        dt = max(t - self.t, 1e-3)
        dx = (x - self.x) / dt
        a_d = self._alpha(self.d_cutoff, dt)
        self.dx = a_d * dx + (1 - a_d) * self.dx
        cutoff = self.min_cutoff + self.beta * np.linalg.norm(self.dx)
        a = self._alpha(cutoff, dt)
        self.x, self.t = a * x + (1 - a) * self.x, t
        return self.x

    def reset(self):
        self.x = self.dx = self.t = None


# ---------------- Pose estimation ----------------
def marker_to_box(model, size_m):
    """For each marker, the fixed transform box <- marker (from the box model, via Kabsch)."""
    obj = marker_object_points(size_m)
    out = {}
    for mid, corners in model.items():
        a, b = obj - obj.mean(0), corners - corners.mean(0)
        U, _, Vt = np.linalg.svd(a.T @ b)
        D = np.diag([1, 1, np.sign(np.linalg.det(Vt.T @ U.T))])
        R = Vt.T @ D @ U.T
        T = np.eye(4)
        T[:3, :3], T[:3, 3] = R, corners.mean(0) - R @ obj.mean(0)
        out[mid] = T
    return out


def reproj_errors(ids, obj, img, rvec, tvec, K, dist):
    """RMS reprojection error per marker (pixels)."""
    proj, _ = cv2.projectPoints(obj, rvec, tvec, K, dist)
    d = np.sqrt(np.sum((proj.reshape(-1, 2) - img) ** 2, axis=1))
    return {mid: float(np.sqrt(np.mean(d[i * 4:(i + 1) * 4] ** 2))) for i, mid in enumerate(ids)}


# Used when only one marker is visible (values tuned on a recording of the real box):
PIXELS_PER_DEGREE = 0.06       # a turn of 17 degrees must fit 1 px better to be believed
MISSING_NEIGHBOUR_PX = 1.0     # penalty for a pose in which another marker should be in plain view, but was not seen


class BoxTracker:
    def __init__(self, cfg, K, dist, model, single=False):
        self.cfg, self.K, self.dist, self.model, self.single = cfg, K, dist, model, single
        self.size = cfg["marker_size_mm"] / 1000.0
        self.box_T_marker = marker_to_box(model, self.size)
        self.prev = None                      # (rvec, tvec) of the last good pose
        self.normal = {}                      # direction in which each marker faces, in the box frame
        for mid, corners in model.items():
            n = np.cross(corners[3] - corners[0], corners[1] - corners[0])
            self.normal[mid] = n / np.linalg.norm(n)

    def _missing_neighbour(self, seen, rvec, tvec):
        """0..1: how clearly a marker that was NOT detected would face the camera in this pose."""
        R, worst = cv2.Rodrigues(rvec)[0], 0.0
        for mid, corners in self.model.items():
            if mid not in seen:
                centre = R @ corners.mean(axis=0) + tvec.ravel()
                facing = -(R @ self.normal[mid]) @ centre / np.linalg.norm(centre)
                worst = max(worst, min(1.0, (facing - 0.25) / 0.35))
        return worst

    def _best_start(self, ids, obj, img, seen):
        """Best starting pose: the last pose, or one of the two poses that each marker allows on its own.

        A single flat marker seen nearly face-on fits two different tilts almost equally well. Taking the
        smaller error alone makes the pose flip between them. So with one marker, prefer the pose that is
        closer to the last one, and in which no other marker should be in plain view.
        Two or more markers have only one common answer."""
        candidates = []
        if self.prev is not None and len(ids) > 1:
            candidates.append(self.prev)
        mobj = marker_object_points(self.size)
        for i, mid in enumerate(ids):
            n, rvs, tvs, _ = cv2.solvePnPGeneric(mobj, img[i * 4:(i + 1) * 4], self.K, self.dist,
                                                 flags=cv2.SOLVEPNP_IPPE_SQUARE)
            for rv, tv in zip(rvs[:n], tvs[:n]):
                T = to_matrix(rv, tv) @ np.linalg.inv(self.box_T_marker[mid])      # camera <- box
                candidates.append((cv2.Rodrigues(T[:3, :3])[0], T[:3, 3].reshape(3, 1)))
        best, best_score = None, 1e9
        for rvec, tvec in candidates:
            score = np.mean(list(reproj_errors(ids, obj, img, rvec, tvec, self.K, self.dist).values()))
            if len(ids) == 1:
                score += MISSING_NEIGHBOUR_PX * self._missing_neighbour(seen, rvec, tvec)
            if len(ids) == 1 and self.prev is not None:
                turn = cv2.Rodrigues(self.prev[0])[0].T @ cv2.Rodrigues(rvec)[0]
                degrees = np.degrees(np.arccos(np.clip((np.trace(turn) - 1) / 2, -1, 1)))
                score += PIXELS_PER_DEGREE * degrees
            if score < best_score:
                best, best_score = (rvec, tvec), score
        return best

    def estimate(self, found):
        """Returns (ok, rvec, tvec, used_ids, rejected_ids, rms)."""
        ids = [m for m in sorted(found) if m in self.model]
        if self.single and ids:               # comparison mode: the largest (closest/most frontal) marker
            ids = [max(ids, key=lambda m: cv2.contourArea(found[m].astype(np.float32)))]
        rejected = []
        while ids:
            obj = np.vstack([self.model[m] for m in ids])
            img = np.vstack([found[m] for m in ids])
            guess = self._best_start(ids, obj, img, found)
            if guess is None:
                return False, None, None, [], rejected, None
            ok, rvec, tvec = cv2.solvePnP(obj, img, self.K, self.dist, guess[0].copy(), guess[1].copy(),
                                          useExtrinsicGuess=True, flags=cv2.SOLVEPNP_ITERATIVE)
            if not ok:
                self.prev = None
                return False, None, None, [], rejected, None
            errs = reproj_errors(ids, obj, img, rvec, tvec, self.K, self.dist)
            worst = max(errs, key=errs.get)
            if errs[worst] <= self.cfg["max_reproj_error_px"]:
                rms = float(np.sqrt(np.mean(np.square(list(errs.values())))))
                self.prev = (rvec, tvec)
                return True, rvec, tvec, ids, rejected, rms
            if len(ids) == 1:                 # nothing left to drop: try again from scratch next frame
                return False, None, None, [], rejected + ids, None
            ids.remove(worst)
            rejected.append(worst)
        return False, None, None, [], rejected, None


def draw(frame, tracker, found, used, rejected, rvec, tvec, K, dist, status):
    for mid, img in found.items():
        col = (0, 200, 0) if mid in used else (0, 0, 255) if mid in rejected else (160, 160, 160)
        cv2.polylines(frame, [img.astype(np.int32)], True, col, 2)
        cv2.putText(frame, str(mid), tuple(img[0].astype(int)), cv2.FONT_HERSHEY_SIMPLEX, 0.6, col, 2)
    if rvec is not None:
        # outline of every marker on the box, from the model, in the estimated pose
        for mid, c in tracker.model.items():
            p, _ = cv2.projectPoints(c, rvec, tvec, K, dist)
            cv2.polylines(frame, [p.reshape(-1, 2).astype(np.int32)], True, (255, 200, 0), 1)
        cv2.drawFrameAxes(frame, K, dist, rvec, tvec, tracker.size)
    cv2.putText(frame, status, (10, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 255, 255), 2)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--camera", help="camera index or video file (default from config.json)")
    ap.add_argument("--log", help="CSV file for per-frame results")
    ap.add_argument("--record", help="save the camera picture to this .avi, to replay a problem later with --camera")
    ap.add_argument("--single", action="store_true", help="use only the best single marker (for comparison)")
    ap.add_argument("--no-filter", action="store_true", help="disable smoothing (for comparison)")
    ap.add_argument("--headless", action="store_true", help="no window (for recorded videos)")
    args = ap.parse_args()

    cfg = load_config()
    K, dist = load_calibration()
    model = load_box_model()
    detector, _ = make_detector(cfg)
    tracker = BoxTracker(cfg, K, dist, model, single=args.single)
    f_pos = OneEuro(cfg["filter_min_cutoff"], cfg["filter_beta"])
    f_rot = OneEuro(cfg["filter_min_cutoff"], cfg["filter_beta"])
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    addr = (cfg["udp_host"], cfg["udp_port"])
    cap = open_camera(cfg, args.camera)
    if args.camera is None or args.camera.isdigit():
        cap = LatestFrame(cap)                              # live camera only: a video file needs every frame

    video = None
    logf = open(args.log, "w", newline="") if args.log else None
    log = csv.writer(logf) if logf else None
    if log:
        log.writerow(["t", "visible", "used", "rejected", "measured", "valid", "x", "y", "z",
                      "qx", "qy", "qz", "qw", "rms_px", "fps"])

    last_pose, last_seen, q_prev = None, -1e9, None
    t_prev = time.time()
    print(f"Sending pose to {addr}.  Q = quit")
    try:
        while True:
            ok, frame = cap.read()
            if not ok:
                break
            now = time.time()
            if args.record:                                 # the raw picture, before anything is drawn on it
                if video is None:
                    video = cv2.VideoWriter(args.record, cv2.VideoWriter_fourcc(*"MJPG"), 30, frame.shape[1::-1])
                video.write(frame)
            fps = 1.0 / max(now - t_prev, 1e-6)
            t_prev = now

            gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
            found = detect(detector, gray, set(model))
            measured, rvec, tvec, used, rejected, rms = tracker.estimate(found)

            if measured:
                R, _ = cv2.Rodrigues(rvec)
                q = rot_to_quat(R)
                if q_prev is not None and np.dot(q, q_prev) < 0:
                    q = -q                                  # keep quaternion sign continuous for filtering
                p = tvec.ravel()
                if not args.no_filter:
                    p, q = f_pos(p, now), f_rot(q, now)
                    q = q / np.linalg.norm(q)
                q_prev = q
                last_pose, last_seen = (p, q), now
                valid, state = 1, "TRACKING"
            elif last_pose is not None and now - last_seen < cfg["hold_time_s"]:
                valid, state = 1, "HOLDING"                 # brief occlusion: keep the last pose
            else:
                valid, state = 0, "LOST"
                f_pos.reset(); f_rot.reset(); q_prev = None; last_pose = None
                tracker.prev = None                         # the box may come back anywhere

            if last_pose is not None and valid:
                p, q = last_pose
                sock.sendto(("1,%.5f,%.5f,%.5f,%.5f,%.5f,%.5f,%.5f" % (*p, *q)).encode("ascii"), addr)
            else:
                sock.sendto(b"0,0,0,0,0,0,0,1", addr)

            if log:
                p, q = last_pose if last_pose is not None else (np.zeros(3), np.array([0, 0, 0, 1.0]))
                log.writerow([f"{now:.4f}", len(found), len(used), len(rejected), int(measured), valid,
                              *np.round(p, 5), *np.round(q, 5), "" if rms is None else round(rms, 3), round(fps, 1)])

            if not args.headless:
                status = f"{state}  markers {len(found)} used {len(used)}  " \
                         f"{'' if rms is None else f'err {rms:.2f}px  '}{fps:.0f} fps"
                if last_pose is not None and valid:
                    status += "  z=%.3fm" % last_pose[0][2]
                    if not measured:   # draw the held pose
                        rvec = cv2.Rodrigues(quat_to_rot(last_pose[1]))[0]
                        tvec = last_pose[0].reshape(3, 1)
                draw(frame, tracker, found, used, rejected, rvec, tvec, K, dist, status)
                cv2.imshow("VisionCore box tracker", frame)
                if cv2.waitKey(1) & 0xFF in (ord("q"), 27):
                    break
    finally:
        cap.release()
        if logf:
            logf.close()
        if video is not None:
            video.release()
        if not args.headless:
            cv2.destroyAllWindows()


if __name__ == "__main__":
    main()

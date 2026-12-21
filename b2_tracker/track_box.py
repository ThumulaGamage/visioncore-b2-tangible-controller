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
                    marker_object_points, open_camera, quat_to_rot, set_exposure, rot_to_quat, to_matrix)


# ---------------- One Euro filter (Casiez et al., 2012) ----------------
class MotionFilter:
    """Smooths a 3D quantity and measures its velocity (an alpha-beta filter with a varying strength).

    A plain low-pass filter always trails behind a moving box. This one first predicts the next value from the
    velocity, and only smooths the difference between the prediction and the measurement, so a steady movement
    has no lag. As in the One Euro filter, the cut-off rises with speed: calm when still, quick when moving."""

    def __init__(self, min_cutoff, beta, slow, fast):
        self.min_cutoff, self.beta = min_cutoff, beta
        self.slow = slow                      # below this speed nothing is predicted: it is only camera noise
        self.fast = fast                      # hands are not faster: a wrong pose must not throw the object away
        self.t = None

    def update(self, r, t):
        """r = measurement - prediction. Returns the correction to add to the prediction."""
        dt = max(t - self.t, 1e-3)
        speed = np.linalg.norm(self.v) + 0.5 * np.linalg.norm(r) / dt
        a = 1.0 / (1.0 + 1.0 / (2 * math.pi * (self.min_cutoff + self.beta * speed) * dt))
        self.v = self.v + min(1.0, 1.8 * a * a / (2 - a)) * r / dt
        self.t = t
        return a * r

    def start(self, t):
        self.v, self.t = np.zeros(3), t

    def velocity(self):
        n = np.linalg.norm(self.v)
        return self.v * np.clip((n - self.slow) / (3 * self.slow), 0.0, 1.0) * min(1.0, self.fast / max(n, 1e-9))


class PoseFilter:
    """Filters position and rotation. t = time at which the picture was taken.

    Every marker gives a slightly different pose (a few mm), so the pose steps when other markers come into view.
    That step is kept as an offset which fades away, so the object slides to the new pose instead of jumping.
    While no marker is seen the movement is continued for a moment, instead of stopping dead."""
    KEEP_STEP, KEEP_AFTER_GAP, FADE_S = 0.85, 0.5, 0.25
    MAX_STEP_M, MAX_STEP_RAD, COAST_S = 0.04, math.radians(8), 0.3
    JUMP_M, JUMP_RAD, MAX_GAP = 0.15, math.radians(35), 0.2       # not a movement of the hand: start again from here

    def __init__(self, min_cutoff, beta_position, beta_rotation):
        self.fp = MotionFilter(min_cutoff, beta_position, 0.02, 2.0)   # m, m/s
        self.fr = MotionFilter(min_cutoff, beta_rotation, 0.10, 8.0)   # rad, rad/s
        self.reset()

    def reset(self):
        self.p = self.R = self.seen = self.markers = None
        self.step_p, self.step_r = np.zeros(3), np.zeros(3)

    def coast(self, t):
        """No marker in this picture: carry on the last movement, slowing down."""
        dt = min(max(t - self.fp.t, 1e-3), 0.1)
        slow = math.exp(-dt / self.COAST_S)
        self.p = self.p + self.fp.v * dt
        self.R = cv2.Rodrigues(self.fr.v * dt)[0] @ self.R
        for f in (self.fp, self.fr):
            f.v, f.t = f.v * slow, t
        self.markers = None
        return self.p, self.R, self.fp.velocity(), self.fr.velocity()

    def __call__(self, p, R, t, markers=()):
        """Returns position, rotation matrix, velocity (m/s) and turning speed (rotation vector, rad/s), camera axes."""
        p = np.asarray(p, dtype=np.float64)
        dt = 0.0 if self.p is None else t - self.fp.t
        gap = 0.0 if self.p is None else t - self.seen
        self.seen, known, self.markers = t, self.markers, tuple(markers)
        if self.p is None or gap > self.MAX_GAP or np.linalg.norm(p - self.p) > self.JUMP_M \
                or np.linalg.norm(rot_vector(R @ self.R.T)) > self.JUMP_RAD:
            self.p, self.R = p, R
            self.step_p, self.step_r = np.zeros(3), np.zeros(3)
            self.fp.start(t); self.fr.start(t)
            return p, R, np.zeros(3), np.zeros(3)
        dt = max(dt, 1e-3)
        ahead, turned = self.p + self.fp.v * dt, cv2.Rodrigues(self.fr.v * dt)[0] @ self.R
        fade = math.exp(-dt / self.FADE_S)
        self.step_p, self.step_r = self.step_p * fade, self.step_r * fade
        if known != self.markers:
            keep = self.KEEP_AFTER_GAP if known is None else self.KEEP_STEP
            self.step_p = limit(keep * (ahead - p), self.MAX_STEP_M)
            self.step_r = limit(keep * rot_vector(turned @ R.T), self.MAX_STEP_RAD)
        p, R = p + self.step_p, cv2.Rodrigues(self.step_r)[0] @ R
        self.p = ahead + self.fp.update(p - ahead, t)
        self.R = cv2.Rodrigues(self.fr.update(rot_vector(R @ turned.T), t))[0] @ turned
        return self.p, self.R, self.fp.velocity(), self.fr.velocity()


def limit(v, longest):
    return v * min(1.0, longest / max(np.linalg.norm(v), 1e-9))


def rot_vector(R):
    return cv2.Rodrigues(R)[0].ravel()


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
    pose_filter = PoseFilter(cfg["filter_min_cutoff"], cfg["filter_beta"], cfg["filter_beta_rotation"])
    camera_delay = cfg["camera_delay_ms"] / 1000.0          # exposure + transfer, before the picture reaches this program
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    addr = (cfg["udp_host"], cfg["udp_port"])
    cap = open_camera(cfg, args.camera)
    if args.camera is None or args.camera.isdigit():
        set_exposure(cap, cfg)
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
            taken = getattr(cap, "time", now)               # when the camera delivered this picture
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
                p, velocity, turning = tvec.ravel(), np.zeros(3), np.zeros(3)
                if not args.no_filter:
                    p, R, velocity, turning = pose_filter(p, R, taken, used)
                q = rot_to_quat(R)
                if q_prev is not None and np.dot(q, q_prev) < 0:
                    q = -q                                  # keep the quaternion sign continuous
                q_prev = q
                last_pose, last_seen = (p, q), now
                valid, state = 1, "TRACKING"
            elif last_pose is not None and now - last_seen < cfg["hold_time_s"]:
                valid, state = 1, "HOLDING"                 # brief occlusion: finish the movement, then keep still
                velocity = turning = np.zeros(3)
                if not args.no_filter:
                    p, R, velocity, turning = pose_filter.coast(taken)
                    q = rot_to_quat(R)
                    q_prev = -q if np.dot(q, q_prev) < 0 else q
                    last_pose = (p, q_prev)
            else:
                valid, state = 0, "LOST"
                pose_filter.reset(); q_prev = None; last_pose = None
                tracker.prev = None                         # the box may come back anywhere

            if last_pose is not None and valid:
                p, q = last_pose
                age = time.time() - taken + camera_delay    # Unity predicts from this and the velocities
                sock.sendto(("1," + ",".join("%.5f" % v for v in (*p, *q, age, *velocity, *turning))).encode("ascii"), addr)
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

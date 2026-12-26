"""Shared helpers for the B2 tangible-controller tracker (Team VisionCore)."""
import json
import os
import sys
import threading
import time

import cv2
import numpy as np

# Folder with config.json, box_model.json and calibration.npz: next to the .exe when packaged with PyInstaller
HERE = os.path.dirname(os.path.abspath(sys.executable if getattr(sys, "frozen", False) else __file__))


def load_config(path=os.path.join(HERE, "config.json")):
    with open(path) as f:
        return json.load(f)


def camera_format(cap):
    """Four-letter picture format, e.g. MJPG (compressed, fast) or YUY2 (uncompressed, slow at 720p)."""
    code = int(cap.get(cv2.CAP_PROP_FOURCC))
    return "".join(chr((code >> 8 * i) & 0xFF) for i in range(4)) if code > 0 else "unknown"


def open_camera(cfg, source=None):
    """Open the webcam (or a video file when `source` is a path)."""
    if source is not None and not str(source).isdigit():
        cap = cv2.VideoCapture(source)
    else:
        index = int(source) if source is not None else cfg["camera_index"]
        cap = cv2.VideoCapture(index, cv2.CAP_DSHOW) if os.name == "nt" else cv2.VideoCapture(index)
        cap.set(cv2.CAP_PROP_FRAME_WIDTH, cfg["frame_width"])
        cap.set(cv2.CAP_PROP_FRAME_HEIGHT, cfg["frame_height"])
        cap.set(cv2.CAP_PROP_FPS, cfg.get("camera_fps", 30))
        # MJPG must come after size and fps, which reset it on the C930e (measured with camera_test.py:
        # 30 fps this way, 10 fps otherwise, because uncompressed 720p is too much data for USB 2)
        cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
        cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)  # fewer old frames waiting (ignored by some drivers)
        cap.set(cv2.CAP_PROP_AUTOFOCUS, 0)   # calibration is only valid for a fixed focus
    if not cap.isOpened():
        raise SystemExit(f"Could not open camera/video: {source if source is not None else cfg['camera_index']}")
    if source is None or str(source).isdigit():
        w, h = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH)), int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))
        print(f"Camera: {w}x{h}, {cap.get(cv2.CAP_PROP_FPS):.0f} fps (reported by the driver), format {camera_format(cap)}")
        if (w, h) != (cfg["frame_width"], cfg["frame_height"]):
            print(f"WARNING: config.json asks for {cfg['frame_width']}x{cfg['frame_height']}. "
                  "The calibration is only valid at the resolution it was made with.")
    return cap


def set_exposure(cap, cfg):
    """Short exposure for moving markers. Automatic exposure took 31 ms per picture indoors, which smears a moving
    marker until it is not recognised, and makes every pose later. A higher gain gives the brightness back."""
    shortest = cfg.get("camera_exposure")               # power of 2 seconds: -8 = 1/256 s. null = automatic
    if shortest is None:
        return
    cap.set(cv2.CAP_PROP_AUTO_EXPOSURE, 0.25)            # manual (DirectShow)
    cap.set(cv2.CAP_PROP_GAIN, 255)
    for exposure in range(int(shortest), -4):
        cap.set(cv2.CAP_PROP_EXPOSURE, exposure)
        frame = None
        for _ in range(8):                               # the camera needs a few pictures to change
            ok, new = cap.read()
            frame = new if ok else frame
        brightness = 0 if frame is None else frame.mean()
        if brightness >= 65:
            break
    print(f"Exposure 1/{2 ** -exposure} s, brightness {brightness:.0f}" +
          ("" if exposure <= -7 else "  -> dark room: more light gives smoother tracking"))


class LatestFrame:
    """Reads a live camera on its own thread and keeps only the newest frame.

    If processing is slower than the camera, frames are skipped instead of queuing up,
    so the pose never falls further and further behind the real box."""

    def __init__(self, cap, timeout=5.0):
        self.cap, self.timeout = cap, timeout
        self.frame, self.ended, self.running = None, False, True
        self.time = self._stamp = time.time()     # time: when the frame returned by read() arrived
        self.cond = threading.Condition()
        self.thread = threading.Thread(target=self._loop, daemon=True)
        self.thread.start()

    def _loop(self):
        while self.running:
            ok, frame = self.cap.read()
            stamp = time.time()
            with self.cond:
                if ok:
                    self.frame, self._stamp = frame, stamp
                else:
                    self.ended = True
                self.cond.notify()
            if not ok:
                return

    def read(self):
        """Wait for a frame that has not been returned yet. (False, None) if the camera stops."""
        with self.cond:
            self.cond.wait_for(lambda: self.frame is not None or self.ended, self.timeout)
            frame, self.frame, self.time = self.frame, None, self._stamp
        return frame is not None, frame

    def release(self):
        self.running = False
        self.thread.join(timeout=2)
        self.cap.set(cv2.CAP_PROP_AUTO_EXPOSURE, 0.75)   # automatic again for other programs
        self.cap.release()


class MultiPassDetector:
    """Looks for markers with three black/white threshold settings and joins the results.

    A marker without its white border (black ink right at the box edge) has little contrast with the
    cardboard, and which setting finds it depends on the light. If two passes find the same marker,
    the first (standard) pass wins, so clean markers are measured exactly as before."""

    PASSES = ((7, 23, 10), (9, 63, 10), (21, 63, 20))      # threshold constant, largest window, window step

    def __init__(self, dictionary):
        self.detectors = []
        for constant, window, step in self.PASSES:
            params = cv2.aruco.DetectorParameters()
            params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX   # sub-pixel corners
            params.adaptiveThreshConstant = constant
            params.adaptiveThreshWinSizeMax = window
            params.adaptiveThreshWinSizeStep = step
            if self.detectors:
                params.polygonalApproxAccuracyRate = 0.05
            self.detectors.append(cv2.aruco.ArucoDetector(dictionary, params))

    def detectMarkers(self, gray):
        found = {}
        for detector in self.detectors:
            corners, ids, _ = detector.detectMarkers(gray)
            if ids is not None:
                for c, i in zip(corners, ids.flatten()):
                    found.setdefault(int(i), c)
        if not found:
            return (), None, ()
        return tuple(found.values()), np.array(list(found)).reshape(-1, 1), ()


def make_detector(cfg):
    dictionary = cv2.aruco.getPredefinedDictionary(getattr(cv2.aruco, cfg["aruco_dictionary"]))
    return MultiPassDetector(dictionary), dictionary


def detect(detector, gray, valid_ids):
    """Return {marker_id: 4x2 corner array} for the box's markers only."""
    corners, ids, _ = detector.detectMarkers(gray)
    found = {}
    if ids is not None:
        for c, i in zip(corners, ids.flatten()):
            if int(i) in valid_ids:
                found[int(i)] = c.reshape(4, 2).astype(np.float64)
    return found


def marker_object_points(size_m):
    """Corners of one marker in its own frame (x right, y up, z out of the face),
    in ArUco order: top-left, top-right, bottom-right, bottom-left."""
    h = size_m / 2.0
    return np.array([[-h, h, 0], [h, h, 0], [h, -h, 0], [-h, -h, 0]], dtype=np.float64)


def load_calibration(path=os.path.join(HERE, "calibration.npz")):
    if not os.path.exists(path):
        raise SystemExit("calibration.npz not found - run calibrate.py first.")
    d = np.load(path)
    return d["K"], d["dist"]


def load_box_model(path=os.path.join(HERE, "box_model.json")):
    """{marker_id: 4x3 corner positions in the box frame (metres)}."""
    if not os.path.exists(path):
        raise SystemExit("box_model.json not found - run build_box_model.py first.")
    with open(path) as f:
        data = json.load(f)
    return {int(k): np.array(v, dtype=np.float64) for k, v in data["corners"].items()}


# ---------- rotation helpers ----------
def to_matrix(rvec, tvec):
    T = np.eye(4)
    T[:3, :3], _ = cv2.Rodrigues(np.asarray(rvec, dtype=np.float64).reshape(3, 1))
    T[:3, 3] = np.asarray(tvec, dtype=np.float64).ravel()
    return T


def rot_to_quat(R):
    """Rotation matrix -> quaternion (x, y, z, w)."""
    tr = np.trace(R)
    if tr > 0:
        s = np.sqrt(tr + 1.0) * 2
        w, x, y, z = 0.25 * s, (R[2, 1] - R[1, 2]) / s, (R[0, 2] - R[2, 0]) / s, (R[1, 0] - R[0, 1]) / s
    elif R[0, 0] > R[1, 1] and R[0, 0] > R[2, 2]:
        s = np.sqrt(1.0 + R[0, 0] - R[1, 1] - R[2, 2]) * 2
        w, x, y, z = (R[2, 1] - R[1, 2]) / s, 0.25 * s, (R[0, 1] + R[1, 0]) / s, (R[0, 2] + R[2, 0]) / s
    elif R[1, 1] > R[2, 2]:
        s = np.sqrt(1.0 + R[1, 1] - R[0, 0] - R[2, 2]) * 2
        w, x, y, z = (R[0, 2] - R[2, 0]) / s, (R[0, 1] + R[1, 0]) / s, 0.25 * s, (R[1, 2] + R[2, 1]) / s
    else:
        s = np.sqrt(1.0 + R[2, 2] - R[0, 0] - R[1, 1]) * 2
        w, x, y, z = (R[1, 0] - R[0, 1]) / s, (R[0, 2] + R[2, 0]) / s, (R[1, 2] + R[2, 1]) / s, 0.25 * s
    q = np.array([x, y, z, w])
    return q / np.linalg.norm(q)


def quat_to_rot(q):
    x, y, z, w = q / np.linalg.norm(q)
    return np.array([
        [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
        [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
        [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def average_rotations(Rs):
    """Average of several rotation matrices (quaternion averaging, signs aligned)."""
    qs = [rot_to_quat(R) for R in Rs]
    ref = qs[0]
    qs = [q if np.dot(q, ref) >= 0 else -q for q in qs]
    q = np.mean(qs, axis=0)
    return quat_to_rot(q / np.linalg.norm(q))

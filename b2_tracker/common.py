"""Shared helpers for the B2 tangible-controller tracker (Team VisionCore)."""
import json
import os

import cv2
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))


def load_config(path=os.path.join(HERE, "config.json")):
    with open(path) as f:
        return json.load(f)


def open_camera(cfg, source=None):
    """Open the webcam (or a video file when `source` is a path)."""
    if source is not None and not str(source).isdigit():
        cap = cv2.VideoCapture(source)
    else:
        index = int(source) if source is not None else cfg["camera_index"]
        cap = cv2.VideoCapture(index, cv2.CAP_DSHOW) if os.name == "nt" else cv2.VideoCapture(index)
        cap.set(cv2.CAP_PROP_FRAME_WIDTH, cfg["frame_width"])
        cap.set(cv2.CAP_PROP_FRAME_HEIGHT, cfg["frame_height"])
        cap.set(cv2.CAP_PROP_AUTOFOCUS, 0)   # calibration is only valid for a fixed focus
    if not cap.isOpened():
        raise SystemExit(f"Could not open camera/video: {source if source is not None else cfg['camera_index']}")
    return cap


def make_detector(cfg):
    dictionary = cv2.aruco.getPredefinedDictionary(getattr(cv2.aruco, cfg["aruco_dictionary"]))
    params = cv2.aruco.DetectorParameters()
    params.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX   # sub-pixel corners
    return cv2.aruco.ArucoDetector(dictionary, params), dictionary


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

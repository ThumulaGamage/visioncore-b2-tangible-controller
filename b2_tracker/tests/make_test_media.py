"""Create test media without a camera (uses the synthetic renderer):
  tests/media/chessboard/*.png  - 20 chessboard views, for:  python calibrate.py --images tests/media/chessboard
  tests/media/box.avi           - the marker cube turning, for: python build_box_model.py --camera tests/media/box.avi
                                                                python track_box.py --camera tests/media/box.avi
The synthetic camera has fx = fy = 900, cx = 640, cy = 360 and no distortion.
"""
import os
import sys

import cv2
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from synthetic_test import H, K, W, render, rng  # noqa: E402

OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "media")


def chessboards(cols=9, rows=6, sq=0.025):
    os.makedirs(os.path.join(OUT, "chessboard"), exist_ok=True)
    s = 60                                                  # texture pixels per square
    tex = np.full(((rows + 3) * s, (cols + 3) * s), 255, np.uint8)
    for r in range(rows + 1):
        for c in range(cols + 1):
            if (r + c) % 2 == 0:
                tex[(r + 1) * s:(r + 2) * s, (c + 1) * s:(c + 2) * s] = 0
    bw, bh = (cols + 3) * sq, (rows + 3) * sq
    for i in range(20):
        rvec = rng.uniform(-0.5, 0.5, 3)
        rvec[2] = rng.uniform(-0.3, 0.3)
        R = cv2.Rodrigues(rvec)[0]
        t = np.array([rng.uniform(-0.08, 0.08), rng.uniform(-0.05, 0.05), rng.uniform(0.45, 0.75)])
        pts = np.array([[-bw / 2, -bh / 2, 0], [bw / 2, -bh / 2, 0], [bw / 2, bh / 2, 0], [-bw / 2, bh / 2, 0]])
        cam = (R @ pts.T).T + t
        px = (K @ cam.T).T
        px = (px[:, :2] / px[:, 2:]).astype(np.float32)
        src = np.float32([[0, 0], [tex.shape[1], 0], [tex.shape[1], tex.shape[0]], [0, tex.shape[0]]])
        img = cv2.warpPerspective(tex, cv2.getPerspectiveTransform(src, px), (W, H), borderValue=110)
        img = np.clip(cv2.GaussianBlur(img, (3, 3), 0.8) + rng.normal(0, 2, img.shape), 0, 255).astype(np.uint8)
        cv2.imwrite(os.path.join(OUT, "chessboard", f"view_{i:02d}.png"), img)
    print("wrote", os.path.join(OUT, "chessboard"))


def box_video(seconds=12, fps=30):
    path = os.path.join(OUT, "box.avi")
    vw = cv2.VideoWriter(path, cv2.VideoWriter_fourcc(*"MJPG"), fps, (W, H))
    truth = []
    for f in range(seconds * fps):
        a = f / fps
        tilt = cv2.Rodrigues(np.array([1.0 * np.sin(0.6 * a), 0, 0]))[0]       # tilt forward/back
        spin = cv2.Rodrigues(np.array([0, 1.3 * a, 0]))[0]                     # turn around
        R = tilt @ spin
        t = np.array([0.05 * np.sin(0.4 * a), 0.03 * np.cos(0.3 * a), 0.6])
        img = render(R, t)
        if 6.0 <= a < 6.4:                                  # a 0.4 s "hand" covering the whole box
            img[:] = 110
        vw.write(cv2.cvtColor(img, cv2.COLOR_GRAY2BGR))
        truth.append(np.r_[f, t])
    vw.release()
    np.savetxt(os.path.join(OUT, "box_truth.csv"), np.array(truth), delimiter=",", header="frame,x,y,z", fmt="%.5f")
    print("wrote", path)


if __name__ == "__main__":
    chessboards()
    box_video()

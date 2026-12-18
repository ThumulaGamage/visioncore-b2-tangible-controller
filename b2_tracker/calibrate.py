"""Camera calibration with the printed chessboard.

Live:     python calibrate.py
          SPACE = capture a view (only when the board is found), C = calibrate and save, Q = quit
Offline:  python calibrate.py --images calib_photos/
Take 15-25 views: near and far, tilted left/right/up/down, board in every part of the image.
Output: calibration.npz (camera matrix K, distortion, image size, RMS error).
"""
import argparse
import glob
import os

import cv2
import numpy as np

from common import HERE, load_config, open_camera

CRITERIA = (cv2.TERM_CRITERIA_EPS + cv2.TERM_CRITERIA_MAX_ITER, 30, 0.001)


def find_corners(gray, pattern):
    ok, corners = cv2.findChessboardCorners(gray, pattern,
                                            cv2.CALIB_CB_ADAPTIVE_THRESH | cv2.CALIB_CB_NORMALIZE_IMAGE)
    if ok:
        corners = cv2.cornerSubPix(gray, corners, (11, 11), (-1, -1), CRITERIA)
    return ok, corners


def calibrate(obj_pts, img_pts, size):
    rms, K, dist, rvecs, tvecs = cv2.calibrateCamera(obj_pts, img_pts, size, None, None)
    # per-view error, to spot bad photos
    errs = []
    for o, i, r, t in zip(obj_pts, img_pts, rvecs, tvecs):
        proj, _ = cv2.projectPoints(o, r, t, K, dist)
        errs.append(float(np.sqrt(np.mean(np.sum((proj.reshape(-1, 2) - i.reshape(-1, 2)) ** 2, axis=1)))))
    return rms, K, dist, errs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--images", help="folder of chessboard photos instead of the live camera")
    ap.add_argument("--camera", help="camera index or video file (default from config.json)")
    args = ap.parse_args()

    cfg = load_config()
    pattern = tuple(cfg["chessboard_inner_corners"])
    square = cfg["chessboard_square_mm"] / 1000.0
    objp = np.zeros((pattern[0] * pattern[1], 3), np.float32)
    objp[:, :2] = np.mgrid[0:pattern[0], 0:pattern[1]].T.reshape(-1, 2) * square

    obj_pts, img_pts, size = [], [], None

    if args.images:
        files = sorted(glob.glob(os.path.join(args.images, "*.*")))
        for f in files:
            img = cv2.imread(f)
            if img is None:
                continue
            gray = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
            size = gray.shape[::-1]
            ok, corners = find_corners(gray, pattern)
            print(f"{os.path.basename(f)}: {'found' if ok else 'NOT found'}")
            if ok:
                obj_pts.append(objp); img_pts.append(corners)
    else:
        cap = open_camera(cfg, args.camera)
        print("SPACE = capture, C = calibrate, Q = quit")
        while True:
            ok, frame = cap.read()
            if not ok:
                break
            gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
            size = gray.shape[::-1]
            found, corners = cv2.findChessboardCorners(gray, pattern, cv2.CALIB_CB_FAST_CHECK)
            vis = frame.copy()
            if found:
                cv2.drawChessboardCorners(vis, pattern, corners, found)
            cv2.putText(vis, f"views: {len(obj_pts)}  (need 15+)  SPACE capture  C calibrate  Q quit",
                        (10, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 255, 0) if found else (0, 0, 255), 2)
            cv2.imshow("Calibration", vis)
            k = cv2.waitKey(1) & 0xFF
            if k == ord(" "):
                if not found:
                    print(f"No chessboard detected. Show all {pattern[0]} x {pattern[1]} inner corners and wait for green text.", flush=True)
                    continue
                # Refine the preview detection without searching the same frame again.
                corners = cv2.cornerSubPix(gray, corners, (11, 11), (-1, -1), CRITERIA)
                obj_pts.append(objp)
                img_pts.append(corners)
                print(f"captured view {len(obj_pts)}", flush=True)
            elif k == ord("c"):
                break
            elif k in (ord("q"), 27):
                cap.release(); cv2.destroyAllWindows(); return
        cap.release(); cv2.destroyAllWindows()

    if len(obj_pts) < 10:
        raise SystemExit(f"Only {len(obj_pts)} good views - take at least 15.")
    rms, K, dist, errs = calibrate(obj_pts, img_pts, size)
    print(f"\nRMS reprojection error: {rms:.3f} px  ({'good' if rms < 0.5 else 'retake blurry or similar views'})")
    print("worst views:", ", ".join(f"#{i + 1}={e:.2f}px" for i, e in sorted(enumerate(errs), key=lambda x: -x[1])[:3]))
    print("K =\n", np.round(K, 2))
    print("dist =", np.round(dist.ravel(), 4))
    np.savez(os.path.join(HERE, "calibration.npz"), K=K, dist=dist, size=np.array(size), rms=rms)
    print("Saved calibration.npz")


if __name__ == "__main__":
    main()

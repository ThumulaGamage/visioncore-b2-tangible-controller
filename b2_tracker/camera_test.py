"""Finds the fastest way to open the webcam. Close track_box.py first, then:  python camera_test.py

Tries different ways to ask for the MJPG format and measures the real frame rate of each.
No picture is shown or saved."""
import os
import time

os.environ.setdefault("OPENCV_VIDEOIO_MSMF_ENABLE_HW_TRANSFORMS", "0")   # MSMF opens much faster without them
import cv2

from common import camera_format, load_config

WAYS = {
    "dshow, format first": (cv2.CAP_DSHOW, ("format", "size", "fps")),
    "dshow, format last": (cv2.CAP_DSHOW, ("size", "fps", "format")),
    "dshow, fps first": (cv2.CAP_DSHOW, ("fps", "format", "size")),
    "dshow, no fps": (cv2.CAP_DSHOW, ("size", "format")),
    "msmf, format first": (cv2.CAP_MSMF, ("format", "size", "fps")),
    "msmf, format last": (cv2.CAP_MSMF, ("size", "fps", "format")),
}


def apply(cap, step, cfg):
    if step == "format":
        cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
    elif step == "size":
        cap.set(cv2.CAP_PROP_FRAME_WIDTH, cfg["frame_width"])
        cap.set(cv2.CAP_PROP_FRAME_HEIGHT, cfg["frame_height"])
    else:
        cap.set(cv2.CAP_PROP_FPS, cfg.get("camera_fps", 30))


def measure(cfg, api, steps, warmup=10, seconds=3.0):
    cap = cv2.VideoCapture(cfg["camera_index"], api)
    try:
        if not cap.isOpened():
            return "could not open (is track_box.py still running?)"
        for step in steps:
            apply(cap, step, cfg)
        for _ in range(warmup):
            if not cap.read()[0]:
                return "no picture"
        n, start, brightness = 0, time.perf_counter(), 0.0
        while time.perf_counter() - start < seconds:
            ok, frame = cap.read()
            if not ok:
                return "no picture"
            n, brightness = n + 1, frame.mean()
        fps = n / (time.perf_counter() - start)
        h, w = frame.shape[:2]
        return f"{fps:5.1f} fps   {w}x{h}   {camera_format(cap)}   brightness {brightness:.0f}"
    finally:
        cap.release()


if __name__ == "__main__":
    config = load_config()
    for name, (api, steps) in WAYS.items():
        print(f"{name:22s} {measure(config, api, steps)}", flush=True)

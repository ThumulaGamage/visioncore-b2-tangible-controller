"""Create the printable files:
  print/chessboard_A4.pdf  - calibration chessboard (print at 100%, A4 landscape)
  print/markers_A4.pdf     - the six ArUco markers for the box (print at 100%, A4 portrait)
Sizes come from config.json. After printing, MEASURE the real sizes and put them back into config.json.
"""
import os

import cv2
import numpy as np
from PIL import Image

from common import HERE, load_config

DPI = 300
MM = DPI / 25.4                      # pixels per millimetre


def px(mm):
    return int(round(mm * MM))


def save(img, name):
    out = os.path.join(HERE, "print")
    os.makedirs(out, exist_ok=True)
    Image.fromarray(img).save(os.path.join(out, name + ".pdf"), resolution=DPI)
    cv2.imwrite(os.path.join(out, name + ".png"), img)
    print("Saved print/" + name + ".pdf")


def chessboard(cfg):
    cols, rows = cfg["chessboard_inner_corners"]
    sq = cfg["chessboard_square_mm"]
    page = np.full((px(210), px(297)), 255, np.uint8)          # A4 landscape
    bw, bh = (cols + 1) * px(sq), (rows + 1) * px(sq)
    x0, y0 = (page.shape[1] - bw) // 2, (page.shape[0] - bh) // 2
    for r in range(rows + 1):
        for c in range(cols + 1):
            if (r + c) % 2 == 0:
                page[y0 + r * px(sq): y0 + (r + 1) * px(sq), x0 + c * px(sq): x0 + (c + 1) * px(sq)] = 0
    cv2.putText(page, f"{cols}x{rows} inner corners, square {sq} mm - print at 100%, measure a square with calipers",
                (px(10), page.shape[0] - px(6)), cv2.FONT_HERSHEY_SIMPLEX, 1.4, 0, 3)
    save(page, "chessboard_A4")


def markers(cfg):
    dictionary = cv2.aruco.getPredefinedDictionary(getattr(cv2.aruco, cfg["aruco_dictionary"]))
    size = cfg["marker_size_mm"]
    page = np.full((px(297), px(210)), 255, np.uint8)          # A4 portrait
    cell_w, cell_h = px(100), px(90)
    for k, mid in enumerate(cfg["marker_ids"]):
        r, c = divmod(k, 2)
        cx, cy = px(5) + c * cell_w + cell_w // 2, px(15) + r * cell_h + cell_h // 2
        m = cv2.aruco.generateImageMarker(dictionary, mid, px(size))
        x, y = cx - m.shape[1] // 2, cy - m.shape[0] // 2
        page[y:y + m.shape[0], x:x + m.shape[1]] = m
        # thin grey cutting square leaving a white border of 8 mm around the marker
        b = px(8)
        cv2.rectangle(page, (x - b, y - b), (x + m.shape[1] + b, y + m.shape[0] + b), 150, 5)
        cv2.putText(page, f"ID {mid}", (x - b, y - b - px(2)), cv2.FONT_HERSHEY_SIMPLEX, 1.6, 0, 3)
    cv2.putText(page, f"{cfg['aruco_dictionary']}, marker {size} mm - print at 100%, keep the white border",
                (px(8), page.shape[0] - px(8)), cv2.FONT_HERSHEY_SIMPLEX, 1.3, 0, 3)
    save(page, "markers_A4")


if __name__ == "__main__":
    cfg = load_config()
    chessboard(cfg)
    markers(cfg)

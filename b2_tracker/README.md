# B2 Tangible Controller – Team VisionCore (CO4204)

A webcam tracks a real box with ArUco markers on its faces. Python computes the box's 3-D position and
orientation and sends it to Unity, where a virtual object follows the box inside the Oculus Rift.

```
webcam -> detect markers -> one solvePnP on all visible markers (box model) -> reject outliers
       -> motion filter + velocity -> short prediction when hidden -> UDP -> Unity (PoseReceiver.cs)
```

## Install
```
pip install -r requirements.txt
```
Needs Python 3.11 or newer. Self-test last run with Python 3.15.2, OpenCV 5.1.0, NumPy 2.5.5 and Pillow 13.0.0.

## Run, in this order
| Step | Command | What it does |
|---|---|---|
| 1 | `python make_markers.py` | Makes `print/chessboard_A4.pdf` and `print/markers_A4.pdf`. Print both at **100%**. |
| 2 | – | Measure a chessboard square (calipers) and a marker's black square; put both into `config.json`. Glue one marker on each face of the box, flat. |
| 3 | `python calibrate.py` | SPACE captures a chessboard view (take 15–25), C calibrates. Saves `calibration.npz`. Aim for RMS < 0.5 px. |
| 4 | `python build_box_model.py` | Turn the box slowly so every face is seen together with a neighbour. S saves `box_model.json`. A model that fails the checks goes to `box_model_rejected.json` instead. |
| 5 | `python track_box.py` | Tracks the box and sends the pose to Unity on UDP port 5065. Q quits. |

Optional in `config.json`: `box_length_mm`, the box length. Set it if there is no marker opposite marker 0, so the
box centre is still correct. Marker 0 must be on an end and marker 3 on a side.

Comparison and testing options for `track_box.py`:
`--log run01.csv` (save every frame), `--single` (best single marker only), `--no-filter` (no smoothing),
`--record video.avi` (save the camera picture), `--camera video.avi --headless` (process a recorded video).

## Unity side (`unity/`)
`PoseReceiver.cs` receives the pose and moves the target object. `test_sender.py` sends fake poses to test Unity
without a camera. Scene setup: an empty `WebcamFrame` (where the webcam is in VR) with the tracked object as
its child; a `PoseReceiver` object with the script and its Target set to the tracked object.

UDP message, OpenCV camera frame (x right, y down, z forward), metres: `valid,x,y,z,qx,qy,qz,qw,age,vx,vy,vz,wx,wy,wz` (`age` = seconds since the picture was taken, `v` = velocity in m/s, `w` = turning speed as a rotation vector in rad/s; Unity uses these to predict).
Unity flips the y axis (position y, and quaternion x and z).

## Files
| File | Purpose |
|---|---|
| `config.json` | Camera, sizes, dictionary, UDP port, thresholds, filter settings |
| `common.py` | Shared helpers: camera, detector, marker geometry, rotation maths |
| `make_markers.py` | Printable chessboard and markers |
| `calibrate.py` | Camera calibration (live or `--images folder`) |
| `build_box_model.py` | Learns each marker's position on the box: pairwise poses, then bundle adjustment over all views, scaled to the known marker size |
| `track_box.py` | The tracker |
| `camera_test.py` | Measures which way of opening the webcam gives the best frame rate |
| `calibration.npz`, `box_model.json` | Our saved camera calibration and box model |
| `analyse_runs.py` | Turns the `--log` CSV files into a results table for the report |
| `tests/synthetic_test.py` | Self-test with a rendered cube of known pose (no camera) |
| `tests/make_test_media.py` | Makes test chessboard images and a box video |

## Self-test without a camera
```
python tests/synthetic_test.py
```
Results (rendered 8 cm cube, 6 cm markers):

| Check | Result |
|---|---|
| Tracking, perfect box model, 150 random poses | 0 failures, median error 1.71 mm and 0.25° |
| Box model learned from images | max corner-distance error 0.57 mm |
| Tracking with the learned model | 0 failures, median error 3.35 mm and 0.25° |
| Jitter, still box, fused vs single marker | 0.11 mm vs 0.20 mm |
| Only one marker visible | 37 of 40 poses within 1 cm |

The overall result is `CHECK`, not `PASS`: the box-model check misses a marker that was moved on purpose.
These are synthetic results. Real-box results are in [test_results/results.md](../test_results/results.md).

## Parameters and why
| Parameter | Value | Reason |
|---|---|---|
| `max_reproj_error_px` | 4.0 | A correct pose fits within 1–2 px; above 4 px a marker is likely misdetected and is dropped |
| `hold_time_s` | 0.5 | Long enough to bridge a hand passing over the box, short enough that a lost box does not freeze in VR |
| `filter_min_cutoff` | 0.7 | Lower = calmer when the box is held still |
| `filter_beta`, `filter_beta_rotation` | 20, 4 | Higher = less lag when moving, but more jitter |
| `camera_exposure` | -8 | Shortest exposure, as a power of 2 (-8 = 1/256 s). Longer is used if the room is too dark. `null` = automatic |
| `camera_delay_ms` | 35 | Exposure and transfer time of the camera. An estimate, not measured |

## Credits
Uses OpenCV (ArUco, solvePnP, calibrateCamera). The speed-dependent cut-off of the filter follows the One Euro filter: Casiez, Roussel and Vogel, CHI 2012.

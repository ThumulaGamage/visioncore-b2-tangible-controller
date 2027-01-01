# VisionCore B2 – Progress

**Last updated:** 21 December 2026 · **Branch:** `feature/held-objects` · **Latest commit:** `a6bc6ac` (18 December)

## Summary
The main code is written. The current stage is real-camera testing, and it is blocked by a box model that looks wrong.

## Data flow
```
Real box -> webcam -> marker detection -> solvePnP on all visible markers -> outlier rejection
         -> motion filter with velocity -> hold pose when hidden -> UDP (port 5065) -> Unity -> Oculus Rift
```

## Implemented parts

### Python tracker (`b2_tracker/`)
| Part | File | What it does |
|---|---|---|
| Printables | `make_markers.py` | Makes the chessboard and 6×6 marker sheets |
| Camera calibration | `calibrate.py` | Chessboard calibration, live or from images |
| Box model builder | `build_box_model.py` | Learns where each marker sits on the box |
| Tracking | `track_box.py` | One pose from all visible markers; drops markers with more than 4 px error |
| Smoothing | `track_box.py` | Alpha-beta filter on position and rotation, cut-off rises with speed; velocities are sent to Unity for prediction |
| Occlusion handling | `track_box.py` | Holds the last pose for 0.5 s, then reports lost |
| Test options | `track_box.py` | CSV logging, single-marker comparison, no-filter comparison, recorded video input |
| Self-test | `tests/synthetic_test.py` | Checks tracking on a rendered cube, no camera needed |

### Unity (`Assets/Scripts/`, scene `B2_Main`)
| Part | File | What it does |
|---|---|---|
| Pose receiver | `PoseReceiver.cs` | Receives UDP poses, converts OpenCV axes to Unity axes, moves the tracked box |
| Held objects | `HeldObjects.cs` | Sword, torch and clipboard, switcher (1/2/3, Tab, controller A), fade on loss, status panel, ghost box (G) |
| Camera-to-VR alignment | `AlignmentCalibrator.cs` | Fits the webcam position from box and right-controller position pairs, saves and reloads it |

## Verification so far
| Item | Status |
|---|---|
| Unity receiving poses from the fake tracker | Tested (as recorded in the README) |
| Python tracker on synthetic data | Passed on 21 December (results below) |
| Camera calibration | Done, RMS 0.18 px (target below 0.5 px) |
| Held objects in the headset | Not yet tested |
| Camera-to-VR alignment | No test recorded |
| Tracking the real box | No results recorded |

### Synthetic self-test, 21 December
| Check | Result |
|---|---|
| Ideal box model, 150 random poses | 0 failures, median error 1.87 mm and 0.25° |
| Learned box model, 150 random poses | 0 failures, median error 3.67 mm and 0.27° |
| Box model builder, max corner-distance error | 0.75 mm |
| Jitter, all markers vs single marker | 0.11 mm vs 0.20 mm |
| One marker visible | 33 of 40 poses within 1 cm |

These are synthetic results, not real-camera results.

## In progress: real-camera setup

### Done
- Switched to `DICT_6X6_250` markers (60 mm) and regenerated the print sheets.
- Calibrated the camera (`calibration.npz`).
- Saved a first box model (`box_model.json`).

### Blocker: the box model needs rebuilding
- Markers 2 and 4 are too large for the narrow faces, so one white edge is missing. The detector does not find them in close-up photos of the box.
- Marker 1 is tilted about 26° from the other faces, marker 5 about 18°, and marker 4's corners are about 5 mm out of flat.
- Marker 1's distance from the others (260–340 mm) may be correct if it is on the far end, because the box is long. This still has to be checked.

Planned fix: replace all six markers with 45 mm ones (`print/markers_45mm_A4.pdf`), set `marker_size_mm` to the measured size, then rebuild the box model.

## Next steps
- [ ] Rebuild the box model (`python build_box_model.py`)
- [ ] Track the real box with Unity running and confirm the object stays attached
- [ ] Run camera-to-VR alignment with the Rift
- [ ] Test the sword, torch and clipboard in the headset
- [ ] Do ten logged test runs (`python track_box.py --log run01.csv`)
- [ ] Failure analysis, video and report

## Housekeeping
- [ ] Push commit `a6bc6ac`
- [ ] Bring `feature/held-objects` and `main` together (each has work the other lacks)
- [ ] Update `README.md`: alignment is still marked "Planned", registration numbers are blank
- [ ] Agree on one Unity version (README says 6000.7.0f1, one local copy uses 6000.7.1f1)

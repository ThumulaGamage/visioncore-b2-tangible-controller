# VisionCore B2 – Tangible Controller

**CO4204 Computer Vision and Image Processing – Mini Project (Category B, VR headset)**
University of Sri Jayewardenepura · Team VisionCore · Supervisor: Dr. Udaya Wijenayake

You hold a real box with ArUco markers on its faces. A webcam tracks the box, Python computes its 3-D position and
orientation, and Unity shows a virtual object (a sword, torch or clipboard) locked to the box inside the Oculus Rift.
The user feels the real object's weight while seeing the virtual one.

```
Real box -> Webcam -> Python / OpenCV                                   -> UDP -> Unity / OpenXR -> Oculus Rift
                      detect markers -> one solvePnP on all markers
                      -> reject outliers -> motion filter + velocity -> short prediction when hidden
```

**It works when** a user can pick up the box, rotate it and set it down, and the virtual object stays attached
with no visible drift.

## Repository layout
| Folder | Contents |
|---|---|
| `Assets/` | Unity project: scene `Scenes/B2_Main`, scripts in `Scripts/` (`PoseReceiver.cs`, `HeldObjects.cs`, `AlignmentCalibrator.cs`, `HeadsetSwitch.cs`, `KingdomScene.cs`, `GripHand.cs`, `PlayerBody.cs`, `SkinnedPieces.cs`, `KingdomUI.cs`), hand models in `Resources/Hands/` |
| `Packages/`, `ProjectSettings/` | Unity package list and project settings (OpenXR, Oculus Touch profile) |
| `b2_tracker/` | Python tracker: calibration, box model, tracking, printable markers, self-tests (see its [README](b2_tracker/README.md)) |
| `test_results/` | Real-box test logs, alignment data and [results.md](test_results/results.md) |
| [architecture.md](architecture.md) | System design: parts, data flow, coordinate systems and design decisions |

## Requirements
| Part | Version |
|---|---|
| Unity | 6000.7.1f1 (Unity 6.7 LTS), Windows build target |
| Unity packages | OpenXR, XR Interaction Toolkit (Starter Assets and XR Device Simulator samples) |
| Headset | Oculus Rift (CV1 or S) with the Meta Quest Link / Oculus PC app, OpenXR runtime set as active |
| Python | 3.11 or newer, with OpenCV, NumPy and Pillow (`b2_tracker/requirements.txt`) |
| Camera | USB webcam (720p or 1080p) on a fixed tripod |

### Libraries and versions
Python (`pip install -r b2_tracker/requirements.txt`). These are the versions the self-test was last run with:

| Library | Version | Used for |
|---|---|---|
| Python | 3.15.2 | Tracker |
| OpenCV (`opencv-python`) | 5.1.0 | Markers, calibration, pose |
| NumPy | 2.5.5 | Calculations |
| Pillow | 13.0.0 | Printable PDF pages |

Unity packages (installed by Unity from `Packages/manifest.json` when the project opens):

| Package | Version |
|---|---|
| OpenXR Plugin | 1.19.0 |
| XR Interaction Toolkit | 3.7.0 |
| XR Plugin Management | 6.0.0 |
| XR Core Utilities | 6.0.0 |
| XR Hands | 1.10.0 |
| XR Composition Layers | 2.6.1 |
| AR Foundation | 6.7.1 |
| Unity OpenXR: Meta | 2.7.0 |
| Unity OpenXR: Android XR | 1.5.0 |
| Input System | 6.7.0 |
| Universal Render Pipeline | 17.7.0 |
| Unity UI and TextMesh Pro (`com.unity.ugui`) | 2.7.0 |

The VR template also brings in AR Foundation, Meta and Android XR; our scene does not need them. Editor-only packages are
listed in `Packages/manifest.json`.

## Quick start
1. Clone the repository and open the folder in **Unity Hub** (Add project from disk), using Unity 6000.7.1f1.
2. Open `Assets/Scenes/B2_Main` and press **Play**. Without a headset, the XR Device Simulator is used.
3. Install the Python packages:
   ```
   cd b2_tracker
   pip install -r requirements.txt
   ```
4. **Test without a camera:** with Unity in Play mode, run `python unity/test_sender.py` from `b2_tracker`.
   The sword moves in a circle and hides for 1 second every 6 seconds.
5. **With the real webcam and box**, from `b2_tracker`:
   | Step | Command |
   |---|---|
   | Make the chessboard and markers, print them at 100% (`print/` folder), measure them, update `config.json` | `python make_markers.py` |
   | Calibrate the camera (SPACE to capture 15–25 views, C to calibrate) | `python calibrate.py` |
   | Learn where each marker is on the box (turn it slowly, S to save) | `python build_box_model.py` |
   | Track the box and send the pose to Unity | `python track_box.py` |

6. **Align the webcam with the headset:** hold the right controller against the box, as close to its centre as possible,
   and pull the right trigger. Repeat at 6–10 places spread over the working area, then press Enter.
   Do this again whenever the webcam is moved.

## Controls
| Input | Action |
|---|---|
| 1 / 2 / 3 | Sword / torch / clipboard |
| Tab, or A on the right controller | Next object |
| G | Show or hide the outline of the real box |
| H | Show or hide the notice board |
| L, or Y on the left controller | Change the hand that holds the object |
| Right trigger, or C (Unity Editor only) | Record one alignment pair |
| Enter | Finish the alignment |
| R | Start the alignment again |

## How it works
| Stage | Method |
|---|---|
| Camera calibration | Chessboard, `cv2.calibrateCamera`, target RMS error below 0.5 px |
| Marker detection | ArUco `DICT_6X6_250` with sub-pixel corner refinement |
| Box model | Pairwise marker poses (IPPE), then bundle adjustment over all views, scaled to the printed marker size |
| Pose estimation | One `solvePnP` on the corners of all visible markers, previous pose as the starting guess |
| Outlier rejection | Drop the marker with the highest reprojection error above 4 px, then solve again |
| Smoothing | Alpha-beta filter on position and rotation, with a cut-off that rises with speed (idea from the One Euro filter); Unity predicts from its velocities |
| Occlusion | Continue the last movement while slowing down for up to 0.5 s, then report tracking lost |
| Unity | UDP receiver; converts OpenCV axes (y down) to Unity axes (y up); fades the object out when tracking is lost |
| Camera-to-VR alignment | Least-squares rigid fit (Horn's quaternion method) between box positions and Rift controller positions |
| Hand | Not tracked: shown closed around the object while the box moves, and returned to the side when the box has been still for 3 s |

## Results so far
### Synthetic self-test
`python b2_tracker/tests/synthetic_test.py`, rendered 8 cm cube with 6 cm markers:

| Check | Result |
|---|---|
| Tracking, perfect box model, 150 random poses | 0 failures, median error 1.71 mm and 0.25° |
| Tracking, learned box model, 150 random poses | 0 failures, median error 3.35 mm and 0.25° |
| Box model learned from images | Max corner-distance error 0.57 mm |
| Jitter, all markers fused vs single marker | 0.11 mm vs 0.20 mm |
| Only one marker visible | 37 of 40 poses within 1 cm |

The test's overall result is `CHECK`, not `PASS`: the box-model check finds a tilted marker, but misses one that was
moved on purpose.

### Real box (30 December 2026)
| Item | Result |
|---|---|
| Camera calibration | RMS error 0.18 px |
| Camera-to-VR alignment | 12.29 mm RMS over 8 pairs for runs 1 and 3; 11.11 mm in the latest alignment |
| Run 1: slow, normal light | **PASS** (tester). Pose measured in 79.8% of frames; the log also covers time before and after the run |
| Run 3: fast movement | Not judged yet. Pose measured in 61.1% of frames; the tester saw a delay |
| Run 4: room light lowered | Not judged yet. The tester saw a delay when the light went down |

Details and the pass rule are in [test_results/results.md](test_results/results.md).

### Known limits
- Fast movement and low light make tracking weaker and add delay.
- With one camera, tracking stops when the hand covers all visible markers.
- If the webcam moves, the alignment must be done again.

## Status
- [x] Unity VR project (OpenXR, Oculus Touch, XR rig, device simulator)
- [x] Python tracker written and self-tested
- [x] Camera calibrated and box model built
- [x] Real webcam tracking with the printed marker box
- [x] Virtual objects, kingdom scene, gripping hand and notice board
- [x] Camera-to-VR alignment, used with the headset
- [ ] Ten test runs (1 of 10 judged so far) and failure analysis

## Team
| Member | Responsibility |
|---|---|
| Member 1 (Reg. No.) | Camera calibration, marker box, marker detection, solvePnP |
| Member 2 (Reg. No.) | Multi-marker pose fusion, outlier rejection |
| Member 3 (Reg. No.) | Filtering, occlusion handling, test measurements |
| Member 4 (Reg. No.) | Unity, Oculus Rift, UDP streaming, camera-to-VR alignment |

## Credits
- [OpenCV](https://opencv.org/): ArUco detection, `solvePnP`, `calibrateCamera`
- [Unity XR Interaction Toolkit](https://docs.unity3d.com/Packages/com.unity.xr.interaction.toolkit@latest) and OpenXR plugin
- Hand models: Unity XR Hands package sample
- One Euro filter: G. Casiez, N. Roussel and D. Vogel, "1€ Filter", CHI 2012

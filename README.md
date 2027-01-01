# VisionCore B2 – Tangible Controller

**CO4204 Computer Vision and Image Processing – Mini Project (Category B, VR headset)**
University of Sri Jayewardenepura · Team VisionCore · Supervisor: Dr. Udaya Wijenayake

You hold a real box with ArUco markers on its faces. A webcam tracks the box, Python computes its 3-D position and
orientation, and Unity shows a virtual object (a sword, torch or clipboard) locked to the box inside the Oculus Rift.
The user feels the real object's weight while seeing the virtual one.

```
Real box -> Webcam -> Python / OpenCV                                   -> UDP -> Unity / OpenXR -> Oculus Rift
                      detect markers -> one solvePnP on all markers
                      -> reject outliers -> motion filter + velocity -> hold pose when hidden
```

**It works when** a user can pick up the box, rotate it and set it down, and the virtual object stays attached
with no visible drift.

## Repository layout
| Folder | Contents |
|---|---|
| `Assets/` | Unity project: scene `Scenes/B2_Main`, scripts in `Scripts/` (`PoseReceiver.cs`, `HeldObjects.cs`, `AlignmentCalibrator.cs`, `KingdomScene.cs`, `GripHand.cs`, `PlayerBody.cs`, `SkinnedPieces.cs`, `KingdomUI.cs`), hand models in `Resources/Hands/` |
| `Packages/`, `ProjectSettings/` | Unity package list and project settings (OpenXR, Oculus Touch profile) |
| `b2_tracker/` | Python tracker: calibration, box model, tracking, printable markers, self-tests (see its README) |

## Requirements
| Part | Version |
|---|---|
| Unity | 6000.7.0f1 (Unity 6.7 LTS), Windows build target |
| Unity packages | OpenXR, XR Interaction Toolkit (Starter Assets and XR Device Simulator samples) |
| Headset | Oculus Rift (CV1 or S) with the Meta Quest Link / Oculus PC app, OpenXR runtime set as active |
| Python | 3.11 or newer, with OpenCV, NumPy and Pillow (`b2_tracker/requirements.txt`) |
| Camera | USB webcam (720p or 1080p) on a fixed tripod |

## Quick start
1. Clone the repository and open the folder in **Unity Hub** (Add project from disk), using Unity 6000.7.0f1.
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
   | Print the chessboard and markers at 100% (`print/` folder), measure them, update `config.json` | `python make_markers.py` |
   | Calibrate the camera (SPACE to capture 15–25 views, C to calibrate) | `python calibrate.py` |
   | Learn where each marker is on the box (turn it slowly, S to save) | `python build_box_model.py` |
   | Track the box and send the pose to Unity | `python track_box.py` |

## How it works
| Stage | Method |
|---|---|
| Camera calibration | Chessboard, `cv2.calibrateCamera`, target RMS error below 0.5 px |
| Marker detection | ArUco `DICT_6X6_250` with sub-pixel corner refinement |
| Box model | Pairwise marker poses (IPPE), then corner triangulation from all views, scaled to the printed marker size |
| Pose estimation | One `solvePnP` on the corners of all visible markers, previous pose as the starting guess |
| Outlier rejection | Drop the marker with the highest reprojection error above 4 px, then solve again |
| Smoothing | Alpha-beta filter on position and rotation, with a cut-off that rises with speed (idea from the One Euro filter); Unity predicts from its velocities |
| Occlusion | Hold the last pose for up to 0.5 s, then report tracking lost |
| Unity | UDP receiver; converts OpenCV axes (y down) to Unity axes (y up); hides the object when tracking is lost |
| Camera-to-VR alignment | Least-squares rigid fit (Horn's quaternion method) between box positions and Rift controller positions |
| Hand | Not tracked: shown closed around the object while the box moves, and removed when the box has been still for 2 s |

## Results so far
Synthetic self-test (`python b2_tracker/tests/synthetic_test.py`, rendered 8 cm cube with 6 cm markers):

| Check | Result |
|---|---|
| Tracking, 150 random poses | 0 failures, median error 1.7 mm and 0.3° |
| Box model learned from images | Max corner error 0.8 mm |
| Jitter, all markers fused vs single marker | 0.09 mm vs 0.20 mm |

Real-camera results and the ten test runs will be added after testing in the lab.

## Status
- [x] Unity VR project (OpenXR, Oculus Touch, XR rig, device simulator)
- [x] Unity receives the pose and moves the virtual sword (tested with the fake tracker)
- [x] Python tracker written and self-tested
- [x] Sword, torch and clipboard models, object switcher (1/2/3, Tab, controller A), smooth fade, status panel, ghost box (G) - in `HeldObjects.cs`, still to test in the headset
- [x] Kingdom scene, gripping hand and in-headset notice board (built from code when Play is pressed) - still to test in the headset
- [x] Camera-to-VR alignment tool (`AlignmentCalibrator.cs`) - still to test in the headset
- [ ] Real webcam tracking with the printed marker box
- [ ] Ten test runs, failure analysis, video and report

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
- Code written by Team VisionCore with help from an AI assistant (Claude). Each member can explain their own part.

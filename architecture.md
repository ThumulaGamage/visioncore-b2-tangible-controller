# VisionCore B2 – Architecture

How the tangible controller is built: its parts, how data moves between them, and why it is designed this way.
For installation and use, see [README.md](README.md). For test results, see [test_results/results.md](test_results/results.md).

## 1. Overview

The user holds a real box with six ArUco markers. A webcam films the box, a Python program calculates its pose
(position and rotation), and Unity draws a sword, torch or clipboard in the same place inside the Oculus Rift.

The system is two programs on the same PC, joined by UDP:

```mermaid
flowchart LR
    Box["Real box<br/>6 ArUco markers"] --> Cam["USB webcam<br/>1280 x 720"]
    Cam --> Py["Python tracker<br/>OpenCV"]
    Py -->|"UDP, port 5065"| Un["Unity<br/>OpenXR"]
    Un --> Rift["Oculus Rift"]
    Rift -->|"head and controllers"| Un
```

| Program | Job | Does not do |
|---|---|---|
| Python tracker (`b2_tracker/`) | All computer vision: camera, markers, pose, filtering | Knows nothing about VR |
| Unity (`Assets/Scripts/`) | VR scene, prediction, alignment, virtual objects, user input | Does no image processing |

Because the only link is a short text message, each side can be tested alone. `unity/test_sender.py` replaces the
tracker, and a recorded video replaces the webcam.

## 2. Set-up data

These steps are done before tracking. Each one saves a file that is used later.

```mermaid
flowchart LR
    CB["Chessboard views"] --> Cal["calibrate.py"] --> NPZ["calibration.npz"]
    Turn["Video of the box turning"] --> BM["build_box_model.py"] --> BJ["box_model.json"]
    NPZ --> BM
    NPZ --> TB["track_box.py"]
    BJ --> TB
    CFG["config.json"] --> TB
    Pairs["Box and controller pairs"] --> AC["AlignmentCalibrator.cs"] --> AJ["b2_alignment.json"]
```

| File | Contents | Make it again when |
|---|---|---|
| `config.json` | Camera, marker sizes, UDP address, thresholds, filter settings | The hardware or print size changes |
| `calibration.npz` | Camera matrix and lens distortion | The camera, resolution or focus changes |
| `box_model.json` | 3-D corners of every marker, in the box frame (metres) | A marker is moved or replaced |
| `b2_alignment.json` | Position and rotation of the webcam in the VR world | The webcam moves, or the headset's room set-up changes |

`b2_alignment.json` is saved in Unity's `Application.persistentDataPath`, not in the repository, because it belongs to one room.

## 3. Python tracker

### Files
| File | Role |
|---|---|
| `common.py` | Opens the camera, sets exposure, detects markers, loads the saved files, converts rotations |
| `calibrate.py` | Camera calibration from chessboard views |
| `build_box_model.py` | Learns where each marker is on the box (pairwise poses, then bundle adjustment) and checks the result |
| `track_box.py` | The live tracker: `BoxTracker` finds the pose and `PoseFilter` smooths it |
| `analyse_runs.py` | Makes a results table from the CSV logs |
| `tests/` | Self-test on rendered images, without a camera |

### Steps for every frame
```mermaid
flowchart TD
    A["Newest camera frame<br/>LatestFrame"] --> B["Grayscale"]
    B --> C["Detect markers<br/>3 threshold passes"]
    C --> D["Choose the starting pose"]
    D --> E["One solvePnP on all<br/>visible corners"]
    E --> F{"Worst marker error<br/>above 4 px?"}
    F -->|"no"| H["Filter the pose and<br/>measure velocity"]
    F -->|"yes, others left"| G["Drop that marker"] --> D
    F -->|"yes, none left"| I["No pose in this frame"]
    H --> J["Send by UDP"]
    I --> K["Hold or report lost"] --> J
```

1. **Newest frame.** `LatestFrame` reads the camera on its own thread and keeps only the latest picture, so delay does not build up.
2. **Detection.** `MultiPassDetector` runs the ArUco detector with three threshold settings and joins the results. This helps with low-contrast markers. Corners are refined to sub-pixel accuracy.
3. **Starting pose.** Each marker alone gives two possible poses (IPPE). With two or more markers, the last pose is also tried, and the one with the lowest error is used. With one marker, the choice also prefers a pose that is close to the last one and in which no undetected marker should be clearly visible.
4. **Pose.** All visible corners go into one `solvePnP`, which is steadier than averaging separate poses.
5. **Outlier rejection.** If the worst marker is more than 4 px off, it is dropped and the pose is solved again.
6. **Filter.** An alpha-beta filter predicts from the velocity and corrects with the measurement. Its cut-off rises with speed, an idea from the One Euro filter: calm when still, quick when moving.

### Tracking states
```mermaid
stateDiagram-v2
    [*] --> LOST
    LOST --> TRACKING: pose found
    TRACKING --> HOLDING: no pose in this frame
    HOLDING --> TRACKING: pose found
    HOLDING --> LOST: no pose for 0.5 s
```

| State | Sent to Unity |
|---|---|
| TRACKING | The measured and filtered pose, `valid = 1` |
| HOLDING | The last movement continued while slowing down, `valid = 1` |
| LOST | `valid = 0` |

## 4. Link between the programs

One ASCII text message is sent per camera frame to `127.0.0.1:5065`:

```
valid,x,y,z,qx,qy,qz,qw,age,vx,vy,vz,wx,wy,wz
```

| Field | Meaning |
|---|---|
| `valid` | 1 = pose can be used, 0 = tracking lost (only the first eight values are sent) |
| `x,y,z` | Position in metres |
| `qx,qy,qz,qw` | Rotation as a quaternion |
| `age` | Estimated seconds since the picture was taken |
| `vx,vy,vz` | Velocity, m/s |
| `wx,wy,wz` | Turning speed as a rotation vector, rad/s |

All values use OpenCV camera axes. UDP is used because a new pose is more useful than an old one: a lost message is
simply replaced by the next, with no waiting.

## 5. Unity application

### Scene `B2_Main`
```
B2_Main
├── XR Origin (XR Rig)       headset and controllers
├── XR Device Simulator      used only when there is no headset
├── WebcamFrame              where the webcam is in the VR world (set by AlignmentCalibrator)
│   └── TrackedBox           moved by PoseReceiver; has HeldObjects
├── PoseReceiver
├── AlignmentCalibrator
└── Floor (with Plane), Directional Light
```

The courtyard, hands, body and notice board are not in the scene file. They are created by code when Play starts.

### Scripts
| Script | Role |
|---|---|
| `PoseReceiver.cs` | Receives messages on a background thread, converts the axes, predicts, and moves `TrackedBox` |
| `AlignmentCalibrator.cs` | Finds the webcam's place in VR and moves `WebcamFrame` there |
| `HeldObjects.cs` | Builds the sword, torch and clipboard; switches between them; fades them when tracking is lost |
| `GripHand.cs` | Works out the arm and hand that hold the object, and changes hands |
| `PlayerBody.cs` | The player's body and shadow, worked out from the headset position |
| `SkinnedPieces.cs` | Loads the arm and body models from `Resources/Hands` |
| `KingdomScene.cs` | Builds the courtyard; also starts `GripHand` and `KingdomUI` |
| `KingdomUI.cs` | Notice board in VR: objects, tracking state and alignment advice |
| `HeadsetSwitch.cs` | Turns the device simulator off when a real headset is running |

```mermaid
flowchart TD
    UDP["UDP message"] --> PR["PoseReceiver"]
    PR -->|"moves"| TB["TrackedBox"]
    AC["AlignmentCalibrator"] -->|"places"| WF["WebcamFrame"]
    WF -->|"parent of"| TB
    PR -->|"tracking state"| HO["HeldObjects"]
    TB --> HO
    KS["KingdomScene"] -->|"creates"| GH["GripHand"]
    KS -->|"creates"| UI["KingdomUI"]
    HO --> GH
    GH -->|"creates"| PB["PlayerBody"]
    HO --> UI
    PR --> UI
    AC --> UI
```

### Delay compensation
A pose is already about 60 ms old when it arrives, and the headset draws more often than the camera takes pictures.
`PoseReceiver` therefore continues the movement from the time of the picture, using the velocities sent by Python. It
leaves 30 ms of the delay unpredicted and never predicts more than 70 ms, so the object does not shoot far past a hand that stops.

## 6. Coordinate systems

A point on the box passes through these frames:

```
marker  ->  box  ->  webcam (OpenCV)  ->  WebcamFrame (Unity)  ->  VR world
   box model   solvePnP         flip y axis            alignment
```

| Step | Conversion |
|---|---|
| Webcam to `WebcamFrame` | OpenCV has y down and Unity has y up: position `(x, -y, z)`, quaternion `(-qx, qy, -qz, qw)` |
| `WebcamFrame` to VR world | One rotation and one translation, found by the alignment |

**Alignment.** The user holds the right controller against the box at several places. Each place gives a pair: box
position `a` from the webcam and controller position `b` from the headset. The program finds the rotation `R` and
translation `t` that minimise `sum |R a + t - b|²`, using Horn's quaternion method. It needs at least 4 pairs (8 are
recommended) and refuses points that are almost on one line.

## 7. Main design decisions

| Decision | Reason |
|---|---|
| ArUco markers instead of general object detection | Known size and clear corners give a full 3-D pose from one camera, with no training data |
| A marker on each face | At least one marker can usually be seen while the box is turned |
| Box model learned from video | Hand-glued markers are never placed perfectly |
| One `solvePnP` for all markers | Less jitter than one marker: 0.11 mm against 0.20 mm in the synthetic test |
| Separate Python and Unity programs | OpenCV is easy to use in Python, and each side can be tested alone |
| Prediction in Unity, not in Python | Only Unity knows when each headset frame is drawn |
| Objects and courtyard built from code | The scene file stays small |

## 8. Limits

- There is one camera, so tracking stops when the hand covers all visible markers.
- Fast movement and low light make tracking weaker and add delay.
- If the webcam moves, the alignment must be done again.
- During alignment the controller touches the outside of the box, not its centre, so a fixed offset of a few centimetres is possible.
- The hand and body are estimated from the box and headset. They are not tracked.

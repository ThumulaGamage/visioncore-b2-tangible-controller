# B2 Tangible controller: test results

Tested with the Oculus Rift S and a Logitech C930e webcam. The logs and alignments were recorded on 30 December 2026.
**8 of 11 runs passed.**

## Set-up
| Item | Value |
|---|---|
| Box | 70 x 235 x 45 mm, one marker on each of the six faces |
| Markers | `DICT_6X6_250`, IDs 0 to 5, black square 41.3 mm (measured with a ruler) |
| Camera | 1280 x 720 at 30 fps, exposure 1/256 s in runs 1, 3 and 4 |
| Camera calibration | RMS error 0.18 px |

## Pass rule
Agreed before run 1 and the same for every run.

- **PASS**: the box is picked up, rotated and set down, and the virtual object stays with it, with no visible jump or drift.
- If all markers are covered on purpose, the object may fade out, but it must be back in the right place within 1 second
  after they are uncovered.
- Anything else is a **FAIL**. A failed run is not replaced by a repeat.

## Test runs
The results are what the tester saw in the headset. Runs 1 and 3 also have their own frame-by-frame log.
The other runs were recorded inside the continuous session logs. The same table is in `all_runs_summary.csv`.

| Run | What we tried | What happened | Result | Log |
|---|---|---|---|---|
| 1 | Normal light, slow turning | The sword stayed with the box | **PASS** | `runs/run01_slow.csv` |
| 2 | Box turned all the way round | Turning and moving were smooth, and the sword stayed with the box | **PASS** | session logs |
| 3 | Fast movement | Visible delay, and the sword jumped (largest jump 418 mm) | **FAIL** | `runs/run03_fast.csv` |
| 4 | Room light lowered during the run | The sword separated from the box and lagged behind when the light went down | **FAIL** | session logs |
| 5 | Strong light from one side (phone torch) | No difference noticed | **PASS** | session logs |
| 6 | One marker covered | No difference noticed | **PASS** | session logs |
| 7 | All markers covered for 2 seconds | The sword disappeared and was back within 1 second of uncovering | **PASS** | session logs |
| 8 | Box far from the camera | The sword lagged or jumped even in view, and disappeared when the box left the view | **FAIL** | session logs |
| 9 | A different person holding the box | No difference noticed | **PASS** | session logs |
| 10 | Box put back in the same place five times | The sword appeared to return to the same place. Only the virtual hand let go, as designed | **PASS** | session logs |
| 11 | False markers placed near the box | The sword stayed on the box | **PASS** | session logs |

## Log numbers
| | Run 1 (slow) | Run 3 (fast) |
|---|---|---|
| Time of the log | 21:19:38 to 21:23:51 | 21:34:23 to 21:35:02 |
| Length of the log | 252 s | 39 s |
| Pose measured | 79.8 % | 61.1 % |
| Held (no marker found, for up to 0.5 s) | 6.1 % | 21.0 % |
| Lost | 14.1 % | 17.9 % |
| Number of losses | 14 | 5 |
| Longest gap | 10.83 s | 3.49 s |
| File | `runs/run01_slow.csv` | `runs/run03_fast.csv` |

The run 1 log also covers the time before and after the run, so its losses cannot be placed inside the run.
Run 1 was recorded twice. The second recording is used, because the tester gave no result for the first.

## Camera-to-VR alignment
| Attempt | Time | Pairs | RMS error |
|---|---|---|---|
| 1 | 19:30 | 20 | 52.53 mm |
| 2 | 19:45 | 8 | 22.77 mm |
| 3 | 19:56 | 8 | 18.59 mm |
| 4 (used for runs 1 and 3) | 20:25 | 8 | 12.29 mm |
| 5 | 22:30 | 8 | 18.93 mm |
| 6 | 22:51 | 8 | 17.28 mm |
| 7 | 23:05 | 8 | 13.46 mm |
| 8 (made after the runs) | 23:55 | 8 | 11.11 mm |

- From attempt 2 on, the box was moved through a larger volume.
- Attempt 4 was also checked by eye: with the controller held against the real box, the virtual controller overlapped the
  virtual box.
- The controller is held on the surface of the box, not at its centre. A constant offset of a few centimetres is possible,
  and the RMS error does not show it.

## Files
| Folder or file | Contents |
|---|---|
| `all_runs_summary.csv` | The result of each of the 11 runs |
| `runs/` | Separate logs of runs 1 and 3 |
| `sessions/` | Continuous tracker logs of the test session, including the time between runs |
| `alignment/` | Saved camera-to-VR alignments, attempts 2 to 8 |

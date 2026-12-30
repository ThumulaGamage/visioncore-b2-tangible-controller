# B2 Tangible controller: test results

Branch `feature/held-objects`, commit `4c30adc` plus uncommitted changes made before the runs (30 December 2026).

## Set-up before the runs
- Marker size corrected from 60 mm to 41.3 mm (black square measured with a ruler); `box_model.json` scaled by the same factor.
- Box outline set to the measured box: 70 x 235 x 45 mm.
- Not done: the camera distance was not compared with a tape measure.

## Alignment attempts
| Attempt | Time | Pairs | RMS error | Used? | Notes |
|---|---|---|---|---|---|
| 1 | 19:30 | 20 | 52.53 mm | No | Box moved through only about 13 x 8 x 13 cm; the webcam was moved afterwards |
| 2 | 19:45 | 8 | 22.77 mm | No, overwritten by pair 9 | Tilt about 1.7 degrees; largest error at pair 1 (42.97 mm), smallest at pair 6 (3.27 mm). Copy kept in alignment_attempt2_8pairs.json |
| 2 + accidental pair | 19:46 | 9 | 60.67 mm | No | The trigger was pulled by mistake (pair 9 error 154.11 mm) before Enter was pressed; to be repeated |
| 3 | 19:56 | 8 | 18.59 mm | No, the later check failed (see below) and it was replaced by attempt 4 | Tilt about 3 degrees; pair errors 10.77 to 24.05 mm. First tries recorded nothing because the left controller was held by mistake |
| 4 | 20:25 | 8 | 12.29 mm | Yes, for the 10 runs | Tilt about 5 degrees; pair errors 2.23 to 17.42 mm. Unity was restarted before this attempt (it stopped responding while starting OpenXR) |

### Eye check of attempt 3 (not finished)
- 19:58: the headset session stopped and restarted for about 2 seconds, after the alignment was saved.
- After that the tester reported that the sword appeared to the side of the real box, and that this was put right with the controller. The log shows no new alignment, so the method is not known.
- 20:04 screenshot: outline (G) visible, box tracked. The virtual controller is not in the picture, so the match with the real box is not confirmed.
- Controller check: with the right controller reported as held against the real box, the virtual controller was not next to the virtual box. **Attempt 3 no longer matches the real box.** The board still shows 19 mm because that value is from the time of calibration.
- The tester first chose to do the runs with attempt 3, then calibrated again (attempt 4) before any run was made. It is possible that the left controller was held in the check above.

### Eye check of attempt 4: good
- Screenshot after 20:25: with the right controller held against the real box, the virtual controller overlaps the virtual box (outline G) and the hand closes around the handle.
- Limit of this check: the controller was held on the surface of the box, not at its centre, so a constant offset of a few centimetres is possible and is not shown by the RMS error.
- After the headset was taken off (20:28) and put on again, the tester repeated the controller check and reported that the alignment is still right.

## Pass rule (agreed 30 December 2026, before run 1; the same for all 10 runs)
**PASS**: the box is picked up, rotated and set down, and the virtual object stays with it all through, with no visible jump or drift. If the markers are covered, the object is back in the right place within 1 second after they are uncovered. Anything else is a **FAIL**.
- Fading out while all markers are covered on purpose is expected and is not a fail.
- If the object disappears without the markers being covered on purpose, the run is a fail.
- A failed run stays a fail and is not replaced by a repeat.

Evidence: tracker log (`--log`, one CSV per run), what the tester saw in the headset, and a phone video that shows the real box and the Unity Game window.

## The 10 runs
| Run | Date and time | Condition | What happened (tester) | Log numbers | PASS/FAIL | Log file | Video |
|---|---|---|---|---|---|---|---|
| 1, first recording | 2026-12-30, log 21:14:49 to 21:18:32 | Normal light, slow | Tester gave no report and asked to go again | Whole log, 223 s, including getting ready: measured 76.0 %, held 4.7 %, lost 19.3 %, 11 losses, longest gap 20.67 s | Not judged | run01_normal_slow.csv | not reported |
| 1 | 2026-12-30, log from 21:19:38 to 21:23:51 | Normal light, slow | Tester: everything went right, the sword stayed with the box | Whole log, 252 s, the exact time of the run inside it is not known: measured 79.8 %, held 6.1 %, lost 14.1 %, 14 losses, longest gap 10.83 s. **Differs from the tester:** the log has 14 losses, but it also covers the time before and after the run, so it cannot show whether any of them happened during the run | **PASS** (tester) | run01b_normal_slow.csv | taken, run01_normal_slow |
| 3 | 2026-12-30, about 21:34:23 to 21:35:03 (found from the speed in the log, not marked live) | Fast movement | Tester: a delay when moving very fast | 39 s: measured 61.1 %, held 21.0 %, lost 17.9 %, 5 losses, longest gap 3.49 s, largest step between two frames 418 mm | waiting | run03_fast.csv | not reported |

From run 2 on, one tracker stays open for all runs (`session_all_runs.csv`). The start and stop of each run are spoken by the PC and saved in `run_times.csv`, and each run file holds the unchanged log rows between those two times.

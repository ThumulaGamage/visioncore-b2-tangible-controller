// AlignmentCalibrator.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Finds where the webcam is in the VR world, so the virtual object appears where the real box is.
//
// How to use: hold the right controller against the box, always at the same spot and as close to the
// box centre as possible. Keep both still, then pull the right trigger (or press C in the Editor).
// Repeat at 6-10 places spread over the whole working area (left/right, up/down, near/far).
//   Trigger / C : record one pair        Enter : finish (trigger pulls are ignored afterwards)
//   R           : reset and start again
//
// THE MATHS
// Each pair i holds the same physical point measured in two coordinate systems:
//   a_i = box position in WebcamFrame-local coordinates (from the tracker)
//   b_i = right controller position in Unity world coordinates (from the headset system)
// We want the rotation R and translation t (rigid: no scale) that minimise the squared error
//   E = sum | R a_i + t - b_i |^2
//
// 1. Translation. For any R, the best t maps the centroid of a onto the centroid of b:
//      t = mean(b) - R mean(a)
//    so we subtract the centroids and only the rotation is left to find.
// 2. Rotation. With centred points, minimising E is the same as maximising sum b_i . (R a_i).
//    This is the Kabsch problem, usually solved with an SVD of the 3x3 matrix H = sum a_i b_i^T.
//    Unity has no SVD, so we use HORN'S QUATERNION METHOD (B. K. P. Horn, 1987), which gives the
//    same least-squares answer. Writing R as a unit quaternion q turns the sum into
//      q^T N q
//    where N is a symmetric 4x4 matrix built from the entries of H. Over unit vectors q this is
//    largest when q is the eigenvector of N with the largest eigenvalue.
//    A unit quaternion is always a pure rotation, so no check for a mirrored result is needed.
// 3. Eigenvectors. N is symmetric, so Jacobi's method works: rotate pairs of axes until every
//    off-diagonal entry is zero. The diagonal then holds the eigenvalues, and the accumulated
//    rotations hold the eigenvectors.
//
// Unity is left-handed, but both point sets use Unity axes (PoseReceiver already flipped y) and the
// quaternion-to-rotation formula is the same algebra, so q can be used directly as a Unity Quaternion.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

public class AlignmentCalibrator : MonoBehaviour
{
    const int MinPairs = 4;

    [Tooltip("Gives the box position and whether it is being tracked")]
    public PoseReceiver poseReceiver;

    [Tooltip("The object to align: the parent of the tracked box")]
    public Transform webcamFrame;

    [Tooltip("Right Controller under the XR Origin")]
    public Transform rightController;

    [Tooltip("True while pairs are being collected. Starts on if there is no saved alignment.")]
    public bool calibrating;

    /// <summary>Pairs recorded since calibration started.</summary>
    public int PairCount => boxPoints.Count;

    /// <summary>RMS error of the alignment in use, in millimetres. 0 = none yet.</summary>
    public float RmsErrorMm { get; private set; }

    [Serializable]
    class SavedAlignment
    {
        public Vector3 position;
        public Quaternion rotation;
        public float rmsErrorMm;
        public int pairCount;
    }

    readonly List<Vector3> boxPoints = new List<Vector3>();          // a_i, WebcamFrame-local
    readonly List<Vector3> controllerPoints = new List<Vector3>();   // b_i, world
    readonly Queue<(float time, Vector3 box, Vector3 controller)> recent = new Queue<(float, Vector3, Vector3)>();  // last StillTime seconds
    Quaternion firstBoxRotation;                      // box rotation at pair 1, WebcamFrame-local
    readonly List<float> pairErrors = new List<float>();   // mm, for the alignment in use; empty before the first one
    InputAction trigger;
    bool triggerWasHeld;
    Vector3 scenePosition, startPosition;             // WebcamFrame as placed in the scene, and where R puts it
    Quaternion sceneRotation, startRotation;
    Vector3 holdPoint;                                // where the box is shown while there is no alignment
    bool hasHoldPoint, bringBox;

    static string FilePath => Path.Combine(Application.persistentDataPath, "b2_alignment.json");

    void Awake()
    {
        trigger = new InputAction("Record alignment pair", InputActionType.Button, "<XRController>{RightHand}/{TriggerButton}");
    }

    void OnEnable() => trigger.Enable();
    void OnDisable() => trigger.Disable();
    void OnDestroy() => trigger.Dispose();

    void Start()
    {
        if (poseReceiver == null || poseReceiver.target == null || webcamFrame == null || rightController == null)
        {
            Debug.LogError("AlignmentCalibrator: set Pose Receiver (with its Target), Webcam Frame and Right Controller.");
            enabled = false;
            return;
        }
        startPosition = scenePosition = webcamFrame.position;
        startRotation = sceneRotation = webcamFrame.rotation;
        if (!Load()) StartCalibration();
    }

    // LateUpdate, so the box and the controller have both been moved for this frame already.
    void LateUpdate()
    {
        BringBox();
        RememberMovement();

        // Compare with the last frame instead of using WasPressedThisFrame(): XR devices are also updated
        // just before rendering, and presses that arrive there are missed by WasPressedThisFrame().
        bool triggerHeld = trigger.IsPressed();
        bool triggerPulled = triggerHeld && !triggerWasHeld;
        triggerWasHeld = triggerHeld;

        Keyboard kb = Keyboard.current;
        if (kb != null && kb.rKey.wasPressedThisFrame) { StartCalibration(); return; }
        if (!calibrating) return;
        if (kb != null && kb.enterKey.wasPressedThisFrame) { FinishCalibration(); return; }

        bool record = triggerPulled;
#if UNITY_EDITOR
        record |= kb != null && kb.cKey.wasPressedThisFrame;
#endif
        if (record) RecordPair();
    }

    /// <summary>While there is no alignment yet, shows the box within the player's reach: its present position
    /// is put at the point "hold". An alignment that was measured or loaded is not changed.</summary>
    public void MoveStart(Vector3 position, Quaternion rotation, Vector3 hold)
    {
        if (!enabled) return;
        holdPoint = hold;
        hasHoldPoint = bringBox = true;
        startPosition = position + rotation * scenePosition;
        startRotation = rotation * sceneRotation;
        if (calibrating && RmsErrorMm == 0f) webcamFrame.SetPositionAndRotation(startPosition, startRotation);
    }

    // Waits until the camera sees the box, because its position is needed.
    void BringBox()
    {
        if (!bringBox || !calibrating || RmsErrorMm != 0f || !poseReceiver.IsTracking) return;
        bringBox = false;
        webcamFrame.position += holdPoint - poseReceiver.target.position;
    }

    void StartCalibration()
    {
        bringBox = hasHoldPoint;
        boxPoints.Clear();
        controllerPoints.Clear();
        pairErrors.Clear();
        webcamFrame.SetPositionAndRotation(startPosition, startRotation);
        calibrating = true;
        RmsErrorMm = 0f;
        Debug.Log("Alignment: calibrating. Hold the right controller to the box and pull the trigger (or C) at 6-10 places. " +
                  "Enter = finish, R = start again. A saved alignment is kept until a new one replaces it.");
    }

    void FinishCalibration()
    {
        if (boxPoints.Count < MinPairs)
        {
            Debug.LogWarning($"Alignment: only {boxPoints.Count} pairs, at least {MinPairs} are needed.");
            return;
        }
        calibrating = false;
        Debug.Log("Alignment: finished. Press R to calibrate again.");
    }

    void RecordPair()
    {
        if (!poseReceiver.IsTracking)
        {
            Debug.LogWarning("Alignment: pair not recorded, the box is not being tracked.");
            return;
        }
        boxPoints.Add(poseReceiver.target.localPosition);
        controllerPoints.Add(rightController.position);
        Debug.Log($"Alignment: recorded pair {boxPoints.Count}.");
        if (boxPoints.Count == 1) firstBoxRotation = poseReceiver.target.localRotation;
        if (boxPoints.Count >= MinPairs) SolveAndApply();
    }

    // ---- Advice for the person who aligns. It is only shown: it never blocks, changes or removes a pair.
    /// <summary>Number of pairs to aim for, and the RMS error (mm) that counts as good.</summary>
    public const int GoodPairs = 8;
    public const float GoodErrorMm = 15f, UsableErrorMm = 20f;
    const float StillTime = 0.5f, StillMm = 12f, NewPlaceMm = 120f, SameTurnDegrees = 15f, NearMetres = 0.45f, FarMetres = 1.05f;
    const float StartFarMetres = 0.7f, SideStep = 0.20f, UpStep = 0.15f, DepthStep = 0.25f;

    /// <summary>Error in mm of the newest pair. False until there is an alignment (at least 4 pairs).</summary>
    public bool NewestError(out float mm)
    {
        bool known = pairErrors.Count > 0 && pairErrors.Count == boxPoints.Count;
        mm = known ? pairErrors[pairErrors.Count - 1] : 0f;
        return known;
    }

    /// <summary>The pair with the largest error, counted from 1. False until there is an alignment.</summary>
    public bool WorstPair(out int number, out float mm)
    {
        number = 0;
        mm = 0f;
        for (int i = 0; i < pairErrors.Count; i++)
            if (pairErrors[i] > mm) { mm = pairErrors[i]; number = i + 1; }
        return number > 0;
    }

    // The 8 places are the corners of a block: a square near the camera, then the same square farther away.
    // Each place is a move from the pair before it, measured along the camera's own axes (x sideways, y up, z away).
    // Which way "right" is on the camera's x axis depends on where the person stands, so pair 2 decides it.
    // Returns the metres still to go, 0 or less = arrived.
    float ToNextPlace(Vector3 box, out string move)
    {
        int n = boxPoints.Count;
        move = "";
        if (n == 0) { move = "left, up, near the camera"; return box.z - StartFarMetres; }
        if (n >= GoodPairs) return 0f;
        Vector3 d = box - boxPoints[n - 1];
        float side = n >= 2 ? Mathf.Sign(boxPoints[1].x - boxPoints[0].x) : Mathf.Sign(d.x);
        switch (n)
        {
            case 1: case 5: move = "right"; return SideStep - side * d.x;
            case 3: case 7: move = "left"; return SideStep + side * d.x;
            case 2: move = "down"; return UpStep + d.y;
            case 6: move = "up"; return UpStep - d.y;
            default: move = "away from the camera"; return DepthStep - d.z;
        }
    }

    /// <summary>What to do before the next trigger pull. True = a good moment to pull it.</summary>
    public bool ReadyToRecord(out string advice)
    {
        if (!poseReceiver.IsTracking) { advice = "Show the markers to the camera"; return false; }
        Vector3 box = poseReceiver.target.localPosition;
        if (box.z < NearMetres) { advice = "Too near the camera: move back"; return false; }
        if (box.z > FarMetres) { advice = "Too far from the camera: come closer"; return false; }
        // The controller is not at the box centre, so turning the box moves it around the centre and adds error.
        if (boxPoints.Count > 0 && Quaternion.Angle(firstBoxRotation, poseReceiver.target.localRotation) > SameTurnDegrees)
        {
            advice = "Turn the box back as it was at point 1";
            return false;
        }
        string point = $"Point {boxPoints.Count + 1}: ";
        float toGo = ToNextPlace(box, out string move);
        if (toGo > 0f)
        {
            advice = boxPoints.Count == 0 ? point + move : $"{point}move {move}, {Mathf.CeilToInt(toGo * 100f)} cm more";
            return false;
        }
        foreach (Vector3 p in boxPoints)
            if (Vector3.Distance(p, box) * 1000f < NewPlaceMm) { advice = point + "move to a new place"; return false; }
        if (!IsStill()) { advice = point + (boxPoints.Count == 0 ? move + ", hold still" : "hold still"); return false; }
        advice = point + "READY, pull the trigger";
        return true;
    }

    void RememberMovement()
    {
        if (!calibrating || !poseReceiver.IsTracking) { recent.Clear(); return; }
        recent.Enqueue((Time.unscaledTime, poseReceiver.target.localPosition, rightController.position));
        while (Time.unscaledTime - recent.Peek().time > StillTime) recent.Dequeue();
    }

    bool IsStill()
    {
        if (recent.Count < 2 || Time.unscaledTime - recent.Peek().time < 0.8f * StillTime) return false;
        var first = recent.Peek();
        var box = new Bounds(first.box, Vector3.zero);
        var controller = new Bounds(first.controller, Vector3.zero);
        foreach (var r in recent) { box.Encapsulate(r.box); controller.Encapsulate(r.controller); }
        return box.size.magnitude * 1000f < StillMm && controller.size.magnitude * 1000f < StillMm;
    }

    void SolveAndApply()
    {
        if (!TrySolve(boxPoints, controllerPoints, out Quaternion rotation, out Vector3 translation))
        {
            Debug.LogWarning("Alignment: not applied, the points are almost on one line so the rotation is ambiguous. " +
                             "Record pairs in more varied places.");
            return;
        }
        webcamFrame.SetPositionAndRotation(translation, rotation);

        // Error of each pair: distance from the aligned box position to the controller position.
        var report = new StringBuilder();
        double sumSquares = 0;
        pairErrors.Clear();
        for (int i = 0; i < boxPoints.Count; i++)
        {
            float errorMm = Vector3.Distance(rotation * boxPoints[i] + translation, controllerPoints[i]) * 1000f;
            sumSquares += errorMm * errorMm;
            pairErrors.Add(errorMm);
            report.Append($"\n  pair {i + 1}: {errorMm:F2} mm");
        }
        float rmsMm = (float)Math.Sqrt(sumSquares / boxPoints.Count);
        RmsErrorMm = rmsMm;
        Debug.Log($"Alignment: RMS error {rmsMm:F2} mm over {boxPoints.Count} pairs{report}");
        Save(translation, rotation, rmsMm);
    }

    /// <summary>
    /// Best rigid transform with to[i] = rotation * from[i] + translation (least squares, no scale).
    /// Returns false if the points cannot fix the rotation, because they are (almost) on one line.
    /// </summary>
    public static bool TrySolve(IReadOnlyList<Vector3> from, IReadOnlyList<Vector3> to,
                                out Quaternion rotation, out Vector3 translation)
    {
        rotation = Quaternion.identity;
        translation = Vector3.zero;
        int count = from.Count;
        if (count < 3 || to.Count != count) return false;

        Vector3 fromMean = Vector3.zero, toMean = Vector3.zero;
        for (int i = 0; i < count; i++) { fromMean += from[i]; toMean += to[i]; }
        fromMean /= count;
        toMean /= count;

        // H = sum a b^T of the centred points. Row = axis of a, column = axis of b.
        var h = new double[3, 3];
        for (int i = 0; i < count; i++)
        {
            Vector3 a = from[i] - fromMean, b = to[i] - toMean;
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    h[r, c] += (double)a[r] * b[c];
        }

        // Horn's symmetric matrix N, for quaternions in the order (w, x, y, z).
        double xx = h[0, 0], xy = h[0, 1], xz = h[0, 2];
        double yx = h[1, 0], yy = h[1, 1], yz = h[1, 2];
        double zx = h[2, 0], zy = h[2, 1], zz = h[2, 2];
        var n = new double[4, 4]
        {
            { xx + yy + zz, yz - zy,       zx - xz,       xy - yx       },
            { yz - zy,      xx - yy - zz,  xy + yx,       zx + xz       },
            { zx - xz,      xy + yx,       yy - xx - zz,  yz + zy       },
            { xy - yx,      zx + xz,       yz + zy,       zz - xx - yy  },
        };
        JacobiEigen(n, out double[] values, out double[,] vectors);

        int best = 0;
        for (int i = 1; i < 4; i++) if (values[i] > values[best]) best = i;
        double second = double.NegativeInfinity;
        for (int i = 0; i < 4; i++) if (i != best) second = Math.Max(second, values[i]);

        // Points on one line can spin around it, so two eigenvalues are equal and q is not unique.
        // The 2% limit means the spread across the line must be about 10% of the spread along it.
        if (values[best] < 1e-12 || values[best] - second < 0.02 * values[best]) return false;

        rotation = new Quaternion((float)vectors[1, best], (float)vectors[2, best],
                                  (float)vectors[3, best], (float)vectors[0, best]).normalized;
        translation = toMean - rotation * fromMean;
        return true;
    }

    /// <summary>Eigenvalues and eigenvectors (columns) of a symmetric matrix. Overwrites m.</summary>
    static void JacobiEigen(double[,] m, out double[] values, out double[,] vectors)
    {
        int size = m.GetLength(0);
        vectors = new double[size, size];
        for (int i = 0; i < size; i++) vectors[i, i] = 1;

        for (int sweep = 0; sweep < 50; sweep++)
        {
            double off = 0, diagonal = 0;
            for (int p = 0; p < size; p++)
            {
                diagonal += m[p, p] * m[p, p];
                for (int q = p + 1; q < size; q++) off += m[p, q] * m[p, q];
            }
            if (off <= 1e-30 * diagonal) break;

            for (int p = 0; p < size; p++)
                for (int q = p + 1; q < size; q++)
                {
                    if (m[p, q] == 0) continue;
                    // Angle that makes m[p,q] zero: cot(2 * angle) = (m[q,q] - m[p,p]) / (2 m[p,q])
                    double theta = (m[q, q] - m[p, p]) / (2 * m[p, q]);
                    double t = (theta >= 0 ? 1 : -1) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    double c = 1 / Math.Sqrt(t * t + 1), s = t * c;

                    for (int k = 0; k < size; k++)               // columns p and q:  m = m J
                    {
                        double kp = m[k, p], kq = m[k, q];
                        m[k, p] = c * kp - s * kq;
                        m[k, q] = s * kp + c * kq;
                    }
                    for (int k = 0; k < size; k++)               // rows p and q:  m = J^T m
                    {
                        double pk = m[p, k], qk = m[q, k];
                        m[p, k] = c * pk - s * qk;
                        m[q, k] = s * pk + c * qk;
                    }
                    for (int k = 0; k < size; k++)               // collect the rotations:  V = V J
                    {
                        double kp = vectors[k, p], kq = vectors[k, q];
                        vectors[k, p] = c * kp - s * kq;
                        vectors[k, q] = s * kp + c * kq;
                    }
                }
        }

        values = new double[size];
        for (int i = 0; i < size; i++) values[i] = m[i, i];
    }

    void Save(Vector3 position, Quaternion rotation, float rmsMm)
    {
        var data = new SavedAlignment
        {
            position = position, rotation = rotation, rmsErrorMm = rmsMm, pairCount = boxPoints.Count
        };
        try
        {
            File.WriteAllText(FilePath, JsonUtility.ToJson(data, true));
            Debug.Log("Alignment: saved to " + FilePath);
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
        {
            Debug.LogError("Alignment: could not save to " + FilePath + ": " + e.Message);
        }
    }

    bool Load()
    {
        if (!File.Exists(FilePath)) return false;
        try
        {
            var data = JsonUtility.FromJson<SavedAlignment>(File.ReadAllText(FilePath));
            if (data == null || data.pairCount < MinPairs) throw new ArgumentException("no alignment in the file");
            webcamFrame.SetPositionAndRotation(data.position, data.rotation.normalized);
            calibrating = false;
            RmsErrorMm = data.rmsErrorMm;
            Debug.Log($"Alignment: loaded {FilePath} (RMS {data.rmsErrorMm:F2} mm, {data.pairCount} pairs). Press R to calibrate again.");
            return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
        {
            Debug.LogWarning("Alignment: could not read " + FilePath + ": " + e.Message);
            return false;
        }
    }
}

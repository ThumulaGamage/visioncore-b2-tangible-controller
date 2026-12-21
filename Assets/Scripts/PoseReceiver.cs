// PoseReceiver.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Receives the box pose from the Python tracker over UDP and moves a Unity object.
// Message format (one line per frame):  valid,x,y,z,qx,qy,qz,qw
//   valid = 1 (tracked) or 0 (lost); position in metres; rotation as a quaternion,
//   all in OpenCV camera coordinates (x right, y down, z forward).
using System;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class PoseReceiver : MonoBehaviour
{
    [Tooltip("UDP port the Python tracker sends to")]
    public int port = 5065;

    [Tooltip("The object to move (e.g. TrackedBox). Make it a child of the WebcamFrame object.")]
    public Transform target;

    [Tooltip("Hide the object at once when tracking is lost. Turn off when HeldObjects fades it instead.")]
    public bool hideWhenLost = true;

    [Header("Smooth motion between camera frames")]
    [Tooltip("Longest time (s) to continue the last movement while waiting for the next pose. 0 = off.")]
    [Range(0f, 0.1f)] public float maxPrediction = 0.04f;
    [Tooltip("Time constant (s) of the smoothing towards the predicted pose. Higher = smoother but later. 0 = off.")]
    [Range(0f, 0.1f)] public float smoothTime = 0.015f;

    const float JumpDistance = 0.25f;                 // metres between two poses: jump there instead of sliding
    const float MaxPoseGap = 0.15f;                   // seconds between two poses: too long to predict from
    Vector3 lastPosition, stepPosition;               // newest pose, and its change since the pose before
    Quaternion lastRotation = Quaternion.identity, previousRotation = Quaternion.identity;
    double lastArrival;                               // seconds, stamped by the receive thread
    float poseInterval;                               // seconds between the last two poses, 0 = cannot predict
    bool hasPose;

    const float MaxPoseAge = 0.5f;                    // seconds without a message before tracking counts as lost
    bool lastValid;
    float lastPoseTime;
    int receivedCount;                                // messages since the last rate update (receive thread)
    float rateStart;

    /// <summary>True while the tracker reports a valid pose and is still sending.</summary>
    public bool IsTracking => lastValid && Time.unscaledTime - lastPoseTime < MaxPoseAge;

    /// <summary>True once any message has arrived from the tracker.</summary>
    public bool HasReceivedPose { get; private set; }

    /// <summary>Messages received in the last second.</summary>
    public int PosesPerSecond { get; private set; }

    UdpClient client;
    Thread thread;
    volatile bool running;
    readonly object lockObj = new object();
    string latest;
    double latestArrival;

    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    void Start()
    {
        if (target == null) { Debug.LogError("PoseReceiver: drag the object to move into 'Target'."); enabled = false; return; }
        client = new UdpClient(port);
        running = true;
        thread = new Thread(ReceiveLoop) { IsBackground = true };
        thread.Start();
        Debug.Log("PoseReceiver listening on UDP port " + port);
    }

    // Runs on a background thread so Unity never waits for the network.
    void ReceiveLoop()
    {
        var from = new IPEndPoint(IPAddress.Any, 0);
        while (running)
        {
            try
            {
                byte[] data = client.Receive(ref from);
                string text = Encoding.ASCII.GetString(data);
                lock (lockObj) { latest = text; latestArrival = Now; }
                Interlocked.Increment(ref receivedCount);
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { break; }
        }
    }

    void Update()
    {
        float elapsed = Time.unscaledTime - rateStart;
        if (elapsed >= 1f)
        {
            PosesPerSecond = Mathf.RoundToInt(Interlocked.Exchange(ref receivedCount, 0) / elapsed);
            rateStart = Time.unscaledTime;
        }

        string msg;
        double arrival;
        lock (lockObj) { msg = latest; latest = null; arrival = latestArrival; }
        if (msg != null) ReadPose(msg, arrival);
        MoveTarget();
    }

    void ReadPose(string msg, double arrival)
    {
        string[] p = msg.Trim().Split(',');
        if (p.Length < 8) return;
        var c = CultureInfo.InvariantCulture;
        bool valid = p[0].Trim() == "1";
        lastValid = valid;
        lastPoseTime = Time.unscaledTime;
        HasReceivedPose = true;
        if (hideWhenLost) SetVisible(valid);
        if (!valid) { hasPose = false; return; }

        float x = float.Parse(p[1], c), y = float.Parse(p[2], c), z = float.Parse(p[3], c);
        float qx = float.Parse(p[4], c), qy = float.Parse(p[5], c), qz = float.Parse(p[6], c), qw = float.Parse(p[7], c);

        // OpenCV (y down) -> Unity (y up): mirror the y axis.
        // For the rotation, mirroring y negates the quaternion's x and z parts.
        var position = new Vector3(x, -y, z);
        var rotation = new Quaternion(-qx, qy, -qz, qw);

        float interval = (float)(arrival - lastArrival);
        bool continues = hasPose && Vector3.Distance(position, lastPosition) < JumpDistance;
        poseInterval = continues && interval > 0.005f && interval < MaxPoseGap ? interval : 0f;
        stepPosition = position - lastPosition;
        previousRotation = lastRotation;
        lastPosition = position;
        lastRotation = rotation;
        lastArrival = arrival;
        if (!continues) target.SetLocalPositionAndRotation(position, rotation);   // first pose, or a jump
        hasPose = true;
    }

    // The camera gives about 30 poses a second but the headset draws 80-90 frames. Between poses, carry on
    // the last movement for a short time, so the object glides instead of stepping.
    void MoveTarget()
    {
        if (!hasPose) return;
        Vector3 position = lastPosition;
        Quaternion rotation = lastRotation;
        if (poseInterval > 0f && maxPrediction > 0f)
        {
            float ahead = Mathf.Clamp((float)(Now - lastArrival), 0f, maxPrediction) / poseInterval;
            position += stepPosition * ahead;
            rotation = Quaternion.SlerpUnclamped(previousRotation, lastRotation, 1f + ahead);
        }
        float blend = smoothTime > 0f ? 1f - Mathf.Exp(-Time.unscaledDeltaTime / smoothTime) : 1f;
        target.SetLocalPositionAndRotation(Vector3.Lerp(target.localPosition, position, blend),
                                           Quaternion.Slerp(target.localRotation, rotation, blend));
    }

    void SetVisible(bool visible)
    {
        foreach (var r in target.GetComponentsInChildren<Renderer>()) if (r.transform != target) r.enabled = visible;
    }

    void OnDestroy()
    {
        running = false;
        client?.Close();
    }
}

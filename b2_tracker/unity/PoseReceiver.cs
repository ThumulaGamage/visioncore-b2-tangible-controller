// PoseReceiver.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Receives the box pose from the Python tracker over UDP and moves a Unity object.
// Message format (one line per frame):  valid,x,y,z,qx,qy,qz,qw,age,vx,vy,vz,wx,wy,wz
//   valid = 1 (tracked) or 0 (lost); position in metres; rotation as a quaternion,
//   all in OpenCV camera coordinates (x right, y down, z forward).
//   age = seconds between taking the picture and sending; v = velocity (m/s); w = turning speed (rotation vector, rad/s).
//   Without the last seven values the object still follows, but nothing is predicted.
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

    [Header("Less lag: continue the movement to where the box is now")]
    [Tooltip("Longest time (s) to predict ahead. 0 = off.")]
    [Range(0f, 0.15f)] public float longestPrediction = 0.07f;
    [Tooltip("Part of the delay (s) that is not predicted. Lower = less lag, but the object shoots further past when the hand stops suddenly.")]
    [Range(0f, 0.1f)] public float acceptedDelay = 0.03f;
    [Tooltip("Time constant (s) of the smoothing towards the predicted pose. Higher = smoother but later. 0 = off.")]
    [Range(0f, 0.1f)] public float smoothing = 0.008f;

    const float JumpDistance = 0.25f;                 // metres between two poses: jump there instead of sliding
    Vector3 lastPosition, velocity, turning;          // newest pose, metres per second, radians per second
    Quaternion lastRotation = Quaternion.identity;
    double pictureTime;                               // when the camera took the picture of the newest pose, seconds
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

        // The same mirror for the velocity and, like the rotation, for the turning speed.
        velocity = turning = Vector3.zero;
        pictureTime = arrival;
        if (p.Length >= 15)
        {
            pictureTime = arrival - float.Parse(p[8], c);
            velocity = new Vector3(float.Parse(p[9], c), -float.Parse(p[10], c), float.Parse(p[11], c));
            turning = new Vector3(-float.Parse(p[12], c), float.Parse(p[13], c), -float.Parse(p[14], c));
        }

        bool continues = hasPose && Vector3.Distance(position, lastPosition) < JumpDistance;
        lastPosition = position;
        lastRotation = rotation;
        if (!continues) target.SetLocalPositionAndRotation(position, rotation);   // first pose, or a jump
        hasPose = true;
    }

    // A pose is already old when it arrives: exposure, transfer and marker detection take about 60 ms, and the
    // next one comes only after 33 ms. So continue the movement from the time of the picture to now. This also
    // makes the object glide between camera frames, because the headset draws 80 frames a second.
    void MoveTarget()
    {
        if (!hasPose) return;
        float ahead = Mathf.Clamp((float)(Now - pictureTime) - acceptedDelay, 0f, longestPrediction);
        Vector3 position = lastPosition + velocity * ahead;
        Quaternion rotation = Quaternion.AngleAxis(turning.magnitude * Mathf.Rad2Deg * ahead, turning) * lastRotation;
        float blend = smoothing > 0f ? 1f - Mathf.Exp(-Time.unscaledDeltaTime / smoothing) : 1f;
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

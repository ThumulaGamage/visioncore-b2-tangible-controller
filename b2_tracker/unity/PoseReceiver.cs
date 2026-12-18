// PoseReceiver.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Receives the box pose from the Python tracker over UDP and moves a Unity object.
// Message format (one line per frame):  valid,x,y,z,qx,qy,qz,qw
//   valid = 1 (tracked) or 0 (lost); position in metres; rotation as a quaternion,
//   all in OpenCV camera coordinates (x right, y down, z forward).
using System;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

public class PoseReceiver : MonoBehaviour
{
    [Tooltip("UDP port the Python tracker sends to")]
    public int port = 5065;

    [Tooltip("The object to move (e.g. TrackedBox). Make it a child of the WebcamFrame object.")]
    public Transform target;

    [Tooltip("Hide the object at once when tracking is lost. Turn off when HeldObjects fades it instead.")]
    public bool hideWhenLost = true;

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
                lock (lockObj) latest = Encoding.ASCII.GetString(data);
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
        lock (lockObj) { msg = latest; latest = null; }
        if (msg == null) return;                      // no new pose this frame

        string[] p = msg.Trim().Split(',');
        if (p.Length < 8) return;
        var c = CultureInfo.InvariantCulture;
        bool valid = p[0].Trim() == "1";
        lastValid = valid;
        lastPoseTime = Time.unscaledTime;
        HasReceivedPose = true;
        if (hideWhenLost) SetVisible(valid);
        if (!valid) return;

        float x = float.Parse(p[1], c), y = float.Parse(p[2], c), z = float.Parse(p[3], c);
        float qx = float.Parse(p[4], c), qy = float.Parse(p[5], c), qz = float.Parse(p[6], c), qw = float.Parse(p[7], c);

        // OpenCV (y down) -> Unity (y up): mirror the y axis.
        // For the rotation, mirroring y negates the quaternion's x and z parts.
        target.localPosition = new Vector3(x, -y, z);
        target.localRotation = new Quaternion(-qx, qy, -qz, qw);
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

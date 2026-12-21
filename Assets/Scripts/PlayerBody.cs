// PlayerBody.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// The player's own body: look down to see it, and it throws a full human shadow. Created by GripHand.
//
// Only the headset is tracked. Everything else is worked out from it: the neck from the head, the chest turns after
// the head when it looks far enough to one side, and the feet stay on the ground and take a step when needed.
// The head is drawn only as a shadow, because the player looks out of it.
using System.Collections.Generic;
using UnityEngine;

public class PlayerBody : MonoBehaviour
{
    [Tooltip("Height of the eyes when standing, metres. Raised by itself for a taller player.")] public float eyeHeight = 1.62f;
    [Tooltip("The head can turn this far before the chest follows, degrees")] public float freeHeadTurn = 35f;

    // Sizes of the model, metres
    static readonly Vector3 NeckFromEyes = new Vector3(0f, -0.12f, -0.09f);
    static readonly Vector3 ShoulderFromNeck = new Vector3(0.18f, -0.115f, -0.005f);
    const float ModelNeck = 1.5f, HipBelowNeck = 0.6f, Thigh = 0.42f, Shin = 0.40f, Ankle = 0.08f, HipSide = 0.092f;

    /// <summary>Turn of the chest about the vertical axis.</summary>
    public Quaternion Facing => Quaternion.Euler(0f, yaw, 0f);
    public Vector3 Neck { get; private set; }

    readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
    readonly List<Object> owned = new List<Object>();
    readonly Vector3[] foot = new Vector3[2], footFrom = new Vector3[2];
    readonly float[] footYaw = new float[2], footYawFrom = new float[2], step = { 1f, 1f };
    float yaw, tall = 1f;
    bool started;

    /// <summary>Shoulder joint. side: -1 = left, 1 = right.</summary>
    public Vector3 Shoulder(float side) => Neck + Facing * new Vector3(ShoulderFromNeck.x * side, ShoulderFromNeck.y, ShoulderFromNeck.z);

    void Awake()
    {
        SkinnedPieces body = SkinnedPieces.Load("Body");
        if (body == null) { enabled = false; return; }
        var rest = new Dictionary<string, Vector3>
        {
            { "Chest", new Vector3(0f, ModelNeck, 0f) }, { "Hips", new Vector3(0f, ModelNeck - HipBelowNeck, 0f) }, { "Head", new Vector3(0f, ModelNeck, 0f) },
        };
        for (int s = -1; s <= 1; s += 2)
        {
            string side = s < 0 ? "Left" : "Right";
            rest[side + "Thigh"] = new Vector3(HipSide * s, Ankle + Shin + Thigh, 0f);
            rest[side + "Shin"] = new Vector3(HipSide * s, Ankle + Shin, 0f);
            rest[side + "Foot"] = new Vector3(HipSide * s, Ankle, 0f);
        }
        var list = new Transform[body.BoneNames.Length];
        var bind = new Matrix4x4[list.Length];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = new GameObject(body.BoneNames[i]).transform;
            list[i].SetParent(transform, false);
            bones[body.BoneNames[i]] = list[i];
            bind[i] = Matrix4x4.Translate(-rest[body.BoneNames[i]]);
        }

        Material tunic = SkinnedPieces.NewMaterial(Color.white, 0f, 0.12f, "Cloth"), leather = SkinnedPieces.NewMaterial(Color.white, 0f, 0.4f, "Leather");
        Material trousers = SkinnedPieces.NewMaterial(new Color(0.17f, 0.14f, 0.12f), 0f, 0.1f);
        owned.AddRange(new Object[] { tunic, leather, trousers });
        foreach (Renderer r in body.Build(transform, list, bind, n => n == "Tunic" ? tunic : n == "Trousers" ? trousers : leather, false, owned))
            if (r.name == "Head") r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
    }

    void OnDestroy()
    {
        foreach (Object o in owned) if (o != null) Destroy(o);
    }

    /// <summary>Called by GripHand before it moves the arms, so that the shoulders are up to date.</summary>
    public void Follow()
    {
        Camera cam = Camera.main;
        if (cam == null || !enabled) return;
        Transform eyes = cam.transform;
        Vector3 ahead = Vector3.ProjectOnPlane(eyes.forward - eyes.up * eyes.forward.y, Vector3.up);     // also correct when looking up or down
        float headYaw = ahead.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(ahead).eulerAngles.y : yaw;
        float turn = Mathf.DeltaAngle(yaw, headYaw), dt = Time.unscaledDeltaTime;
        if (!started || Mathf.Abs(turn) > 110f) yaw = headYaw;
        else
        {
            float beyond = Mathf.Sign(turn) * Mathf.Max(0f, Mathf.Abs(turn) - freeHeadTurn);
            yaw += beyond * (1f - Mathf.Exp(-10f * dt)) + (turn - beyond) * (1f - Mathf.Exp(-0.35f * dt));
        }
        Neck = eyes.position + eyes.rotation * NeckFromEyes;
        tall = Mathf.Clamp(Mathf.Max(tall, (eyes.position.y - 0.02f) / eyeHeight), 1f, 1.2f);

        // Hips: under the neck, a little back when the player bends or sits, never below the ground
        float legs = (Thigh + Shin) * tall + Ankle;
        Vector3 hips = Neck - Vector3.up * (HipBelowNeck * tall);
        float crouch = Mathf.InverseLerp(legs, 0.45f, hips.y);
        hips -= Facing * Vector3.forward * (0.12f * crouch);
        hips.y = Mathf.Clamp(hips.y, 0.25f, legs);
        Quaternion spine = Quaternion.FromToRotation(Vector3.up, Neck - hips) * Facing;
        Set("Chest", Neck, spine, new Vector3(1f, tall, 1f));
        Set("Hips", hips, spine, new Vector3(1f, tall, 1f));
        Set("Head", Neck, eyes.rotation, Vector3.one);

        for (int i = 0; i < 2; i++) Leg(i, hips, crouch, dt);
        started = true;
    }

    void Leg(int i, Vector3 hips, float crouch, float dt)
    {
        float side = i == 0 ? -1f : 1f;
        string name = i == 0 ? "Left" : "Right";
        Vector3 wanted = new Vector3(hips.x, 0f, hips.z) + Facing * new Vector3(0.12f * side, 0f, 0.03f + 0.32f * crouch);
        float wantedYaw = yaw + 9f * side;
        float off = Vector3.Distance(wanted, foot[i]);
        if (!started || off > 1f) { foot[i] = footFrom[i] = wanted; footYaw[i] = footYawFrom[i] = wantedYaw; step[i] = 1f; }
        else if (step[i] >= 1f && step[1 - i] >= 1f && (off > 0.14f || Mathf.Abs(Mathf.DeltaAngle(footYaw[i], wantedYaw)) > 28f))
        {
            step[i] = 0f;
            footFrom[i] = foot[i];
            footYawFrom[i] = footYaw[i];
        }
        float lift = 0f;
        if (step[i] < 1f)                                         // one foot at a time
        {
            step[i] = Mathf.Min(1f, step[i] + dt / 0.28f);
            float e = Mathf.SmoothStep(0f, 1f, step[i]);
            foot[i] = Vector3.Lerp(footFrom[i], wanted, e);
            footYaw[i] = Mathf.LerpAngle(footYawFrom[i], wantedYaw, e);
            lift = 0.07f * Mathf.Sin(Mathf.PI * step[i]);
        }

        Quaternion footTurn = Quaternion.Euler(lift * 200f, footYaw[i], 0f);
        Vector3 ankle = foot[i] + Vector3.up * (Ankle + lift), hip = hips + Facing * new Vector3(HipSide * side, 0f, 0f);
        float a = Thigh * tall, b = Shin * tall;
        Vector3 knee = Bend(hip, ankle, ref a, ref b, Facing * new Vector3(0.12f * side, 0.1f, 1f));
        Set(name + "Thigh", hip, Along(knee - hip), new Vector3(1f, a / Thigh, 1f));
        Set(name + "Shin", knee, Along(ankle - knee), new Vector3(1f, b / Shin, 1f));
        Set(name + "Foot", ankle, footTurn, Vector3.one);
    }

    // The bone's -Y axis points along the limb, and its front stays in front.
    Quaternion Along(Vector3 limb) => Quaternion.FromToRotation(Vector3.down, limb) * Facing;

    void Set(string bone, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        Transform t = bones[bone];
        t.SetPositionAndRotation(position, rotation);
        t.localScale = scale;
    }

    /// <summary>Middle joint of a limb with two parts of length a and b between "from" and "to", bent towards "pole".
    /// If the target is out of reach, both parts are made longer.</summary>
    public static Vector3 Bend(Vector3 from, Vector3 to, ref float a, ref float b, Vector3 pole)
    {
        Vector3 line = to - from;
        float d = Mathf.Max(line.magnitude, 1e-4f), reach = (a + b) * 0.998f;
        if (d > reach) { a *= d / reach; b *= d / reach; }
        float used = Mathf.Max(d, Mathf.Abs(a - b) + 0.02f);
        float cos = Mathf.Clamp((a * a + used * used - b * b) / (2f * a * used), -1f, 1f);
        line /= d;
        Vector3 side = Vector3.ProjectOnPlane(pole, line).normalized;
        return from + line * (a * cos) + side * (a * Mathf.Sqrt(1f - cos * cos));
    }
}

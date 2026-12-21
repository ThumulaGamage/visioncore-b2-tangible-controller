// GripHand.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// The player's two arms, from the fingers to the shoulder. One of them holds the virtual object; the other hangs at
// the side. Added next to HeldObjects automatically (see KingdomScene). The body and its shadow are in PlayerBody.
//
// The camera tracks the BOX, not the arm, so the arm is worked out:
//   box moving, or moved in the last few seconds  -> it is being held: a hand reaches out and closes around the object
//   box completely still, or lost                 -> it was set down: the hand lets go and returns to the side
//   box carried over to the other side            -> the other hand takes it.   L, or Y on the left controller: change hands
//
// HOW THE ARM IS PLACED. The shoulder is known (from the headset) and so is the handle. Two things are free: how far
// the hand is turned around the handle, and where the elbow swings to. Every frame many combinations are compared, and
// the one that strains the wrist, the forearm and the elbow least is used (see Strain). So the arm always starts at the
// shoulder and only bends as a human arm can. It is a likely arm, not a measured one.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(HeldObjects))]
public class GripHand : MonoBehaviour
{
    [Tooltip("Which hand holds the object")] public bool leftHand;
    [Tooltip("Change hands by itself when the object is carried to the other side of the body")] public bool changeHands = true;
    [Tooltip("Keep holding even when the box lies still")] public bool alwaysShow;

    [Tooltip("White = the skin colour of the picture. Darker or warmer colours change the skin tone.")]
    public Color skinTint = Color.white;

    [Header("When does the box count as set down?")]
    [Tooltip("Seconds without movement")] public float stillTime = 3f;
    [Tooltip("Movement smaller than this is camera noise, millimetres")] public float stillMm = 2.5f;
    [Tooltip("Rotation smaller than this is camera noise, degrees")] public float stillDegrees = 1f;

    /// <summary>True while the box is judged to be in the user's hand.</summary>
    public bool IsHolding { get; private set; } = true;

    // One way of holding, for the right hand, in grip axes. The left hand uses the mirror image.
    struct Pose
    {
        public Vector3 fingers, back;                 // where the fingers point, and where the back of the hand faces
        public Vector3 anchorInHand, anchorOnObject;  // these two points are brought together
        public Vector3 curl;                          // extra bend of the three joints of each finger, degrees
        public Vector3 thumb;                         // the same for the thumb
    }

    // Holding a handle. These numbers were worked out so that every part of every finger, and the palm, touches a
    // round handle of 33 mm, and the thumb closes over the first two fingers.
    static readonly Vector3 HandleCentre = new Vector3(0f, -0.04114f, 0.08857f), HandleUp = new Vector3(-0.9769f, 0f, 0.2138f);     // wrist axes
    static readonly Vector3[] HandleCurl =
    {
        new Vector3(31.4f, 0f, 0f), new Vector3(49.5f, 0f, 0f), new Vector3(39.3f, 0f, 0f),
        new Vector3(38.3f, 0f, 0f), new Vector3(38.9f, 0f, 0f), new Vector3(51.4f, 0f, 0f),
        new Vector3(46.7f, 0f, 0f), new Vector3(27.5f, 0f, 0f), new Vector3(40.8f, 0f, 0f),
        new Vector3(21.9f, 0f, 0f), new Vector3(28.9f, 0f, 0f), new Vector3(11.8f, 0f, 0f),
        new Vector3(28.5f, -36.3f, 27.7f), new Vector3(-10.2f, 0f, 0f), new Vector3(16.7f, 0f, 0f),
    };
    static readonly Pose Board = new Pose
    {
        fingers = Vector3.left, back = Vector3.forward,
        anchorInHand = new Vector3(0f, -0.026f, 0.01f), anchorOnObject = new Vector3(0.105f, 0.03f, 0.004f),
        curl = new Vector3(-16f, -22f, -4f), thumb = new Vector3(10f, 12f, 8f),
    };

    static readonly string[] Fingers = { "Index", "Middle", "Ring", "Little" };
    static readonly string[] Joints = { "Proximal", "Intermediate", "Distal" };
    static readonly string[] ThumbJoints = { "Metacarpal", "Proximal", "Distal" };

    // Lengths used when the arm meshes were made, metres
    const float ForearmLength = 0.262f, UpperArmLength = 0.285f, Reach = ForearmLength + UpperArmLength;

    // The free choices: turn around the handle, thumb towards the other end, and swing of the elbow
    // "tilt": the handle lies a little diagonally in the hand, which spares the wrist.
    struct Fit { public float yaw, swing, tilt, strain; public bool flip; }
    const float LargestTilt = 18f;

    class Arm
    {
        public float side;                                        // -1 = left, 1 = right
        public Transform root, wrist, forearm, upperArm;
        public Vector3 wristPosition;                             // of the wrist in the axes of the model
        public Quaternion wristRotation, handleTurn;
        public readonly Transform[] bones = new Transform[15];    // 4 fingers, then the thumb
        public readonly Quaternion[] rest = new Quaternion[15];
        public Fit fit;
        public bool fitted;
        public float hold;                                        // 0 = at the side, 1 = holding
        public float slide;                                       // how fast the hand turns around the handle, degrees per second
        public Vector3 Mirror(Vector3 a) => new Vector3(a.x * side, a.y, a.z);
    }

    HeldObjects held;
    PlayerBody body;
    Arm[] arms;                                                   // left, right
    readonly List<Object> owned = new List<Object>();
    Material ringMaterial;
    Transform ring;
    Mesh ringMesh;
    InputAction changeButton;
    float ringAge = 10f, otherSince = -1f;
    int chosenSide;                                               // side of the body where the player changed hands, 0 = automatic
    bool flipWanted;
    Vector3 stillPosition;
    Quaternion stillRotation = Quaternion.identity;
    float lastMove;

    void OnEnable()
    {
        changeButton ??= new InputAction("Change hands", InputActionType.Button, "<XRController>{LeftHand}/{SecondaryButton}");
        changeButton.Enable();
    }

    void OnDisable() => changeButton.Disable();

    void Start()
    {
        held = GetComponent<HeldObjects>();
        body = new GameObject("Player body").AddComponent<PlayerBody>();
        Material skin = SkinnedPieces.NewMaterial(skinTint, 0f, 1f, "Skin"), leather = SkinnedPieces.NewMaterial(Color.white, 0f, 0.42f, "Leather");
        Material metal = SkinnedPieces.NewMaterial(new Color(0.80f, 0.60f, 0.30f), 0.95f, 0.6f), cloth = SkinnedPieces.NewMaterial(Color.white, 0f, 0.12f, "Cloth");
        ringMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        HeldObjects.SetTransparent(ringMaterial, true);
        ringMesh = RingMesh();
        owned.AddRange(new Object[] { skin, leather, metal, cloth, ringMaterial, ringMesh });
        lastMove = Time.unscaledTime;

        SkinnedPieces shape = SkinnedPieces.Load("Arm");
        Material Choose(string piece) => piece == "Skin" ? skin : piece == "Leather" ? leather : piece == "Metal" ? metal : cloth;
        arms = new[] { shape == null ? null : NewArm(shape, -1f, Choose), shape == null ? null : NewArm(shape, 1f, Choose) };
        if (arms[0] == null || arms[1] == null) enabled = false;
    }

    void OnDestroy()
    {
        changeButton?.Dispose();
        if (arms != null) foreach (Arm a in arms) if (a != null && a.root != null) Destroy(a.root.gameObject);
        if (body != null) Destroy(body.gameObject);
        if (ring != null) Destroy(ring.gameObject);
        foreach (Object o in owned) if (o != null) Destroy(o);
    }

    Arm NewArm(SkinnedPieces shape, float side, System.Func<string, Material> material)
    {
        string name = side < 0f ? "Left" : "Right", prefix = side < 0f ? "L_" : "R_";
        var model = Resources.Load<GameObject>("Hands/" + name + "Hand");         // only its finger bones are used
        if (model == null) { Debug.LogError("GripHand: Assets/Resources/Hands/" + name + "Hand.fbx is missing."); return null; }
        var arm = new Arm { side = side, root = Instantiate(model).transform };
        arm.root.name = name + " arm";
        foreach (var old in arm.root.GetComponentsInChildren<SkinnedMeshRenderer>()) { old.enabled = false; Destroy(old.gameObject); }
        for (int i = 0; i < 15; i++)
        {
            string bone = prefix + (i < 12 ? Fingers[i / 3] + Joints[i % 3] : "Thumb" + ThumbJoints[i - 12]);
            arm.bones[i] = FindDeep(arm.root, bone);
            if (arm.bones[i] == null) { Debug.LogError("GripHand: bone " + bone + " not found."); return null; }
            arm.rest[i] = arm.bones[i].localRotation;
        }
        arm.wrist = FindDeep(arm.root, prefix + "Wrist");
        arm.wristPosition = Quaternion.Inverse(arm.root.rotation) * (arm.wrist.position - arm.root.position);
        arm.wristRotation = Quaternion.Inverse(arm.root.rotation) * arm.wrist.rotation;
        Vector3 up = arm.Mirror(HandleUp);
        arm.handleTurn = Quaternion.Inverse(Quaternion.LookRotation(Vector3.ProjectOnPlane(Vector3.forward, up), up));

        arm.forearm = new GameObject("Forearm").transform;
        arm.forearm.SetParent(arm.root, false);
        arm.forearm.SetPositionAndRotation(arm.wrist.position, arm.wrist.rotation);
        arm.upperArm = new GameObject("UpperArm").transform;
        arm.upperArm.SetParent(arm.root, false);
        arm.upperArm.SetPositionAndRotation(arm.wrist.position - arm.wrist.forward * ForearmLength, arm.wrist.rotation);

        var armBones = new Transform[shape.BoneNames.Length];
        var bind = new Matrix4x4[armBones.Length];
        for (int i = 0; i < armBones.Length; i++)
        {
            string bone = shape.BoneNames[i];
            armBones[i] = bone == "Forearm" ? arm.forearm : bone == "UpperArm" ? arm.upperArm : FindDeep(arm.root, prefix + bone);
            if (armBones[i] == null) { Debug.LogError("GripHand: bone " + prefix + bone + " not found."); return null; }
            bind[i] = armBones[i].worldToLocalMatrix * arm.wrist.localToWorldMatrix;
        }
        shape.Build(arm.root, armBones, bind, material, side < 0f, owned);        // stored for the right arm
        return arm;
    }

    static Transform FindDeep(Transform t, string name)
    {
        if (t.name == name) return t;
        foreach (Transform child in t)
        {
            Transform found = FindDeep(child, name);
            if (found != null) return found;
        }
        return null;
    }

    // LateUpdate, so PoseReceiver has already moved the box in this frame.
    void LateUpdate()
    {
        body.Follow();
        if (held.Grip == null) return;
        Keyboard kb = Keyboard.current;
        if ((kb != null && kb.lKey.wasPressedThisFrame) || changeButton.WasPressedThisFrame())
        {
            leftHand = !leftHand;
            chosenSide = BoxSide() < 0f ? -1 : 1;                 // keep this hand until the box crosses the body
            flipWanted = false;
        }

        float distance = Vector3.Distance(held.Grip.position, body.Shoulder(leftHand ? -1f : 1f));
        bool wasHolding = IsHolding;
        IsHolding = JudgeHolding() && held.Alpha > 0.3f && distance < Reach * (wasHolding ? 1.6f : 1.4f);
        if (IsHolding && !wasHolding) ringAge = -0.25f;           // the ring starts when the fingers arrive
        if (IsHolding && changeHands) ConsiderOtherHand();

        foreach (Arm arm in arms) Move(arm, IsHolding && arm == arms[leftHand ? 0 : 1]);
        ApplyRing();
    }

    // How far the box is to the left (-) or right (+) of the middle of the body, metres
    float BoxSide() => (Quaternion.Inverse(body.Facing) * (held.Grip.position - body.Neck)).x;

    // The camera cannot see which hand holds the box. The other hand takes over when the box has been clearly on its
    // side for a moment, and is not harder to hold there.
    void ConsiderOtherHand()
    {
        Arm now = arms[leftHand ? 0 : 1], other = arms[leftHand ? 1 : 0];
        float x = BoxSide();
        if (chosenSide != 0 && x * chosenSide < -0.08f) chosenSide = 0;
        bool there = chosenSide == 0 && x * other.side > 0.10f;
        if (!there) otherSince = -1f;
        else if (otherSince < 0f) otherSince = Time.unscaledTime;
        else if (Time.unscaledTime - otherSince > 0.5f && Best(other).strain < now.fit.strain + 0.5f)
        {
            leftHand = !leftHand;
            otherSince = -1f;
            flipWanted = false;
        }
    }

    bool JudgeHolding()
    {
        if (alwaysShow || held.poseReceiver == null || !held.poseReceiver.HasReceivedPose) return true;
        if (!held.poseReceiver.IsTracking) return IsHolding;      // lost: keep the last answer, the fade hides the hand
        Vector3 p = transform.localPosition;
        Quaternion q = transform.localRotation;
        if (Vector3.Distance(p, stillPosition) * 1000f > stillMm || Quaternion.Angle(q, stillRotation) > stillDegrees)
        {
            stillPosition = p;
            stillRotation = q;
            lastMove = Time.unscaledTime;
        }
        return Time.unscaledTime - lastMove < stillTime;
    }

    // ---------------------------------------------------------------- the most comfortable arm

    // Wrist position and rotation when the hand holds the object
    void HoldingWrist(Arm arm, float yaw, bool flip, float tilt, out Vector3 position, out Quaternion rotation)
    {
        Transform grip = held.Grip;
        if (held.current == HeldObjects.Item.Clipboard)
        {
            Quaternion turn = grip.rotation * Quaternion.LookRotation(arm.Mirror(Board.fingers), arm.Mirror(Board.back));
            Vector3 root = grip.position + grip.rotation * arm.Mirror(Board.anchorOnObject) - turn * arm.Mirror(Board.anchorInHand);
            position = root + turn * arm.wristPosition;
            rotation = turn * arm.wristRotation;
            return;
        }
        Quaternion handle = flip ? grip.rotation * Quaternion.AngleAxis(180f, Vector3.right) : grip.rotation;
        rotation = handle * Quaternion.AngleAxis(yaw, Vector3.up) * arm.handleTurn    // the handle's direction in the hand becomes the object's up
            * Quaternion.AngleAxis(tilt, Vector3.up);
        position = grip.position - rotation * arm.Mirror(HandleCentre);
    }

    // The elbow hangs down, a little outwards and back. "swing" turns it around the line from the shoulder to the wrist.
    Vector3 Pole(Arm arm, Vector3 line, float swing)
    {
        Vector3 natural = Vector3.ProjectOnPlane(body.Facing * new Vector3(0.35f * arm.side, -1f, -0.45f), line).normalized;
        return Quaternion.AngleAxis(swing * arm.side, line) * natural;
    }

    static float Square(float x) => x * x;

    // How uncomfortable an arm position is. About 1 for each joint that is near the end of its comfortable range.
    float Strain(Arm arm, Vector3 shoulder, Vector3 wrist, Quaternion hand, float swing, bool canTilt, out float tilt)
    {
        Vector3 line = (wrist - shoulder).normalized, pole = Pole(arm, line, swing);
        float a = UpperArmLength, b = ForearmLength;
        Vector3 elbow = PlayerBody.Bend(shoulder, wrist, ref a, ref b, pole);
        Vector3 along = (wrist - elbow).normalized;

        Vector3 inHand = Quaternion.Inverse(hand) * along;                                   // straight wrist: (0, 0, 1)
        float bend = Mathf.Atan2(inHand.y, inHand.z) * Mathf.Rad2Deg;
        float sideways = Mathf.Asin(Mathf.Clamp(inHand.x, -1f, 1f)) * Mathf.Rad2Deg;
        tilt = canTilt ? Mathf.Clamp(sideways * 0.6f, -LargestTilt, LargestTilt) : 0f;
        sideways -= tilt;
        // Forearm: with the thumb up and the elbow at the side, the back of the hand faces outwards.
        Vector3 outward = Vector3.Cross(line, pole) * arm.side;
        float twist = Vector3.SignedAngle(Vector3.ProjectOnPlane(outward, along), Vector3.ProjectOnPlane(hand * Vector3.up, along), along);
        Vector3 e = Quaternion.Inverse(body.Facing) * (elbow - body.Neck);
        float inBody = Mathf.Max(0f, 0.17f - e.x * arm.side) * Mathf.InverseLerp(0.22f, 0.08f, e.z);
        return Square(bend / 45f) + Square(sideways / 28f) + Square(twist / 65f) + Square(swing / 60f) + inBody * 12f;
    }

    // Compares many positions, then looks closer around the best one. The present position has a small advantage,
    // so that the hand does not creep around the handle while the arm is comfortable.
    Fit Best(Arm arm)
    {
        Vector3 shoulder = body.Shoulder(arm.side);
        bool board = held.current == HeldObjects.Item.Clipboard;
        var best = new Fit { strain = float.PositiveInfinity };
        void Try(float yaw, bool flip, float swing)
        {
            HoldingWrist(arm, yaw, flip, 0f, out Vector3 wrist, out Quaternion hand);
            float s = Strain(arm, shoulder, wrist, hand, swing, !board, out float tilt);
            if (flip) s += 0.8f;                                  // thumb towards the blade is the normal way
            if (arm.fitted)
            {
                if (flip != arm.fit.flip) s += 0.8f;
                else if (!board) s += 0.7f * Square(Mathf.DeltaAngle(yaw, arm.fit.yaw) / 90f);
                s += 0.25f * Square((swing - arm.fit.swing) / 60f);
            }
            if (s < best.strain) best = new Fit { yaw = yaw, flip = flip, swing = swing, tilt = tilt, strain = s };
        }
        for (int f = 0; f < (board ? 1 : 2); f++)
            for (int y = 0; y < (board ? 1 : 18); y++)
                for (int w = -3; w <= 4; w++) Try(y * 20f, f == 1, w * 22f);
        for (float size = 10f; size > 1f; size *= 0.5f)
        {
            Fit c = best;
            for (int y = board ? 0 : -1; y <= (board ? 0 : 1); y++)
                for (int w = -1; w <= 1; w++) if (y != 0 || w != 0) Try(c.yaw + y * size, c.flip, c.swing + w * size);
        }
        return best;
    }

    // ---------------------------------------------------------------- moving

    void Move(Arm arm, bool wanted)
    {
        float dt = Time.unscaledDeltaTime;
        if (wanted || arm.hold > 0f)
        {
            Fit best = Best(arm);
            if (!arm.fitted || arm.hold <= 0.02f)
            {
                arm.fit = best;
                arm.fitted = true;
                if (wanted) flipWanted = false;
            }
            else
            {
                if (best.flip != arm.fit.flip) flipWanted |= wanted;                          // let go first, then take it the other way round
                else
                {
                    if (wanted) flipWanted = false;
                    float turn = Mathf.DeltaAngle(arm.fit.yaw, best.yaw), move = Mathf.Clamp(turn * (1f - Mathf.Exp(-9f * dt)), -240f * dt, 240f * dt);
                    arm.fit.yaw += move;
                    arm.slide = Mathf.Lerp(arm.slide, Mathf.Abs(move) / Mathf.Max(dt, 1e-4f), 1f - Mathf.Exp(-12f * dt));
                }
                arm.fit.swing = Mathf.Lerp(arm.fit.swing, best.swing, 1f - Mathf.Exp(-9f * dt));
                if (best.flip == arm.fit.flip) arm.fit.tilt = Mathf.Lerp(arm.fit.tilt, best.tilt, 1f - Mathf.Exp(-9f * dt));
                arm.fit.strain = best.strain;
            }
        }
        else { arm.fitted = false; arm.slide = 0f; }
        bool letGo = wanted && flipWanted;
        arm.hold = Mathf.MoveTowards(arm.hold, wanted && !letGo ? 1f : 0f, dt / (letGo ? 0.2f : 0.4f));

        // At the side: relaxed, fingers down, palm towards the leg
        Vector3 shoulder = body.Shoulder(arm.side);
        Quaternion facing = body.Facing;
        Vector3 position = shoulder + facing * new Vector3(0.07f * arm.side, -0.515f, 0.07f);
        Quaternion rotation = Quaternion.LookRotation(facing * new Vector3(-0.05f * arm.side, -1f, 0.22f), facing * new Vector3(arm.side, 0f, 0.25f));
        float swing = 0f;
        float arrive = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.75f, arm.hold));      // first reach out,
        float close = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.6f, 1f, arm.hold));        // then close the fingers
        if (arm.hold > 0f)
        {
            HoldingWrist(arm, arm.fit.yaw, arm.fit.flip, arm.fit.tilt, out Vector3 p, out Quaternion q);
            p += q * new Vector3(0f, 0.07f, -0.05f) * (1f - arrive);                          // comes from the side of the back of the hand
            position = Vector3.Lerp(position, p, arrive) + facing * new Vector3(0.06f * arm.side, 0f, 0.10f) * Mathf.Sin(Mathf.PI * arrive);
            rotation = Quaternion.Slerp(rotation, q, arrive);
            swing = arm.fit.swing * arrive;
        }
        Place(arm, shoulder, position, rotation, swing);

        bool board = held.current == HeldObjects.Item.Clipboard;
        float loosen = board ? 1f : 1f - 0.35f * Mathf.Clamp01((arm.slide - 25f) / 120f);     // the fingers open a little while they slide
        for (int i = 0; i < 15; i++)
        {
            Vector3 bend = board ? new Vector3((i < 12 ? Board.curl : Board.thumb)[i % 3], 0f, 0f) : HandleCurl[i];
            Vector3 relaxed = i < 12 ? new Vector3(2f + i / 3 * 3f, 0f, 0f) : new Vector3(4f, 0f, 0f);
            Vector3 open = Vector3.Lerp(relaxed, new Vector3(-12f, 0f, 0f), Mathf.Sin(Mathf.PI * Mathf.Clamp01(arm.hold)));
            bend = Vector3.Lerp(open, bend, close * loosen);
            arm.bones[i].localRotation = arm.rest[i] * Quaternion.Euler(bend.x, bend.y * arm.side, bend.z * arm.side);
        }
    }

    // Puts the hand at a wrist position, and the elbow between it and the shoulder.
    void Place(Arm arm, Vector3 shoulder, Vector3 position, Quaternion rotation, float swing)
    {
        Quaternion rootRotation = rotation * Quaternion.Inverse(arm.wristRotation);
        arm.root.SetPositionAndRotation(position - rootRotation * arm.wristPosition, rootRotation);

        // Move the shoulder forward a little before the arm has to be made longer.
        Vector3 line = position - shoulder;
        shoulder += line.normalized * Mathf.Clamp(line.magnitude - Reach * 0.98f, 0f, 0.07f);
        float a = UpperArmLength, b = ForearmLength;
        Vector3 elbow = PlayerBody.Bend(shoulder, position, ref a, ref b, Pole(arm, line.normalized, swing));

        // The forearm turns with the hand; the upper arm only follows its bend. The bones point to the hand (+Z).
        Vector3 along = (position - elbow).normalized, upper = (elbow - shoulder).normalized;
        Quaternion forearm = Quaternion.LookRotation(along, rotation * Vector3.up);
        arm.forearm.SetPositionAndRotation(position, forearm);
        arm.forearm.localScale = new Vector3(1f, 1f, b / ForearmLength);
        arm.upperArm.SetPositionAndRotation(elbow, Quaternion.FromToRotation(along, upper) * forearm);
        arm.upperArm.localScale = new Vector3(1f, 1f, a / UpperArmLength);
    }

    void ApplyRing()
    {
        if (ring == null)
        {
            ring = new GameObject("Touch ring", typeof(MeshFilter), typeof(MeshRenderer)).transform;
            ring.GetComponent<MeshFilter>().sharedMesh = ringMesh;
            var r = ring.GetComponent<MeshRenderer>();
            r.sharedMaterial = ringMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        ringAge += Time.unscaledDeltaTime;
        bool on = ringAge >= 0f && ringAge < 0.6f;
        if (ring.gameObject.activeSelf != on) ring.gameObject.SetActive(on);
        if (!on) return;
        float t = ringAge / 0.6f;
        ring.SetPositionAndRotation(held.Grip.position, held.Grip.rotation);
        ring.localScale = Vector3.one * Mathf.Lerp(0.05f, 0.17f, 1f - (1f - t) * (1f - t));
        ringMaterial.SetColor("_BaseColor", new Color(1f, 0.80f, 0.35f, 0.9f * (1f - t) * held.Alpha));
    }

    // Thin ring of radius 1 around the Y axis
    static Mesh RingMesh()
    {
        const int around = 64, tube = 8;
        var v = new Vector3[around * tube];
        var tris = new int[around * tube * 6];
        for (int i = 0; i < around; i++)
            for (int j = 0; j < tube; j++)
            {
                float a = 2f * Mathf.PI * i / around, b = 2f * Mathf.PI * j / tube, r = 1f + 0.035f * Mathf.Cos(b);
                v[i * tube + j] = new Vector3(Mathf.Cos(a) * r, 0.035f * Mathf.Sin(b), Mathf.Sin(a) * r);
                int i2 = (i + 1) % around, j2 = (j + 1) % tube, k = (i * tube + j) * 6;
                tris[k] = i * tube + j; tris[k + 1] = i * tube + j2; tris[k + 2] = i2 * tube + j2;
                tris[k + 3] = i * tube + j; tris[k + 4] = i2 * tube + j2; tris[k + 5] = i2 * tube + j;
            }
        var mesh = new Mesh { name = "Touch ring", vertices = v, triangles = tris };
        mesh.RecalculateBounds();
        return mesh;
    }
}

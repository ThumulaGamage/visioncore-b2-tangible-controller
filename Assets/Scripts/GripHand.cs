// GripHand.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Shows the user's arm, from the fingers to the shoulder, holding the virtual object. Added next to HeldObjects automatically (see KingdomScene).
//
// The camera tracks the BOX, not the fingers, so the hand is worked out from the box:
//   box moving, or moved in the last few seconds  -> it is being held: the hand closes around the object
//   box completely still                          -> it was set down: the hand opens and goes away
//   box lost                                      -> the hand fades out together with the object
// The arm has a wrist and an elbow: the hand is fixed to the object, and the elbow is placed so that the arm
// leads back to the shoulder, which is estimated from the headset. It is a likely arm, not a tracked one.
// The meshes and textures are in Resources/Hands (Arm.bytes, Skin, Leather, Cloth).
// A gold ring marks the moment of touch.   L = change between right and left hand.
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(HeldObjects))]
public class GripHand : MonoBehaviour
{
    public bool leftHand;

    [Tooltip("Keep the hand visible even when the box lies still")]
    public bool alwaysShow;

    [Tooltip("White = the skin colour of the picture. Darker or warmer colours change the skin tone.")]
    public Color skinTint = Color.white;

    [Tooltip("The wrist does not bend further than this, degrees")] public float maxWristBend = 50f;
    [Tooltip("Shoulder of the right arm seen from the eyes: right, up, forward (metres)")]
    public Vector3 shoulderFromEyes = new Vector3(0.19f, -0.25f, -0.06f);

    [Header("When does the box count as set down?")]
    [Tooltip("Seconds without movement")] public float stillTime = 2f;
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
    const float HandleYaw = -44f;                     // the forearm comes from the player's lower right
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

    HeldObjects held;
    Transform hand, ring;
    bool builtLeft;
    readonly Transform[] bones = new Transform[15];               // 4 fingers, then the thumb
    readonly Quaternion[] rest = new Quaternion[15];
    // Lengths used when the arm meshes were made, metres
    const float ForearmLength = 0.262f, UpperArmLength = 0.285f;

    class Piece { public string name; public Vector3[] points, normals; public Vector2[] uv; public BoneWeight[] weights; public int[] triangles; }

    string[] boneNames;
    readonly List<Piece> pieces = new List<Piece>();
    readonly List<Mesh> armMeshes = new List<Mesh>();
    Transform wrist, forearm, upperArm;
    Vector3 wristPosition;                                        // of the model's wrist, in the axes of the model
    Quaternion wristRotation;
    Vector3 elbowInHand;                                          // smoothed direction wrist -> elbow, in hand axes
    Material skin, leather, metal, cloth, ringMaterial;
    Material[] armMaterials;
    Renderer[] handRenderers;
    Mesh ringMesh;
    float grasp, ringAge = 10f;                                   // grasp: 0 = hand away, 1 = holding
    float shownAlpha = -1f;
    Vector3 stillPosition;
    Quaternion stillRotation = Quaternion.identity;
    float lastMove;

    void Start()
    {
        held = GetComponent<HeldObjects>();
        skin = NewMaterial(skinTint, 0f, 1f, "Skin");
        leather = NewMaterial(Color.white, 0f, 0.42f, "Leather");
        metal = NewMaterial(new Color(0.80f, 0.60f, 0.30f), 0.95f, 0.6f);
        cloth = NewMaterial(Color.white, 0f, 0.12f, "Cloth");
        armMaterials = new[] { skin, leather, metal, cloth };     // same order as in Arm.bytes
        ringMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        HeldObjects.SetTransparent(ringMaterial, true);
        ringMesh = RingMesh();
        lastMove = Time.unscaledTime;
    }

    void OnDestroy()
    {
        if (hand != null) Destroy(hand.gameObject);
        if (ring != null) Destroy(ring.gameObject);
        foreach (Object o in new Object[] { skin, leather, metal, cloth, ringMaterial, ringMesh }) if (o != null) Destroy(o);
        foreach (Mesh m in armMeshes) Destroy(m);
    }

    // texture: name of the pictures in Resources/Hands, for example Skin -> Skin_color, Skin_normal and (optional) Skin_gloss
    static Material NewMaterial(Color color, float metallic, float smoothness, string texture = null)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        if (texture == null) return m;
        m.SetTexture("_BaseMap", Resources.Load<Texture2D>("Hands/" + texture + "_color"));
        var bumps = Resources.Load<Texture2D>("Hands/" + texture + "_normal");
        if (bumps != null) { m.SetTexture("_BumpMap", bumps); m.EnableKeyword("_NORMALMAP"); }
        var gloss = Resources.Load<Texture2D>("Hands/" + texture + "_gloss");
        if (gloss != null) { m.SetTexture("_MetallicGlossMap", gloss); m.EnableKeyword("_METALLICSPECGLOSSMAP"); }
        return m;
    }

    // LateUpdate, so PoseReceiver has already moved the box in this frame.
    void LateUpdate()
    {
        if (held.Grip == null) return;
        Keyboard kb = Keyboard.current;
        if (kb != null && kb.lKey.wasPressedThisFrame) leftHand = !leftHand;
        if ((hand == null || builtLeft != leftHand) && !Build()) { enabled = false; return; }

        bool wasHolding = IsHolding;
        IsHolding = JudgeHolding();
        if (IsHolding && !wasHolding) ringAge = -0.25f;           // the ring starts when the fingers arrive
        grasp = Mathf.MoveTowards(grasp, IsHolding ? 1f : 0f, Time.unscaledDeltaTime / 0.45f);
        ApplyPose();
        ApplyRing();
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

    bool Build()
    {
        if (hand != null) Destroy(hand.gameObject);
        string side = leftHand ? "Left" : "Right";
        var model = Resources.Load<GameObject>("Hands/" + side + "Hand");
        if (model == null)
        {
            Debug.LogError("GripHand: Assets/Resources/Hands/" + side + "Hand.fbx is missing.");
            return false;
        }
        hand = Instantiate(model).transform;
        hand.name = side + " hand";
        builtLeft = leftHand;

        string prefix = leftHand ? "L_" : "R_";
        for (int i = 0; i < 15; i++)
        {
            string bone = prefix + (i < 12 ? Fingers[i / 3] + Joints[i % 3] : "Thumb" + ThumbJoints[i - 12]);
            bones[i] = FindDeep(hand, bone);
            if (bones[i] == null) { Debug.LogError("GripHand: bone " + bone + " not found."); return false; }
            rest[i] = bones[i].localRotation;
        }
        wrist = FindDeep(hand, prefix + "Wrist");
        wristPosition = Quaternion.Inverse(hand.rotation) * (wrist.position - hand.position);
        wristRotation = Quaternion.Inverse(hand.rotation) * wrist.rotation;
        if (!ReadArm() || !BuildArm(prefix)) return false;
        shownAlpha = -1f;
        return true;
    }

    // Reads Arm.bytes: the bone names, then for every piece its points, normals, texture coordinates, bone weights and triangles.
    bool ReadArm()
    {
        if (pieces.Count > 0) return true;
        var file = Resources.Load<TextAsset>("Hands/Arm");
        if (file == null) { Debug.LogError("GripHand: Assets/Resources/Hands/Arm.bytes is missing."); return false; }
        using var r = new BinaryReader(new MemoryStream(file.bytes));
        string Name() => System.Text.Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
        boneNames = new string[r.ReadInt32()];
        for (int i = 0; i < boneNames.Length; i++) boneNames[i] = Name();
        int count = r.ReadInt32();
        for (int k = 0; k < count; k++)
        {
            var p = new Piece { name = Name() };
            int n = r.ReadInt32(), corners = r.ReadInt32();
            p.points = new Vector3[n]; p.normals = new Vector3[n]; p.uv = new Vector2[n]; p.weights = new BoneWeight[n]; p.triangles = new int[corners];
            for (int i = 0; i < n; i++) p.points[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.normals[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
            for (int i = 0; i < n; i++) p.weights[i] = new BoneWeight { weight0 = r.ReadSingle(), weight1 = r.ReadSingle(), weight2 = r.ReadSingle(), weight3 = r.ReadSingle() };
            for (int i = 0; i < n; i++)
            {
                p.weights[i].boneIndex0 = r.ReadByte(); p.weights[i].boneIndex1 = r.ReadByte();
                p.weights[i].boneIndex2 = r.ReadByte(); p.weights[i].boneIndex3 = r.ReadByte();
            }
            for (int i = 0; i < corners; i++) p.triangles[i] = r.ReadInt32();
            pieces.Add(p);
        }
        return true;
    }

    // Replaces the simple hand of the model by the detailed arm, on the same finger bones.
    // The pieces are stored for the right arm, in wrist axes; the left arm is the mirror image.
    bool BuildArm(string prefix)
    {
        foreach (var old in hand.GetComponentsInChildren<SkinnedMeshRenderer>()) { old.enabled = false; Destroy(old.gameObject); }
        forearm = new GameObject("Forearm").transform;
        forearm.SetParent(hand, false);
        forearm.SetPositionAndRotation(wrist.position, wrist.rotation);
        upperArm = new GameObject("UpperArm").transform;
        upperArm.SetParent(hand, false);
        upperArm.SetPositionAndRotation(wrist.position - wrist.forward * ForearmLength, wrist.rotation);
        elbowInHand = Vector3.zero;

        var armBones = new Transform[boneNames.Length];
        var bind = new Matrix4x4[boneNames.Length];
        for (int i = 0; i < armBones.Length; i++)
        {
            armBones[i] = boneNames[i] == "Forearm" ? forearm : boneNames[i] == "UpperArm" ? upperArm : FindDeep(hand, prefix + boneNames[i]);
            if (armBones[i] == null) { Debug.LogError("GripHand: bone " + prefix + boneNames[i] + " not found."); return false; }
            bind[i] = armBones[i].worldToLocalMatrix * wrist.localToWorldMatrix;
        }
        foreach (Mesh m in armMeshes) Destroy(m);
        armMeshes.Clear();
        handRenderers = new Renderer[pieces.Count];
        for (int k = 0; k < pieces.Count; k++)
        {
            Piece p = pieces[k];
            Vector3[] points = p.points, normals = p.normals;
            int[] triangles = p.triangles;
            if (leftHand)
            {
                points = System.Array.ConvertAll(points, a => new Vector3(-a.x, a.y, a.z));
                normals = System.Array.ConvertAll(normals, a => new Vector3(-a.x, a.y, a.z));
                triangles = (int[])triangles.Clone();
                System.Array.Reverse(triangles);                  // a mirrored triangle has to be wound the other way
            }
            var mesh = new Mesh { name = p.name, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = points; mesh.normals = normals; mesh.uv = p.uv; mesh.triangles = triangles;
            mesh.boneWeights = p.weights; mesh.bindposes = bind;
            mesh.RecalculateTangents();
            armMeshes.Add(mesh);

            var piece = new GameObject(p.name).AddComponent<SkinnedMeshRenderer>();
            piece.transform.SetParent(hand, false);
            piece.sharedMesh = mesh;
            piece.bones = armBones;
            piece.rootBone = wrist;
            piece.quality = SkinQuality.Bone4;
            piece.updateWhenOffscreen = true;
            piece.sharedMaterial = armMaterials[k];
            handRenderers[k] = piece;
        }
        return true;
    }

    // The hand is already in place. Bend the elbow so that the arm leads back to the shoulder.
    void ApplyArm()
    {
        Camera cam = Camera.main;
        float side = leftHand ? -1f : 1f;
        Vector3 from = wrist.position, straight = -wrist.forward;
        Vector3 elbowDirection = straight, shoulder = from + straight;
        if (cam != null)
        {
            Transform eyes = cam.transform;
            Vector3 ahead = Vector3.ProjectOnPlane(eyes.forward + eyes.up * -eyes.forward.y, Vector3.up);    // still correct when looking down
            Quaternion body = Quaternion.LookRotation(ahead.sqrMagnitude > 1e-6f ? ahead : Vector3.forward);
            shoulder = eyes.position + body * new Vector3(shoulderFromEyes.x * side, shoulderFromEyes.y, shoulderFromEyes.z);

            // Two sides of the triangle wrist - elbow - shoulder are known, and so is the distance: the law of cosines gives the bend.
            Vector3 toShoulder = shoulder - from;
            float d = Mathf.Clamp(toShoulder.magnitude, 0.08f, (ForearmLength + UpperArmLength) * 0.995f);
            float cos = Mathf.Clamp((ForearmLength * ForearmLength + d * d - UpperArmLength * UpperArmLength) / (2f * ForearmLength * d), -1f, 1f);
            Vector3 line = toShoulder.normalized;
            Vector3 pole = Vector3.ProjectOnPlane(body * new Vector3(0.5f * side, -1f, -0.15f), line).normalized;     // elbows hang down and out
            elbowDirection = line * cos + pole * Mathf.Sqrt(1f - cos * cos);
        }
        elbowDirection = Vector3.RotateTowards(straight, elbowDirection, maxWristBend * Mathf.Deg2Rad, 0f);

        Vector3 target = wrist.InverseTransformDirection(elbowDirection);
        elbowInHand = elbowInHand == Vector3.zero ? target : Vector3.Slerp(elbowInHand, target, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
        elbowDirection = wrist.TransformDirection(elbowInHand).normalized;
        forearm.SetPositionAndRotation(from, Quaternion.LookRotation(-elbowDirection, wrist.up));

        Vector3 elbow = from + elbowDirection * ForearmLength;
        Vector3 upper = Vector3.RotateTowards(elbowDirection, (shoulder - elbow).normalized, 115f * Mathf.Deg2Rad, 0f);
        upperArm.SetPositionAndRotation(elbow, Quaternion.FromToRotation(elbowDirection, upper) * forearm.rotation);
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

    void ApplyPose()
    {
        bool board = held.current == HeldObjects.Item.Clipboard;
        float mirror = leftHand ? -1f : 1f;
        Vector3 Mirror(Vector3 a) => new Vector3(a.x * mirror, a.y, a.z);

        float arrive = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.6f, grasp));      // first move in,
        float close = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, grasp));      // then close the fingers

        Vector3 back, fingers, position;
        Quaternion turn;
        if (board)
        {
            back = Mirror(Board.back);
            fingers = Mirror(Board.fingers);
            turn = Quaternion.LookRotation(fingers, back);
            position = Mirror(Board.anchorOnObject) - turn * Mirror(Board.anchorInHand);
        }
        else
        {
            // Turn the wrist so that the handle's direction in the hand becomes the object's up (+Y).
            Vector3 up = Mirror(HandleUp), across = Vector3.ProjectOnPlane(Vector3.forward, up);
            fingers = Quaternion.Euler(0f, HandleYaw * mirror, 0f) * Vector3.forward;
            back = Quaternion.Euler(0f, HandleYaw * mirror, 0f) * Vector3.right * mirror;
            Quaternion wristTurn = Quaternion.LookRotation(fingers, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(across, up));
            turn = wristTurn * Quaternion.Inverse(wristRotation);
            position = -(wristTurn * Mirror(HandleCentre)) - turn * wristPosition;
        }
        position += (back * 0.09f - fingers * 0.05f) * (1f - arrive);
        Transform grip = held.Grip;                   // no parenting: HeldObjects may rebuild its children
        hand.SetPositionAndRotation(grip.position + grip.rotation * position, grip.rotation * turn);

        for (int i = 0; i < 15; i++)
        {
            Vector3 bend = board ? new Vector3((i < 12 ? Board.curl : Board.thumb)[i % 3], 0f, 0f) : HandleCurl[i];
            bend = Vector3.Lerp(new Vector3(-14f, 0f, 0f), bend, close);
            bones[i].localRotation = rest[i] * Quaternion.Euler(bend.x, bend.y * mirror, bend.z * mirror);
        }
        ApplyArm();

        float alpha = held.Alpha * Mathf.InverseLerp(0f, 0.35f, grasp);
        if (Mathf.Approximately(alpha, shownAlpha)) return;
        shownAlpha = alpha;
        foreach (Material m in armMaterials)
        {
            HeldObjects.SetTransparent(m, alpha < 0.999f);
            Color c = m.GetColor("_BaseColor");
            c.a = alpha;
            m.SetColor("_BaseColor", c);
        }
        foreach (Renderer r in handRenderers) r.enabled = alpha > 0.001f;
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

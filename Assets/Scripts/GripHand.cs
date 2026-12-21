// GripHand.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// Shows a gloved hand holding the virtual object. Added next to HeldObjects automatically (see KingdomScene).
//
// The camera tracks the BOX, not the fingers, so the hand is worked out from the box:
//   box moving, or moved in the last few seconds  -> it is being held: the hand closes around the object
//   box completely still                          -> it was set down: the hand opens and goes away
//   box lost                                      -> the hand fades out together with the object
// A gold ring marks the moment of touch.   L = change between right and left hand.
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(HeldObjects))]
public class GripHand : MonoBehaviour
{
    public bool leftHand;

    [Tooltip("Keep the hand visible even when the box lies still")]
    public bool alwaysShow;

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

    static readonly Pose Handle = new Pose
    {
        // The forearm comes from the player's lower right, so the player sees the fingers around the handle.
        fingers = Quaternion.Euler(0f, -58f, 0f) * Quaternion.Euler(-14f, 0f, 0f) * Vector3.forward,
        back = Quaternion.Euler(0f, -58f, 0f) * Vector3.right,
        anchorInHand = new Vector3(0f, -0.041f, 0.018f), anchorOnObject = Vector3.zero,
        curl = new Vector3(42f, 48f, 38f), thumb = new Vector3(8f, 22f, 30f),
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
    Material glove, steel, gold, cloth, ringMaterial;
    Renderer[] handRenderers;
    Mesh cuffMesh, trimMesh, ringMesh;
    float grasp, ringAge = 10f;                                   // grasp: 0 = hand away, 1 = holding
    float shownAlpha = -1f;
    Vector3 stillPosition;
    Quaternion stillRotation = Quaternion.identity;
    float lastMove;

    void Start()
    {
        held = GetComponent<HeldObjects>();
        glove = NewMaterial(new Color(0.34f, 0.19f, 0.10f), 0f, 0.38f);
        steel = NewMaterial(new Color(0.72f, 0.75f, 0.80f), 0.95f, 0.72f);
        gold = NewMaterial(new Color(0.95f, 0.70f, 0.28f), 0.95f, 0.7f);
        cloth = NewMaterial(new Color(0.42f, 0.05f, 0.06f), 0f, 0.15f);
        ringMaterial = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
        HeldObjects.SetTransparent(ringMaterial, true);
        cuffMesh = HeldObjects.FrustumMesh(0.031f, 0.040f, 0.085f, 28);
        trimMesh = HeldObjects.FrustumMesh(0.0345f, 0.0345f, 0.007f, 28);
        ringMesh = RingMesh();
        lastMove = Time.unscaledTime;
    }

    void OnDestroy()
    {
        if (hand != null) Destroy(hand.gameObject);
        if (ring != null) Destroy(ring.gameObject);
        foreach (Object o in new Object[] { glove, steel, gold, cloth, ringMaterial, cuffMesh, trimMesh, ringMesh }) if (o != null) Destroy(o);
    }

    static Material NewMaterial(Color color, float metallic, float smoothness)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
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
        foreach (var skin in hand.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            skin.sharedMaterial = glove;
            skin.updateWhenOffscreen = true;
        }

        // Steel wrist guard with gold edges. It also covers the open end of the hand model.
        Transform wrist = FindDeep(hand, prefix + "Wrist");
        AddPart(wrist, cuffMesh, steel, 0.012f, 1f);
        AddPart(wrist, trimMesh, gold, 0.013f, 1f);
        AddPart(wrist, trimMesh, gold, -0.066f, 1.19f);
        AddPart(wrist, cuffMesh, cloth, -0.069f, 1.2f);           // sleeve
        handRenderers = hand.GetComponentsInChildren<Renderer>();
        shownAlpha = -1f;
        return true;
    }

    static void AddPart(Transform wrist, Mesh mesh, Material mat, float z, float size)
    {
        var go = new GameObject("Wrist guard", typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(wrist, false);
        go.transform.localPosition = new Vector3(0f, -0.004f, z);
        go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);      // the mesh runs along +Y: turn it to -Z
        go.transform.localScale = new Vector3(1.12f * size, 1f, 0.92f * size);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        go.GetComponent<MeshRenderer>().sharedMaterial = mat;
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
        Pose pose = held.current == HeldObjects.Item.Clipboard ? Board : Handle;
        float mirror = leftHand ? -1f : 1f;
        Vector3 Mirror(Vector3 a) => new Vector3(a.x * mirror, a.y, a.z);

        float arrive = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, 0.6f, grasp));      // first move in,
        float close = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, grasp));      // then close the fingers

        Vector3 back = Mirror(pose.back), fingers = Mirror(pose.fingers);
        Quaternion turn = Quaternion.LookRotation(fingers, back);
        Vector3 position = Mirror(pose.anchorOnObject) - turn * Mirror(pose.anchorInHand)
                           + (back * 0.09f - fingers * 0.05f) * (1f - arrive);
        Transform grip = held.Grip;                   // no parenting: HeldObjects may rebuild its children
        hand.SetPositionAndRotation(grip.position + grip.rotation * position, grip.rotation * turn);

        for (int i = 0; i < 15; i++)
        {
            float bend = Mathf.Lerp(-14f, (i < 12 ? pose.curl : pose.thumb)[i % 3], close);
            bones[i].localRotation = rest[i] * Quaternion.Euler(bend, 0f, 0f);
        }

        float alpha = held.Alpha * Mathf.InverseLerp(0f, 0.35f, grasp);
        if (Mathf.Approximately(alpha, shownAlpha)) return;
        shownAlpha = alpha;
        foreach (Material m in new[] { glove, steel, gold, cloth })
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

// HeldObjects.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// The virtual objects held in VR: a sword, a torch and a clipboard. Put this on TrackedBox
// (the object PoseReceiver moves). The objects are built from code, so the project needs no model files.
// They are rebuilt every time the scene opens and are never saved into the scene file.
//
//   1 / 2 / 3       : sword / torch / clipboard        Tab or right controller A : next object
//   G               : show the ghost box (the real box's outline)      H : hide the status panel
//
// When tracking is lost the object fades out over fadeTime and fades back in when it returns,
// instead of popping. All sizes are in metres. The grip is at the centre of the box, and the object
// points along the box's +Y axis (towards marker 0, see orient_model in build_box_model.py); use Grip Offset / Grip Rotation to change that after real testing.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[ExecuteAlways]
[DisallowMultipleComponent]
public class HeldObjects : MonoBehaviour
{
    public enum Item { Sword, Torch, Clipboard }

    [Tooltip("The virtual object shown on the box")]
    public Item current = Item.Sword;

    [Tooltip("Tells whether the box is tracked. Found automatically if empty.")]
    public PoseReceiver poseReceiver;

    [Header("Where the object sits on the box (box axes)")]
    [Tooltip("Metres")] public Vector3 gripOffset = Vector3.zero;
    [Tooltip("Degrees")] public Vector3 gripRotation = Vector3.zero;

    [Header("Fade when tracking is lost")]
    [Tooltip("Seconds to fade out, and to fade back in")]
    public float fadeTime = 0.25f;
    [Tooltip("Show the object before the tracker sends its first pose, so it can be seen in Play mode")]
    public bool showBeforeFirstPose = true;

    [Header("Ghost box")]
    public bool showGhostBox;
    [Tooltip("Real box in millimetres: X = width of marker 3's side, Y = length, Z = depth. Measure your box.")]
    public Vector3 boxSizeMm = new Vector3(102f, 320f, 66f);

    [Header("Status panel (desktop window only, not in the headset)")]
    public bool showStatus = true;

    /// <summary>Where the object is held (its handle runs along this transform's Y axis).</summary>
    public Transform Grip => grip;

    /// <summary>How visible the object is now: 1 = solid, 0 = faded out.</summary>
    public float Alpha => alpha;

    /// <summary>Set by KingdomUI, which shows the status inside the headset instead.</summary>
    [System.NonSerialized] public bool replaceStatusPanel;

    const string RootName = "Held objects (generated)";
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    static readonly int ColorId = Shader.PropertyToID("_Color");
    static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

    class MatInfo
    {
        public Material material;
        public Color color;
        public Color emission;
        public bool hasEmission;
        public bool alwaysTransparent;
        public int transparentNow = -1;               // -1 = not set yet, 0 = opaque, 1 = transparent
    }

    struct Flame { public Transform transform; public Vector3 position, scale; }

    Transform root, grip, flameGroup;
    readonly GameObject[] items = new GameObject[3];
    GameObject ghost;
    Light torchLight;
    const float TorchLightIntensity = 1.5f;
    readonly List<MatInfo> mats = new List<MatInfo>();
    readonly List<Mesh> meshes = new List<Mesh>();
    readonly List<Renderer> renderers = new List<Renderer>();
    readonly List<Flame> flames = new List<Flame>();
    float alpha = 1f, appliedAlpha = -1f;
    InputAction nextButton;
    bool nextWasHeld;

    // ---------------------------------------------------------------- life cycle

    void OnEnable()
    {
        if (Application.isPlaying)
        {
            if (poseReceiver == null) poseReceiver = FindAnyObjectByType<PoseReceiver>();
            nextButton = new InputAction("Next held object", InputActionType.Button, "<XRController>{RightHand}/{PrimaryButton}");
            nextButton.Enable();
        }
        Build();
    }

    void OnDisable()
    {
        nextButton?.Dispose();
        nextButton = null;
        Clear();
    }

    void Update()
    {
        if (root == null) Build();
        ApplyLayout();
        ApplySelection();

        if (Application.isPlaying)
        {
            HandleInput();
            AnimateTorch();
        }

        float target = TargetAlpha();
        alpha = Application.isPlaying && fadeTime > 0f
            ? Mathf.MoveTowards(alpha, target, Time.unscaledDeltaTime / fadeTime)
            : target;
        ApplyAlpha();
    }

    float TargetAlpha()
    {
        if (!Application.isPlaying || poseReceiver == null) return 1f;
        if (!poseReceiver.HasReceivedPose) return showBeforeFirstPose ? 1f : 0f;
        return poseReceiver.IsTracking ? 1f : 0f;
    }

    // ---------------------------------------------------------------- input and status

    void HandleInput()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null)
        {
            if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame) current = Item.Sword;
            if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame) current = Item.Torch;
            if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame) current = Item.Clipboard;
            if (kb.tabKey.wasPressedThisFrame) NextItem();
            if (kb.gKey.wasPressedThisFrame) showGhostBox = !showGhostBox;
            if (kb.hKey.wasPressedThisFrame) showStatus = !showStatus;
        }

        // Compare with the last frame (as AlignmentCalibrator does): XR presses can be missed by WasPressedThisFrame().
        if (nextButton != null)
        {
            bool held = nextButton.IsPressed();
            if (held && !nextWasHeld) NextItem();
            nextWasHeld = held;
        }
    }

    void NextItem() => current = (Item)(((int)current + 1) % items.Length);

    void OnGUI()
    {
        if (!Application.isPlaying || !showStatus || replaceStatusPanel) return;

        string state;
        Color colour;
        if (poseReceiver == null) { state = "no PoseReceiver in the scene"; colour = Color.red; }
        else if (!poseReceiver.HasReceivedPose) { state = $"waiting for the Python tracker (UDP port {poseReceiver.port})"; colour = Color.yellow; }
        else if (poseReceiver.IsTracking) { state = $"TRACKING   {poseReceiver.PosesPerSecond} poses/s"; colour = Color.green; }
        else { state = "LOST - object faded out"; colour = new Color(1f, 0.5f, 0.2f); }

        GUI.Box(new Rect(10, 10, 470, 74), GUIContent.none);
        GUI.contentColor = colour;
        GUI.Label(new Rect(20, 14, 450, 22), "Tracker: " + state);
        GUI.contentColor = Color.white;
        GUI.Label(new Rect(20, 36, 450, 22), $"Object: {current}      1 Sword   2 Torch   3 Clipboard   Tab / A = next");
        GUI.Label(new Rect(20, 58, 450, 22), $"G ghost box: {(showGhostBox ? "on" : "off")}      H hide this panel");
    }

    // ---------------------------------------------------------------- show / hide / fade

    void ApplyLayout()
    {
        // Cancel TrackedBox's scale, so everything below is built in real metres.
        Vector3 s = transform.lossyScale;
        Vector3 inverse = new Vector3(SafeInverse(s.x), SafeInverse(s.y), SafeInverse(s.z));
        if (root.localScale != inverse) root.localScale = inverse;
        if (grip.localPosition != gripOffset) grip.localPosition = gripOffset;
        Quaternion rotation = Quaternion.Euler(gripRotation);
        if (grip.localRotation != rotation) grip.localRotation = rotation;
        Vector3 ghostScale = Vector3.Max(boxSizeMm, Vector3.one) * 0.001f;
        if (ghost.transform.localScale != ghostScale) ghost.transform.localScale = ghostScale;
    }

    static float SafeInverse(float v) => Mathf.Abs(v) < 1e-6f ? 1f : 1f / v;

    void ApplySelection()
    {
        for (int i = 0; i < items.Length; i++)
        {
            bool on = i == (int)current;
            if (items[i].activeSelf != on) items[i].SetActive(on);
        }
        if (ghost.activeSelf != showGhostBox) ghost.SetActive(showGhostBox);
    }

    void ApplyAlpha()
    {
        if (alpha == appliedAlpha) return;
        appliedAlpha = alpha;
        foreach (MatInfo m in mats) SetAlpha(m, alpha);
        bool visible = alpha > 0.001f;                // fully faded: also stop drawing, so no shadow is left
        foreach (Renderer r in renderers) if (r.enabled != visible) r.enabled = visible;
    }

    static void SetAlpha(MatInfo m, float a)
    {
        int transparent = m.alwaysTransparent || a < 0.999f ? 1 : 0;
        if (transparent != m.transparentNow)
        {
            SetTransparent(m.material, transparent == 1);
            m.transparentNow = transparent;
        }
        Color c = m.color;
        c.a *= a;
        m.material.SetColor(BaseColorId, c);
        m.material.SetColor(ColorId, c);
        if (m.hasEmission) m.material.SetColor(EmissionId, m.emission * a);
    }

    // Switches a URP Lit / Unlit material between opaque and alpha-blended, as its inspector would.
    internal static void SetTransparent(Material mat, bool on)
    {
        mat.SetFloat("_Surface", on ? 1f : 0f);
        mat.SetFloat("_Blend", 0f);
        mat.SetFloat("_SrcBlend", on ? (float)BlendMode.SrcAlpha : (float)BlendMode.One);
        mat.SetFloat("_DstBlend", on ? (float)BlendMode.OneMinusSrcAlpha : (float)BlendMode.Zero);
        mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
        mat.SetFloat("_DstBlendAlpha", on ? (float)BlendMode.OneMinusSrcAlpha : (float)BlendMode.Zero);
        mat.SetFloat("_ZWrite", on ? 0f : 1f);
        if (on) mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
        else mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
        mat.SetOverrideTag("RenderType", on ? "Transparent" : "Opaque");
        mat.renderQueue = on ? (int)RenderQueue.Transparent : (int)RenderQueue.Geometry;
    }

    // ---------------------------------------------------------------- torch animation

    void AnimateTorch()
    {
        if (!items[(int)Item.Torch].activeSelf) return;
        float t = Time.time;

        // Flames point up in the world, whichever way the torch is held.
        Quaternion upright = Quaternion.FromToRotation(flameGroup.up, Vector3.up) * flameGroup.rotation;
        flameGroup.rotation = Quaternion.Slerp(flameGroup.rotation, upright, 1f - Mathf.Exp(-12f * Time.deltaTime));

        for (int i = 0; i < flames.Count; i++)
        {
            Flame f = flames[i];
            float n1 = Mathf.PerlinNoise(t * 7f + i * 3.1f, i * 1.7f);
            float n2 = Mathf.PerlinNoise(i * 2.3f, t * 5f + i);
            f.transform.localScale = Vector3.Scale(f.scale, new Vector3(0.9f + 0.2f * n2, 0.8f + 0.4f * n1, 0.9f + 0.2f * n2));
            f.transform.localPosition = f.position + new Vector3((n2 - 0.5f) * 0.008f, (n1 - 0.5f) * 0.012f, (n1 - 0.5f) * 0.004f);
        }
        torchLight.intensity = TorchLightIntensity * (0.7f + 0.6f * Mathf.PerlinNoise(t * 9f, 0.37f)) * alpha;
    }

    // ---------------------------------------------------------------- building

    void Build()
    {
        Clear();
        // Remove copies left over from an earlier session, if any.
        for (int i = transform.childCount - 1; i >= 0; i--)
            if (transform.GetChild(i).name == RootName) DestroySafely(transform.GetChild(i).gameObject);

        root = NewChild(RootName, transform);
        grip = NewChild("Grip", root);
        items[(int)Item.Sword] = BuildSword(NewChild("Sword", grip));
        items[(int)Item.Torch] = BuildTorch(NewChild("Torch", grip));
        items[(int)Item.Clipboard] = BuildClipboard(NewChild("Clipboard", grip));

        Material ghostMat = NewMat("Ghost box", new Color(0.3f, 0.85f, 1f, 0.25f), 0f, 0.5f, alwaysTransparent: true);
        ghost = Part(PrimitiveType.Cube, "Ghost box", root, Vector3.zero, boxSizeMm * 0.001f, ghostMat);
        ghost.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;

        alpha = TargetAlpha();
        appliedAlpha = -1f;
        ApplyLayout();
        ApplySelection();
        ApplyAlpha();
    }

    void Clear()
    {
        if (root != null) DestroySafely(root.gameObject);
        foreach (MatInfo m in mats) DestroySafely(m.material);
        foreach (Mesh m in meshes) DestroySafely(m);
        mats.Clear();
        meshes.Clear();
        renderers.Clear();
        flames.Clear();
        root = grip = flameGroup = null;
        ghost = null;
        torchLight = null;
    }

    static void DestroySafely(Object o)
    {
        if (o == null) return;
        if (Application.isPlaying) Destroy(o);
        else DestroyImmediate(o);
    }

    GameObject BuildSword(Transform t)
    {
        Material steel = NewMat("Blade steel", new Color(0.82f, 0.84f, 0.88f), 1f, 0.88f);
        Material brass = NewMat("Brass", new Color(0.80f, 0.62f, 0.30f), 1f, 0.72f);
        Material leather = NewMat("Leather", new Color(0.24f, 0.13f, 0.07f), 0f, 0.35f);
        Material wire = NewMat("Grip wire", new Color(0.62f, 0.48f, 0.24f), 1f, 0.6f);

        // Grip: 14 cm of leather, centred on the box, with a wire wrap.
        Part(PrimitiveType.Cylinder, "Grip", t, Vector3.zero, new Vector3(0.032f, 0.07f, 0.032f), leather);
        for (int i = 0; i < 6; i++)
            Part(PrimitiveType.Cylinder, "Grip wire", t, new Vector3(0f, -0.055f + i * 0.022f, 0f), new Vector3(0.0345f, 0.002f, 0.0345f), wire);

        // Pommel
        Part(PrimitiveType.Cylinder, "Pommel collar", t, new Vector3(0f, -0.074f, 0f), new Vector3(0.036f, 0.004f, 0.036f), brass);
        Part(PrimitiveType.Sphere, "Pommel", t, new Vector3(0f, -0.095f, 0f), new Vector3(0.046f, 0.04f, 0.046f), brass);
        Part(PrimitiveType.Sphere, "Pommel cap", t, new Vector3(0f, -0.116f, 0f), new Vector3(0.016f, 0.012f, 0.016f), brass);

        // Crossguard: a centre block and two arms that bend slightly towards the blade, with ball ends.
        Part(PrimitiveType.Cube, "Guard centre", t, new Vector3(0f, 0.082f, 0f), new Vector3(0.05f, 0.024f, 0.034f), brass);
        for (int side = -1; side <= 1; side += 2)
        {
            Part(PrimitiveType.Cube, "Quillon", t, new Vector3(side * 0.065f, 0.086f, 0f), new Vector3(0.09f, 0.014f, 0.02f), brass,
                 new Vector3(0f, 0f, side * 10f));
            Part(PrimitiveType.Sphere, "Quillon end", t, new Vector3(side * 0.11f, 0.094f, 0f), Vector3.one * 0.024f, brass);
        }

        // Blade: 75 cm, diamond cross-section, tapering to a point.
        MeshPart("Blade", t, BladeMesh(0.75f, 0.048f, 0.009f), steel, new Vector3(0f, 0.094f, 0f));
        return t.gameObject;
    }

    GameObject BuildTorch(Transform t)
    {
        Material wood = NewMat("Wood", new Color(0.40f, 0.25f, 0.13f), 0f, 0.25f);
        Material iron = NewMat("Iron", new Color(0.22f, 0.22f, 0.24f), 0.9f, 0.45f);
        Material cloth = NewMat("Burnt cloth", new Color(0.12f, 0.09f, 0.07f), 0f, 0.1f);
        Material ember = NewMat("Embers", new Color(0.35f, 0.09f, 0.02f), 0f, 0.2f, emission: new Color(2.5f, 0.6f, 0.1f));
        Material flameOuter = NewMat("Flame outer", new Color(1f, 0.42f, 0.05f, 0.5f), 0f, 0f, unlit: true, alwaysTransparent: true);
        Material flameInner = NewMat("Flame inner", new Color(1f, 0.78f, 0.25f, 0.75f), 0f, 0f, unlit: true, alwaysTransparent: true);
        Material flameCore = NewMat("Flame core", new Color(1f, 0.97f, 0.82f, 0.9f), 0f, 0f, unlit: true, alwaysTransparent: true);

        // Wooden handle, wider at the top: from 14 cm below the box centre to 22 cm above it.
        MeshPart("Handle", t, FrustumMesh(0.015f, 0.022f, 0.36f, 20), wood, new Vector3(0f, -0.14f, 0f));
        Part(PrimitiveType.Cylinder, "Iron band", t, new Vector3(0f, -0.125f, 0f), new Vector3(0.034f, 0.004f, 0.034f), iron);
        Part(PrimitiveType.Cylinder, "Iron band", t, new Vector3(0f, 0.17f, 0f), new Vector3(0.046f, 0.005f, 0.046f), iron);

        // Iron cup, cloth wrap and glowing top.
        MeshPart("Cup", t, FrustumMesh(0.024f, 0.04f, 0.04f, 20), iron, new Vector3(0f, 0.2f, 0f));
        Part(PrimitiveType.Cylinder, "Cloth", t, new Vector3(0f, 0.262f, 0f), new Vector3(0.07f, 0.028f, 0.07f), cloth);
        Part(PrimitiveType.Sphere, "Embers", t, new Vector3(0f, 0.29f, 0f), new Vector3(0.066f, 0.024f, 0.066f), ember);

        // Flames: three soft layers that flicker, plus a flickering orange light.
        flameGroup = NewChild("Flames", t);
        flameGroup.localPosition = new Vector3(0f, 0.29f, 0f);
        AddFlame(Part(PrimitiveType.Sphere, "Flame outer", flameGroup, new Vector3(0f, 0.065f, 0f), new Vector3(0.075f, 0.15f, 0.075f), flameOuter));
        AddFlame(Part(PrimitiveType.Sphere, "Flame inner", flameGroup, new Vector3(0f, 0.045f, 0f), new Vector3(0.05f, 0.1f, 0.05f), flameInner));
        AddFlame(Part(PrimitiveType.Sphere, "Flame core", flameGroup, new Vector3(0f, 0.025f, 0f), new Vector3(0.028f, 0.05f, 0.028f), flameCore));

        Transform lightObject = NewChild("Torch light", flameGroup);
        lightObject.localPosition = new Vector3(0f, 0.06f, 0f);
        torchLight = lightObject.gameObject.AddComponent<Light>();
        torchLight.type = LightType.Point;
        torchLight.color = new Color(1f, 0.6f, 0.25f);
        torchLight.range = 2.5f;
        torchLight.intensity = TorchLightIntensity;
        torchLight.shadows = LightShadows.None;
        return t.gameObject;
    }

    void AddFlame(GameObject go)
    {
        go.GetComponent<Renderer>().shadowCastingMode = ShadowCastingMode.Off;
        flames.Add(new Flame { transform = go.transform, position = go.transform.localPosition, scale = go.transform.localScale });
    }

    GameObject BuildClipboard(Transform t)
    {
        Material board = NewMat("Hardboard", new Color(0.55f, 0.37f, 0.20f), 0f, 0.3f);
        Material paper = NewMat("Paper", new Color(0.96f, 0.96f, 0.93f), 0f, 0.1f);
        Material ink = NewMat("Ink", new Color(0.15f, 0.17f, 0.22f), 0f, 0.2f);
        Material metal = NewMat("Clip metal", new Color(0.76f, 0.77f, 0.80f), 1f, 0.75f);
        Material green = NewMat("Tick", new Color(0.10f, 0.55f, 0.25f), 0f, 0.3f);

        // A4-sized board held by its lower part; the paper side faces -Z.
        const float centreY = 0.12f, top = centreY + 0.16f;
        const float paperZ = -0.0035f, inkZ = -0.0043f;
        Part(PrimitiveType.Cube, "Board", t, new Vector3(0f, centreY, 0f), new Vector3(0.23f, 0.32f, 0.006f), board);
        Part(PrimitiveType.Cube, "Paper", t, new Vector3(0f, centreY - 0.01f, paperZ), new Vector3(0.21f, 0.28f, 0.001f), paper);

        // Metal clip at the top.
        Part(PrimitiveType.Cube, "Clip plate", t, new Vector3(0f, top - 0.022f, -0.006f), new Vector3(0.1f, 0.036f, 0.004f), metal);
        Part(PrimitiveType.Cube, "Clip lever", t, new Vector3(0f, top + 0.002f, -0.01f), new Vector3(0.06f, 0.018f, 0.006f), metal,
             new Vector3(-25f, 0f, 0f));
        for (int side = -1; side <= 1; side += 2)
            Part(PrimitiveType.Sphere, "Rivet", t, new Vector3(side * 0.04f, top - 0.03f, -0.008f), Vector3.one * 0.006f, metal);

        // A checklist: title, then lines with check boxes, the first three ticked.
        Part(PrimitiveType.Cube, "Title", t, new Vector3(-0.03f, top - 0.065f, inkZ), new Vector3(0.12f, 0.008f, 0.0004f), ink);
        for (int i = 0; i < 8; i++)
        {
            float y = top - 0.095f - i * 0.024f;
            Part(PrimitiveType.Cube, "Check box", t, new Vector3(-0.085f, y, inkZ), new Vector3(0.01f, 0.01f, 0.0004f), ink);
            Part(PrimitiveType.Cube, "Check box inside", t, new Vector3(-0.085f, y, inkZ - 0.0003f), new Vector3(0.007f, 0.007f, 0.0004f), paper);
            if (i < 3)
                Part(PrimitiveType.Cube, "Tick", t, new Vector3(-0.084f, y + 0.001f, inkZ - 0.0006f), new Vector3(0.011f, 0.0025f, 0.0004f), green,
                     new Vector3(0f, 0f, 40f));
            float length = 0.08f + 0.07f * Mathf.Repeat(Mathf.Sin(i * 12.9898f) * 43758.5453f, 1f);
            Part(PrimitiveType.Cube, "Line", t, new Vector3(-0.072f + length / 2f, y, inkZ), new Vector3(length, 0.004f, 0.0004f), ink);
        }
        return t.gameObject;
    }

    // ---------------------------------------------------------------- helpers

    Transform NewChild(string name, Transform parent)
    {
        var go = new GameObject(name) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(parent, false);
        return go.transform;
    }

    GameObject Part(PrimitiveType type, string name, Transform parent, Vector3 position, Vector3 scale, Material mat,
                    Vector3 euler = default)
    {
        GameObject go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.hideFlags = HideFlags.DontSave;
        DestroyImmediate(go.GetComponent<Collider>());     // looks only; the real box does the touching
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localRotation = Quaternion.Euler(euler);
        go.transform.localScale = scale;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        renderers.Add(r);
        return go;
    }

    GameObject MeshPart(string name, Transform parent, Mesh mesh, Material mat, Vector3 position)
    {
        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.DontSave };
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        mesh.name = name;
        mesh.hideFlags = HideFlags.DontSave;
        meshes.Add(mesh);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        renderers.Add(r);
        return go;
    }

    Material NewMat(string name, Color color, float metallic, float smoothness, Color? emission = null,
                    bool unlit = false, bool alwaysTransparent = false)
    {
        Shader shader = Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit");
        if (shader == null) shader = Shader.Find("Standard");
        var mat = new Material(shader) { name = name, hideFlags = HideFlags.DontSave };
        mat.SetFloat("_Metallic", metallic);
        mat.SetFloat("_Smoothness", smoothness);
        mat.SetFloat("_Glossiness", smoothness);
        if (emission.HasValue)
        {
            mat.EnableKeyword("_EMISSION");
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }
        var info = new MatInfo
        {
            material = mat, color = color, alwaysTransparent = alwaysTransparent,
            hasEmission = emission.HasValue, emission = emission ?? Color.black,
        };
        SetAlpha(info, 1f);
        mats.Add(info);
        return mat;
    }

    static void AddTriangle(List<Vector3> v, List<int> tris, Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
    {
        // Unity draws the side where (b - a) x (c - a) points; flip the triangle if that is inward.
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0f) (b, c) = (c, b);
        tris.Add(v.Count); v.Add(a);
        tris.Add(v.Count); v.Add(b);
        tris.Add(v.Count); v.Add(c);
    }

    // Blade along +Y from 0 to length, diamond cross-section (edges on +-X, ridge on +-Z).
    // Every face has its own vertices, so it is flat shaded and the ridge line catches the light.
    static Mesh BladeMesh(float length, float width, float thickness)
    {
        float[] ys = { 0f, 0.8f * length };
        float[] halfWidths = { width / 2f, 0.38f * width };
        float[] halfThick = { thickness / 2f, 0.4f * thickness };
        var rings = new Vector3[2][];
        for (int s = 0; s < 2; s++)
            rings[s] = new[]
            {
                new Vector3(halfWidths[s], ys[s], 0f), new Vector3(0f, ys[s], halfThick[s]),
                new Vector3(-halfWidths[s], ys[s], 0f), new Vector3(0f, ys[s], -halfThick[s]),
            };
        Vector3 tip = new Vector3(0f, length, 0f);

        var v = new List<Vector3>();
        var tris = new List<int>();
        for (int k = 0; k < 4; k++)
        {
            int k2 = (k + 1) % 4;
            Vector3 a0 = rings[0][k], a1 = rings[0][k2], b0 = rings[1][k], b1 = rings[1][k2];
            Vector3 centre = (a0 + a1 + b0 + b1) / 4f;
            Vector3 outward = new Vector3(centre.x, 0f, centre.z);
            AddTriangle(v, tris, a0, a1, b1, outward);
            AddTriangle(v, tris, a0, b1, b0, outward);
            Vector3 tipCentre = (b0 + b1 + tip) / 3f;
            AddTriangle(v, tris, b0, b1, tip, new Vector3(tipCentre.x, 0f, tipCentre.z));
        }
        AddTriangle(v, tris, rings[0][0], rings[0][1], rings[0][2], Vector3.down);
        AddTriangle(v, tris, rings[0][0], rings[0][2], rings[0][3], Vector3.down);

        var mesh = new Mesh();
        mesh.SetVertices(v);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    // Round cone section along +Y from 0 to height, radius r0 at the bottom and r1 at the top, with smooth sides.
    internal static Mesh FrustumMesh(float r0, float r1, float height, int segments)
    {
        var v = new List<Vector3>();
        var normals = new List<Vector3>();
        var tris = new List<int>();
        float slope = (r0 - r1) / height;                 // the side normal leans up when the top is wider

        for (int i = 0; i <= segments; i++)
        {
            float angle = 2f * Mathf.PI * i / segments;
            Vector3 dir = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            Vector3 n = (dir + Vector3.up * slope).normalized;
            v.Add(dir * r0); normals.Add(n);
            v.Add(dir * r1 + Vector3.up * height); normals.Add(n);
        }
        for (int i = 0; i < segments; i++)
        {
            int a0 = 2 * i, a1 = 2 * i + 1, b0 = 2 * i + 2, b1 = 2 * i + 3;
            Vector3 outward = v[a0] + v[b0];
            AddIndexed(v, tris, a0, b0, b1, outward);
            AddIndexed(v, tris, a0, b1, a1, outward);
        }

        for (int cap = 0; cap < 2; cap++)                 // bottom and top discs
        {
            float y = cap == 0 ? 0f : height, r = cap == 0 ? r0 : r1;
            Vector3 n = cap == 0 ? Vector3.down : Vector3.up;
            int centre = v.Count;
            v.Add(new Vector3(0f, y, 0f)); normals.Add(n);
            for (int i = 0; i <= segments; i++)
            {
                float angle = 2f * Mathf.PI * i / segments;
                v.Add(new Vector3(Mathf.Cos(angle) * r, y, Mathf.Sin(angle) * r)); normals.Add(n);
            }
            for (int i = 0; i < segments; i++) AddIndexed(v, tris, centre, centre + 1 + i, centre + 2 + i, n);
        }

        var mesh = new Mesh();
        mesh.SetVertices(v);
        mesh.SetNormals(normals);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    static void AddIndexed(List<Vector3> v, List<int> tris, int a, int b, int c, Vector3 outward)
    {
        if (Vector3.Dot(Vector3.Cross(v[b] - v[a], v[c] - v[a]), outward) < 0f) (b, c) = (c, b);
        tris.Add(a); tris.Add(b); tris.Add(c);
    }
}

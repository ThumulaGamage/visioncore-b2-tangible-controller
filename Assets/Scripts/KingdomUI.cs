// KingdomUI.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// A wooden notice board in the courtyard, readable inside the headset: the three objects to choose from,
// whether the box is tracked and held, and how the camera-to-VR alignment is going.
// Created automatically (see KingdomScene). It replaces the plain text panel of HeldObjects.
//   H : hide the board / show it again in front of you
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class KingdomUI : MonoBehaviour
{
    [Tooltip("Metres from the player's head")] public float distance = 1.45f;
    [Tooltip("Degrees to the left (-) or right (+) of straight ahead")] public float angle = -34f;

    const float Width = 1000f, Height = 700f, Scale = 0.00088f;       // canvas units, and metres per unit
    static readonly Color Ink = new Color(0.20f, 0.11f, 0.05f), SoftInk = new Color(0.36f, 0.24f, 0.13f);
    static readonly Color Gold = new Color(0.80f, 0.56f, 0.16f), Crimson = new Color(0.48f, 0.07f, 0.07f);
    static readonly Color Pale = new Color(1f, 0.86f, 0.52f);
    static readonly Color Good = new Color(0.16f, 0.50f, 0.20f), Wait = new Color(0.82f, 0.52f, 0.08f), Bad = new Color(0.72f, 0.14f, 0.10f);

    class Card { public Image frame, face, icon; public TextMeshProUGUI name, key; public RectTransform rect; public float lift; }

    HeldObjects held;
    PoseReceiver receiver;
    GripHand hand;
    AlignmentCalibrator alignment;
    Transform board;
    TMP_FontAsset font;
    readonly Card[] cards = new Card[3];
    readonly Image[] gems = new Image[3];
    readonly TextMeshProUGUI[] lines = new TextMeshProUGUI[3];
    readonly List<Object> owned = new List<Object>();
    Sprite rounded, circle;
    float nextRefresh, placeAt, countFrom;
    int frames, framesPerSecond;
    bool shown;

    void Start()
    {
        held = FindAnyObjectByType<HeldObjects>();
        if (held == null) { enabled = false; return; }
        held.replaceStatusPanel = true;
        receiver = held.poseReceiver;
        hand = held.GetComponent<GripHand>();
        alignment = FindAnyObjectByType<AlignmentCalibrator>();

        // A book typeface from Windows; the standard TextMeshPro font if it is not installed.
        font = TMP_FontAsset.CreateFontAsset("Palatino Linotype", "Bold", 90);
        if (font == null) font = TMP_Settings.defaultFontAsset; else owned.Add(font);

        Build();
        board.gameObject.SetActive(false);
        placeAt = Time.unscaledTime + 0.6f;           // give the headset time to report where the head is
    }

    void OnDestroy()
    {
        if (held != null) held.replaceStatusPanel = false;
        foreach (Object o in owned) if (o != null) Destroy(o);
    }

    void Update()
    {
        frames++;
        if (Time.unscaledTime - countFrom >= 1f)
        {
            framesPerSecond = Mathf.RoundToInt(frames / (Time.unscaledTime - countFrom));
            frames = 0;
            countFrom = Time.unscaledTime;
        }
        if (Time.unscaledTime < placeAt) return;
        if (held.showStatus != shown)
        {
            shown = held.showStatus;                  // HeldObjects handles the H key
            if (shown) Place();
            board.gameObject.SetActive(shown);
        }
        if (!shown) return;

        for (int i = 0; i < 3; i++)
        {
            Card c = cards[i];
            c.lift = Mathf.MoveTowards(c.lift, i == (int)held.current ? 1f : 0f, Time.unscaledDeltaTime / 0.18f);
            float s = Mathf.SmoothStep(0f, 1f, c.lift);
            c.rect.localScale = Vector3.one * (1f + 0.07f * s);
            c.frame.color = Color.Lerp(new Color(0.45f, 0.31f, 0.17f, 0.55f), Gold, s);
            c.face.color = Color.Lerp(new Color(0.93f, 0.85f, 0.68f), Crimson, s);
            c.icon.color = Color.Lerp(SoftInk, Pale, s);
            c.name.color = Color.Lerp(Ink, new Color(1f, 0.94f, 0.80f), s);
            c.key.color = Color.Lerp(SoftInk, Pale, s);
        }
        if (Time.unscaledTime >= nextRefresh)
        {
            nextRefresh = Time.unscaledTime + 0.2f;
            RefreshStatus();
        }
    }

    void RefreshStatus()
    {
        bool tracking = receiver != null && receiver.IsTracking;
        if (receiver == null) Line(0, Bad, "No PoseReceiver in the scene");
        else if (!receiver.HasReceivedPose) Line(0, Wait, "Waiting for the tracker");
        else if (tracking) Line(0, Good, $"Box tracked: camera {receiver.PosesPerSecond}, headset {framesPerSecond} per second");
        else Line(0, Bad, "Box lost: show its markers to the camera");

        if (alignment != null && alignment.isActiveAndEnabled && alignment.calibrating) AlignmentAdvice();
        else if (!tracking) Line(1, Wait, "Hand: waiting for the box");
        else if (hand == null || !hand.enabled) Line(1, Wait, "Hand model not found");
        else if (hand.IsHolding) Line(1, Good, $"{held.current} in your {(hand.leftHand ? "left" : "right")} hand");
        else Line(1, Gold, $"{held.current} set down: pick it up");

        if (alignment == null || !alignment.isActiveAndEnabled) Line(2, Wait, "Alignment is off");
        else if (alignment.calibrating && alignment.PairCount == 0) Line(2, Wait, "Align: controller to the box, pull the trigger");
        else if (alignment.calibrating) AlignmentResult();
        else if (LiveGap(out float gapMm))
            Line(2, gapMm <= 20f ? Good : gapMm <= 50f ? Wait : Bad, $"Live gap {gapMm:F0} mm{(gapMm > 50f ? ": R to align again" : "")}{Error()}");
        else Line(2, Good, "Aligned with the camera" + Error());
    }

    string Error() => alignment.RmsErrorMm > 0f ? $", error {alignment.RmsErrorMm:F0} mm" : "";

    // While aligning: what to do before the next trigger pull, and at the end whether the result is good enough.
    void AlignmentAdvice()
    {
        if (alignment.PairCount >= AlignmentCalibrator.GoodPairs && alignment.RmsErrorMm > 0f)
        {
            if (alignment.RmsErrorMm <= AlignmentCalibrator.GoodErrorMm) Line(1, Good, "GOOD: press Enter");
            else if (alignment.RmsErrorMm <= AlignmentCalibrator.UsableErrorMm) Line(1, Wait, "Usable: press Enter, or R to try again");
            else Line(1, Bad, "Error too large: press R and start again");
            return;
        }
        bool ready = alignment.ReadyToRecord(out string advice);
        Line(1, ready ? Good : Wait, advice);
    }

    // While aligning: the error of the newest pair, and with all pairs taken the worst one.
    void AlignmentResult()
    {
        int n = alignment.PairCount;
        if (!alignment.NewestError(out float mm)) { Line(2, Wait, $"Recorded {n} of {AlignmentCalibrator.GoodPairs}, errors from point 4"); return; }
        int number = n;
        string label = "Point ";
        if (n >= AlignmentCalibrator.GoodPairs && alignment.WorstPair(out number, out mm)) label = "Worst: point ";
        string word = mm <= 20f ? "good" : mm <= 30f ? "fair" : "bad";
        Line(2, mm <= 20f ? Good : mm <= 30f ? Wait : Bad, $"{label}{number}: {mm:F0} mm, {word}.  All {n}{Error()}");
    }

    // Live check of the alignment: distance from the right controller to the virtual box. The alignment puts the box
    // position on the controller, so this is near 0 while the controller is held where it was held for the alignment.
    // Only for display. Not shown when the box is lost, or the controller is too far away to be held against it.
    bool LiveGap(out float mm)
    {
        mm = 0f;
        if (receiver == null || !receiver.IsTracking || receiver.target == null || alignment.rightController == null) return false;
        mm = Vector3.Distance(receiver.target.position, alignment.rightController.position) * 1000f;
        return mm < 400f;
    }

    void Line(int i, Color color, string text)
    {
        gems[i].color = color;
        if (lines[i].text != text) lines[i].text = text;
    }

    /// <summary>Puts the board beside the player's view again, if it is shown.</summary>
    public void PlaceAgain() => shown = false;

    // Stand the board beside the player's view, turned towards the player.
    void Place()
    {
        Camera cam = Camera.main;
        Vector3 head = cam != null ? cam.transform.position : new Vector3(0f, 1.6f, 0f);
        float yaw = cam != null ? cam.transform.eulerAngles.y : 0f;
        Quaternion turn = Quaternion.Euler(0f, yaw + angle, 0f);
        Vector3 p = head + turn * Vector3.forward * distance;
        p.y = Mathf.Max(head.y - 0.1f, 0.9f);
        board.SetPositionAndRotation(p, turn);
        foreach (Transform t in board)                // the posts always reach the ground
            if (t.name == "Post")
            {
                float top = Height * Scale / 2f + 0.09f, bottom = -p.y;
                t.localPosition = new Vector3(t.localPosition.x, (top + bottom) / 2f, t.localPosition.z);
                t.localScale = new Vector3(t.localScale.x, top - bottom, t.localScale.z);
            }
    }

    // ---------------------------------------------------------------- building

    void Build()
    {
        board = new GameObject("Notice board").transform;
        board.SetParent(transform, false);
        rounded = RoundedSprite();
        circle = DrawSprite(64, (x, y) => 0.42f - Mathf.Sqrt(x * x + y * y));

        Material wood = Lit(new Color(0.27f, 0.16f, 0.085f), 0f, 0.3f), gold = Lit(new Color(0.95f, 0.70f, 0.28f), 0.95f, 0.65f);
        float w = Width * Scale, h = Height * Scale;
        Part("Back", new Vector3(0f, 0f, 0.022f), new Vector3(w + 0.03f, h + 0.03f, 0.03f), wood);
        for (int s = -1; s <= 1; s += 2)
        {
            Part("Frame", new Vector3(0f, s * (h / 2f + 0.018f), 0.012f), new Vector3(w + 0.09f, 0.045f, 0.055f), wood);
            Part("Frame", new Vector3(s * (w / 2f + 0.018f), 0f, 0.012f), new Vector3(0.045f, h + 0.05f, 0.055f), wood);
            Part("Post", new Vector3(s * (w / 2f - 0.06f), 0f, 0.065f), new Vector3(0.055f, 1f, 0.055f), wood);
            for (int t = -1; t <= 1; t += 2)
                Part("Corner", new Vector3(s * (w / 2f + 0.018f), t * (h / 2f + 0.018f), 0.01f), new Vector3(0.065f, 0.065f, 0.066f), gold);
        }

        var canvasObject = new GameObject("Canvas", typeof(Canvas), typeof(CanvasScaler));
        canvasObject.transform.SetParent(board, false);
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        canvasObject.GetComponent<CanvasScaler>().dynamicPixelsPerUnit = 2f;
        var root = (RectTransform)canvasObject.transform;
        root.sizeDelta = new Vector2(Width, Height);
        root.localScale = Vector3.one * Scale;

        Picture(root, 0f, 0f, Width, Height, PaperSprite(), Color.white);

        // Title
        Picture(root, 0f, 283f, 640f, 84f, rounded, Crimson);
        Picture(root, 0f, 283f, 624f, 68f, rounded, new Color(0.57f, 0.10f, 0.09f));
        Text(root, "THE ROYAL ARMOURY", 0f, 283f, 620f, 70f, 46f, Pale).characterSpacing = 5f;
        Text(root, "Choose what you hold", 0f, 215f, 700f, 40f, 28f, SoftInk);

        // The three objects
        string[] names = { "Sword", "Torch", "Clipboard" };
        Sprite[] icons = { SwordIcon(), TorchIcon(), ClipboardIcon() };
        for (int i = 0; i < 3; i++)
        {
            var c = new Card();
            c.rect = Area(root, "Card " + names[i], (i - 1) * 290f, 58f, 250f, 250f);
            c.frame = Picture(c.rect, 0f, 0f, 250f, 250f, rounded, Gold);
            c.face = Picture(c.rect, 0f, 0f, 236f, 236f, rounded, Color.white);
            c.icon = Picture(c.rect, 0f, 30f, 142f, 142f, icons[i], Ink);
            c.name = Text(c.rect, names[i], 0f, -82f, 200f, 50f, 34f, Ink);
            c.key = Text(c.rect, (i + 1).ToString(), 94f, 92f, 40f, 40f, 28f, SoftInk);
            cards[i] = c;
        }

        // Status
        Color rule = new Color(Gold.r, Gold.g, Gold.b, 0.8f);
        Picture(root, 0f, -98f, 860f, 3f, null, rule);
        for (int i = 0; i < 3; i++)
        {
            float y = -136f - i * 47f;
            Picture(root, -400f, y, 34f, 34f, circle, new Color(0.30f, 0.18f, 0.08f));
            gems[i] = Picture(root, -400f, y, 25f, 25f, circle, Wait);
            lines[i] = Text(root, "", 30f, y, 800f, 46f, 32f, Ink);
            lines[i].alignment = TextAlignmentOptions.MidlineLeft;
        }
        Picture(root, 0f, -268f, 860f, 3f, null, rule);
        string Key(string k, string what) => $"<color=#7A1212>{k}</color> {what}";
        Text(root, string.Join("    ", Key("A / Tab", "next"), Key("Y / L", "other hand"), Key("X / V", "centre"), Key("G", "outline"), Key("R", "align"), Key("H", "hide")),
             0f, -303f, 940f, 44f, 27f, SoftInk);
    }

    Material Lit(Color color, float metallic, float smoothness)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        m.SetColor("_BaseColor", color);
        m.SetFloat("_Metallic", metallic);
        m.SetFloat("_Smoothness", smoothness);
        owned.Add(m);
        return m;
    }

    void Part(string label, Vector3 p, Vector3 size, Material mat)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Destroy(go.GetComponent<Collider>());
        go.name = label;
        go.transform.SetParent(board, false);
        go.transform.localPosition = p;
        go.transform.localScale = size;
        go.GetComponent<Renderer>().sharedMaterial = mat;
    }

    static RectTransform Area(Transform parent, string label, float x, float y, float w, float h)
    {
        var r = (RectTransform)new GameObject(label, typeof(RectTransform)).transform;
        r.SetParent(parent, false);
        r.anchoredPosition = new Vector2(x, y);
        r.sizeDelta = new Vector2(w, h);
        return r;
    }

    static Image Picture(Transform parent, float x, float y, float w, float h, Sprite sprite, Color color)
    {
        var image = Area(parent, "Picture", x, y, w, h).gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;
        if (sprite != null && sprite.border != Vector4.zero) image.type = Image.Type.Sliced;
        return image;
    }

    TextMeshProUGUI Text(Transform parent, string text, float x, float y, float w, float h, float size, Color color)
    {
        var t = Area(parent, "Text", x, y, w, h).gameObject.AddComponent<TextMeshProUGUI>();
        t.font = font;
        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAlignmentOptions.Center;
        t.textWrappingMode = TextWrappingModes.NoWrap;
        t.raycastTarget = false;
        return t;
    }

    // ---------------------------------------------------------------- pictures drawn by code

    delegate float Shape(float x, float y);           // distance inside the shape (> 0 = inside), x and y in -0.5..0.5

    Sprite MakeSprite(int w, int h, System.Func<int, int, Color> pixel, float border = 0f)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
        var px = new Color[w * h];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) px[y * w + x] = pixel(x, y);
        tex.SetPixels(px);
        tex.Apply(true, true);
        var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), Vector2.one / 2f, 100f, 0, SpriteMeshType.FullRect, Vector4.one * border);
        owned.Add(tex);
        owned.Add(sprite);
        return sprite;
    }

    Sprite DrawSprite(int n, Shape shape) => MakeSprite(n, n, (x, y) =>
        new Color(1f, 1f, 1f, Mathf.Clamp01(shape((x + 0.5f) / n - 0.5f, (y + 0.5f) / n - 0.5f) * n + 0.5f)));

    Sprite RoundedSprite() => MakeSprite(64, 64, (x, y) =>
    {
        float dx = Mathf.Max(Mathf.Abs(x - 31.5f) - 14f, 0f), dy = Mathf.Max(Mathf.Abs(y - 31.5f) - 14f, 0f);
        return new Color(1f, 1f, 1f, Mathf.Clamp01(17.5f - Mathf.Sqrt(dx * dx + dy * dy)));
    }, 20f);

    // Parchment: mottled, darker towards the edges, with a double gold line
    Sprite PaperSprite()
    {
        const int w = 1000, h = 700;
        return MakeSprite(w, h, (x, y) =>
        {
            float u = x / (float)h, v = y / (float)h;
            float n = 0.55f * Mathf.PerlinNoise(u * 4f + 3f, v * 4f) + 0.3f * Mathf.PerlinNoise(u * 13f, v * 13f + 9f) + 0.15f * Mathf.PerlinNoise(u * 60f, v * 60f);
            float edge = Mathf.Min(Mathf.Min(x, w - 1 - x), Mathf.Min(y, h - 1 - y));
            float light = 0.9f + 0.17f * n - 0.26f * Mathf.Exp(-(edge + 40f * (n - 0.5f)) / 42f);
            var c = new Color(0.95f * light, 0.875f * light, 0.70f * light, 1f);
            if ((edge >= 14f && edge < 18f) || (edge >= 23f && edge < 24.5f)) c = Color.Lerp(c, Gold, 0.85f);
            c.a = 1f;
            return c;
        });
    }

    static float Stroke(float x, float y, float ax, float ay, float bx, float by, float r0, float r1)
    {
        float dx = bx - ax, dy = by - ay, t = Mathf.Clamp01(((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy));
        float ex = x - ax - t * dx, ey = y - ay - t * dy;
        return Mathf.Lerp(r0, r1, t) - Mathf.Sqrt(ex * ex + ey * ey);
    }

    static float Box(float x, float y, float cx, float cy, float w, float h) =>
        Mathf.Min(w / 2f - Mathf.Abs(x - cx), h / 2f - Mathf.Abs(y - cy));

    Sprite SwordIcon() => DrawSprite(256, (x, y) =>
    {
        float a = (x + y) * 0.7071f, b = (y - x) * 0.7071f;       // a runs along the sword, from bottom left to top right
        float blade = Mathf.Min(0.045f - Mathf.Abs(b), Mathf.Min(a + 0.2f, (0.56f - a) * 0.6f - Mathf.Abs(b)));
        if (a > -0.12f && a < 0.36f) blade = Mathf.Min(blade, Mathf.Abs(b) - 0.007f);        // groove
        float guard = Stroke(a, b, -0.225f, -0.15f, -0.225f, 0.15f, 0.028f, 0.028f);
        float grip = Stroke(a, b, -0.26f, 0f, -0.43f, 0f, 0.024f, 0.024f);
        float pommel = 0.046f - Mathf.Sqrt((a + 0.48f) * (a + 0.48f) + b * b);
        return Mathf.Max(Mathf.Max(blade, guard), Mathf.Max(grip, pommel));
    });

    Sprite TorchIcon() => DrawSprite(256, (x, y) =>
    {
        float handle = Stroke(x, y, 0f, -0.46f, 0f, -0.1f, 0.028f, 0.045f);
        float cup = Mathf.Min(Mathf.Min(y + 0.1f, 0.03f - y), 0.085f + 0.35f * (y + 0.1f) - Mathf.Abs(x));
        float up = Mathf.InverseLerp(0.05f, 0.48f, y);
        float sway = 0.035f * Mathf.Sin(up * 5f), half = 0.15f * Mathf.Sqrt(Mathf.Max(0f, 1f - up)) * Mathf.Min(1f, 0.55f + up * 2.2f);
        float flame = y < 0.055f || y > 0.48f ? -1f : half - Mathf.Abs(x - sway);
        float upInner = Mathf.InverseLerp(0.055f, 0.26f, y);
        float inner = y > 0.26f ? -1f : 0.06f * Mathf.Sqrt(Mathf.Max(0f, 1f - upInner)) - Mathf.Abs(x);
        return Mathf.Max(Mathf.Max(handle, cup), Mathf.Min(flame, -inner));
    });

    Sprite ClipboardIcon() => DrawSprite(256, (x, y) =>
    {
        float result = Mathf.Min(Box(x, y, 0f, -0.03f, 0.62f, 0.82f), -Box(x, y, 0f, -0.05f, 0.52f, 0.68f));
        result = Mathf.Max(result, Box(x, y, 0f, 0.36f, 0.28f, 0.11f));
        result = Mathf.Max(result, 0.055f - Mathf.Sqrt(x * x + (y - 0.42f) * (y - 0.42f)));
        for (int i = 0; i < 4; i++)
        {
            float ly = 0.16f - i * 0.135f;
            result = Mathf.Max(result, Box(x, y, 0.06f, ly, 0.28f, 0.032f));
            result = Mathf.Max(result, Box(x, y, -0.165f, ly, 0.055f, 0.055f));
        }
        return result;
    });
}

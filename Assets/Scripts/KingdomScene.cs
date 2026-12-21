// KingdomScene.cs  -  Team VisionCore, CO4204 B2 Tangible Controller
// The world around the player: a castle courtyard at golden hour, with banners, braziers, a village,
// woods and mountains. Everything is built from code when you press Play (no model files), and nothing is
// saved into the scene. Pieces that share a material are merged into one mesh, to keep the VR frame rate up.
//
// It starts by itself in any scene that has a HeldObjects component, together with GripHand and KingdomUI.
// To switch it off, add this component to an object in the scene and untick it.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[DisallowMultipleComponent]
public class KingdomScene : MonoBehaviour
{
    [Tooltip("Direction from the player to the sun")]
    public Vector3 toSun = new Vector3(-0.55f, 0.5f, -0.6f);

    [Tooltip("Objects of the old empty scene to hide")]
    public string[] hideObjects = { "Floor", "Plane" };

    class Flag { public Mesh mesh; public Vector3[] rest, moved; public float phase, amount; }

    readonly List<Object> owned = new List<Object>();
    readonly List<Flag> flags = new List<Flag>();
    readonly List<Transform> flames = new List<Transform>();
    readonly List<Vector3> flameScales = new List<Vector3>();
    readonly List<Light> fireLights = new List<Light>();
    System.Random random;

    // Where the player stands in the kingdom's own coordinates: on the road, with the castle gate straight ahead (+z)
    static readonly Vector3 PlayerSpot = new Vector3(0f, 0f, -1.84f);
    InputAction centreButton;
    Light sun;
    Material sky;
    bool wasWorn;
    float centreAt = float.PositiveInfinity;

    Geo stone, darkStone, paving, grass, road, roof, wood, plaster, leaves, darkLeaves, hill, mountain, snow, iron, gold, glow, dark;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartWithScene()
    {
        HeldObjects held = FindAnyObjectByType<HeldObjects>();
        if (held == null) return;
        if (FindAnyObjectByType<KingdomScene>(FindObjectsInactive.Include) == null) new GameObject("Kingdom").AddComponent<KingdomScene>();
        if (FindAnyObjectByType<GripHand>(FindObjectsInactive.Include) == null) held.gameObject.AddComponent<GripHand>();
        if (FindAnyObjectByType<KingdomUI>(FindObjectsInactive.Include) == null) new GameObject("Kingdom UI").AddComponent<KingdomUI>();
    }

    void Start()
    {
        random = new System.Random(7);                // same kingdom every time
        foreach (string objectName in hideObjects)
        {
            GameObject old = GameObject.Find(objectName);
            if (old != null && old.TryGetComponent(out Renderer r)) r.enabled = false;
        }
        NewGeometry();
        BuildCourtyard();
        BuildCastle();
        BuildLand();
        FinishGeometry();
        SetUpLight();
    }

    void OnEnable()
    {
        if (centreButton == null)
        {
            centreButton = new InputAction("Centre the castle", InputActionType.Button, "<XRController>{LeftHand}/{PrimaryButton}");
            centreButton.AddBinding("<Keyboard>/v");
        }
        centreButton.Enable();
    }

    void OnDisable() => centreButton.Disable();

    void OnDestroy()
    {
        centreButton?.Dispose();
        foreach (Object o in owned) if (o != null) Destroy(o);
    }

    float Rand(float min, float max) => min + (max - min) * (float)random.NextDouble();

    // ---------------------------------------------------------------- the pieces

    void BuildCourtyard()
    {
        // Paved circle around the player, with a low wall behind it and a road to the castle gate.
        paving.Disc(new Vector3(0f, 0.004f, -1f), 9f, 48);
        darkStone.Ring(new Vector3(0f, 0f, -1f), 9f, 9.5f, 0.14f, 64, 0f, 360f);
        for (int i = 0; i < 46; i++)
        {
            float angle = Mathf.Lerp(24f, 336f, i / 45f);              // open towards the castle
            Quaternion turn = Quaternion.Euler(0f, angle, 0f);
            Vector3 p = new Vector3(0f, 0f, -1f) + turn * new Vector3(0f, 0f, 9.25f);
            stone.Box(p + Vector3.up * 0.42f, new Vector3(1.16f, 0.84f, 0.42f), turn);
            if (i % 2 == 0) stone.Box(p + Vector3.up * 0.98f, new Vector3(0.62f, 0.3f, 0.42f), turn);
        }
        road.Box(new Vector3(0f, -0.045f, 23f), new Vector3(4.4f, 0.1f, 32f), Quaternion.identity);

        // Banners and braziers frame the view and stay out of arm's reach.
        Color red = new Color(0.55f, 0.06f, 0.07f), blue = new Color(0.08f, 0.16f, 0.42f);
        Banner(new Vector3(-3.1f, 0f, 3.6f), 12f, red);
        Banner(new Vector3(3.1f, 0f, 3.6f), -12f, blue);
        Banner(new Vector3(-6.0f, 0f, 1.2f), 48f, blue);
        Banner(new Vector3(6.0f, 0f, 1.2f), -48f, red);
        Brazier(new Vector3(-2.0f, 0f, 3.1f));
        Brazier(new Vector3(2.0f, 0f, 3.1f));

        // Barrels and crates by the wall
        foreach (Vector3 p in new[] { new Vector3(-6.6f, 0f, 3.4f), new Vector3(-6.0f, 0f, 4.0f), new Vector3(6.5f, 0f, 3.6f) })
        {
            wood.Frustum(p, 0.24f, 0.31f, 0.4f, 16);
            wood.Frustum(p + Vector3.up * 0.4f, 0.31f, 0.24f, 0.4f, 16);
            iron.Frustum(p + Vector3.up * 0.2f, 0.295f, 0.305f, 0.04f, 16);
            iron.Frustum(p + Vector3.up * 0.56f, 0.305f, 0.295f, 0.04f, 16);
        }
        wood.Box(new Vector3(5.7f, 0.3f, 4.3f), Vector3.one * 0.6f, Quaternion.Euler(0f, 20f, 0f));
        wood.Box(new Vector3(5.75f, 0.8f, 4.3f), Vector3.one * 0.4f, Quaternion.Euler(0f, 52f, 0f));
    }

    void Banner(Vector3 p, float yaw, Color color)
    {
        Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
        darkStone.Box(p + Vector3.up * 0.12f, new Vector3(0.5f, 0.24f, 0.5f), turn);
        wood.Frustum(p, 0.05f, 0.04f, 3.7f, 10);
        wood.Box(p + new Vector3(0f, 3.45f, 0f), new Vector3(1.25f, 0.06f, 0.06f), turn);
        gold.Frustum(p + Vector3.up * 3.7f, 0.05f, 0.09f, 0.07f, 10);
        gold.Frustum(p + Vector3.up * 3.77f, 0.09f, 0f, 0.22f, 10);
        Cloth(p + new Vector3(0f, 3.4f, 0f) + turn * new Vector3(0f, 0f, -0.07f), turn, 1.05f, 2.1f, color, 0.05f);
    }

    // Hanging cloth with a gold border, a crown and a swallow-tail end. It moves in the wind.
    void Cloth(Vector3 top, Quaternion turn, float width, float height, Color color, float amount)
    {
        const int nx = 8, ny = 14;
        var v = new List<Vector3>();
        var uv = new List<Vector2>();
        var tris = new List<int>();
        for (int y = 0; y <= ny; y++)
            for (int x = 0; x <= nx; x++)
            {
                float s = x / (float)nx, t = y / (float)ny;
                float tail = 0.22f * Mathf.Abs(s - 0.5f) * 2f;         // the sides hang lower than the middle
                v.Add(new Vector3((s - 0.5f) * width, -t * (height + tail), 0f));
                uv.Add(new Vector2(s, 1f - t));
            }
        for (int y = 0; y < ny; y++)
            for (int x = 0; x < nx; x++)
            {
                int a = y * (nx + 1) + x, b = a + 1, c = a + nx + 1, d = c + 1;
                tris.AddRange(new[] { a, b, d, a, d, c });
            }
        var mesh = new Mesh { name = "Banner cloth" };
        mesh.SetVertices(v);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateNormals();
        mesh.MarkDynamic();
        owned.Add(mesh);

        Material mat = NewMaterial("Banner", Color.white, 0f, 0.15f, BannerTexture(color));
        mat.SetFloat("_Cull", 0f);                    // visible from both sides
        GameObject go = NewObject("Banner cloth", mesh, mat, true);
        go.transform.SetPositionAndRotation(top, turn);
        flags.Add(new Flag { mesh = mesh, rest = v.ToArray(), moved = v.ToArray(), phase = Rand(0f, 6f), amount = amount });
    }

    void Brazier(Vector3 p)
    {
        for (int i = 0; i < 3; i++)
        {
            Quaternion turn = Quaternion.Euler(0f, i * 120f, 0f);
            iron.Box(p + turn * new Vector3(0f, 0.45f, 0.15f), new Vector3(0.035f, 0.95f, 0.035f), turn * Quaternion.Euler(12f, 0f, 0f));
        }
        iron.Frustum(p + Vector3.up * 0.85f, 0.14f, 0.27f, 0.2f, 18);
        gold.Frustum(p + Vector3.up * 1.04f, 0.275f, 0.285f, 0.03f, 18);
        glow.Frustum(p + Vector3.up * 1.06f, 0.24f, 0.12f, 0.05f, 14);

        Color[] colors = { new Color(1f, 0.36f, 0.04f, 0.45f), new Color(1f, 0.66f, 0.15f, 0.6f), new Color(1f, 0.93f, 0.65f, 0.85f) };
        Mesh ball = SphereMesh();
        for (int i = 0; i < 9; i++)
        {
            int layer = i / 3;
            float size = 1f - 0.28f * layer, angle = i * 2.4f, spread = 0.09f * size;
            Material mat = NewMaterial("Flame", colors[layer], 0f, 0f, null, unlit: true, transparent: true);
            GameObject flame = NewObject("Flame", ball, mat, false);
            flame.transform.position = p + new Vector3(Mathf.Cos(angle) * spread, 1.2f - 0.03f * layer, Mathf.Sin(angle) * spread);
            Vector3 scale = new Vector3(0.17f, 0.42f - 0.05f * (i % 3), 0.17f) * size;
            flame.transform.localScale = scale;
            flames.Add(flame.transform);
            flameScales.Add(scale);
        }
        var lightObject = new GameObject("Brazier light");
        lightObject.transform.SetParent(transform, false);
        lightObject.transform.position = p + Vector3.up * 1.6f;
        Light fire = lightObject.AddComponent<Light>();
        fire.type = LightType.Point;
        fire.color = new Color(1f, 0.55f, 0.2f);
        fire.range = 5f;
        fire.intensity = 2.5f;
        fireLights.Add(fire);
    }

    void BuildCastle()
    {
        const float z = 40f;
        // Front wall with the gatehouse
        Wall(new Vector3(-26f, 0f, z), new Vector3(-6f, 0f, z), 8f);
        Wall(new Vector3(6f, 0f, z), new Vector3(26f, 0f, z), 8f);
        Wall(new Vector3(-26f, 0f, z), new Vector3(-26f, 0f, z + 34f), 8f);
        Wall(new Vector3(26f, 0f, z), new Vector3(26f, 0f, z + 34f), 8f);
        Wall(new Vector3(-6f, 0f, z), new Vector3(6f, 0f, z), 10.5f);
        Tower(new Vector3(-6f, 0f, z - 0.5f), 2.5f, 13f, 5.5f);
        Tower(new Vector3(6f, 0f, z - 0.5f), 2.5f, 13f, 5.5f);
        Tower(new Vector3(-26f, 0f, z), 3.2f, 13f, 6.5f);
        Tower(new Vector3(26f, 0f, z), 3.2f, 13f, 6.5f);
        Tower(new Vector3(-26f, 0f, z + 34f), 3.2f, 14f, 6.5f);
        Tower(new Vector3(26f, 0f, z + 34f), 3.2f, 14f, 6.5f);

        // Gate: dark arch, stone frame, portcullis
        dark.Box(new Vector3(0f, 2.2f, z - 1.02f), new Vector3(4.2f, 4.4f, 0.1f), Quaternion.identity);
        for (int i = 0; i < 9; i++)
        {
            float a0 = Mathf.PI * i / 8f;
            Vector3 dir = new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f);
            darkStone.Box(new Vector3(0f, 4.4f, z - 1.1f) + dir * 2.35f, new Vector3(0.6f, 0.95f, 0.4f), Quaternion.Euler(0f, 0f, a0 * Mathf.Rad2Deg));
            if (i < 8)
            {
                float a1 = Mathf.PI * (i + 1) / 8f;
                dark.Triangle(new Vector3(0f, 4.4f, z - 1.07f), new Vector3(Mathf.Cos(a0) * 2.1f, 4.4f + Mathf.Sin(a0) * 2.1f, z - 1.07f),
                              new Vector3(Mathf.Cos(a1) * 2.1f, 4.4f + Mathf.Sin(a1) * 2.1f, z - 1.07f), Vector3.back);
            }
        }
        for (int side = -1; side <= 1; side += 2)
            darkStone.Box(new Vector3(side * 2.35f, 2.2f, z - 1.1f), new Vector3(0.6f, 4.4f, 0.4f), Quaternion.identity);
        for (int i = -4; i <= 4; i++) iron.Box(new Vector3(i * 0.46f, 4.6f, z - 1.16f), new Vector3(0.1f, 3f - 0.09f * i * i, 0.08f), Quaternion.identity);
        for (int i = 0; i < 4; i++) iron.Box(new Vector3(0f, 3.5f + i * 0.7f, z - 1.16f), new Vector3(3.9f - 0.45f * i, 0.1f, 0.08f), Quaternion.identity);
        Cloth(new Vector3(-6f, 10.5f, z - 3.15f), Quaternion.identity, 1.7f, 4.6f, new Color(0.55f, 0.06f, 0.07f), 0.09f);
        Cloth(new Vector3(6f, 10.5f, z - 3.15f), Quaternion.identity, 1.7f, 4.6f, new Color(0.08f, 0.16f, 0.42f), 0.09f);

        // The keep, on a rise behind the wall
        const float kz = z + 21f;
        stone.Box(new Vector3(0f, 9.5f, kz), new Vector3(19f, 19f, 13f), Quaternion.identity);
        Crenels(new Vector3(-9.5f, 19f, kz - 6.3f), new Vector3(9.5f, 19f, kz - 6.3f), 0.8f);
        darkStone.Box(new Vector3(0f, 18.7f, kz), new Vector3(19.8f, 0.5f, 13.8f), Quaternion.identity);
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
                Tower(new Vector3(sx * 9.5f, 0f, kz + sz * 6.5f), 2.3f, sz < 0 ? 23f : 26f, 7f);
        Tower(new Vector3(0f, 0f, kz + 1f), 3.6f, 30f, 10f);
        for (int row = 0; row < 3; row++)
            for (int col = -2; col <= 2; col++)
                Window(new Vector3(col * 3.1f, 8.8f + row * 3.4f, kz - 6.55f), 0.7f, 1.5f);
    }

    void Wall(Vector3 a, Vector3 b, float height)
    {
        Vector3 along = b - a;
        Quaternion turn = Quaternion.LookRotation(Vector3.Cross(Vector3.up, along.normalized));
        stone.Box((a + b) / 2f + Vector3.up * height / 2f, new Vector3(along.magnitude, height, 2f), turn);
        darkStone.Box((a + b) / 2f + Vector3.up * (height - 0.2f), new Vector3(along.magnitude, 0.4f, 2.5f), turn);
        darkStone.Box((a + b) / 2f + Vector3.up * 0.5f, new Vector3(along.magnitude, 1f, 2.4f), turn);
        Vector3 forward = turn * Vector3.forward;
        Crenels(a + Vector3.up * height + forward, b + Vector3.up * height + forward, 0.5f);
        Crenels(a + Vector3.up * height - forward, b + Vector3.up * height - forward, 0.5f);
    }

    void Crenels(Vector3 a, Vector3 b, float thickness)
    {
        int count = Mathf.Max(2, Mathf.RoundToInt((b - a).magnitude / 1.7f));
        Quaternion turn = Quaternion.LookRotation(Vector3.Cross(Vector3.up, (b - a).normalized));
        for (int i = 0; i < count; i++)
            stone.Box(Vector3.Lerp(a, b, (i + 0.5f) / count) + Vector3.up * 0.5f, new Vector3(0.95f, 1f, thickness), turn);
    }

    void Tower(Vector3 p, float radius, float height, float roofHeight)
    {
        const int sides = 20;
        darkStone.Frustum(p, radius * 1.16f, radius, 1.6f, sides);
        stone.Frustum(p, radius, radius * 0.97f, height, sides);
        darkStone.Frustum(p + Vector3.up * (height - 1.5f), radius * 0.97f, radius * 1.2f, 0.7f, sides);
        stone.Frustum(p + Vector3.up * (height - 0.8f), radius * 1.2f, radius * 1.2f, 0.8f, sides);
        for (int i = 0; i < 10; i++)
        {
            Quaternion turn = Quaternion.Euler(0f, i * 36f, 0f);
            stone.Box(p + turn * new Vector3(0f, height + 0.35f, radius * 1.1f), new Vector3(radius * 0.38f, 0.7f, radius * 0.2f), turn);
        }
        roof.Frustum(p + Vector3.up * (height + 0.1f), radius * 1.08f, 0f, roofHeight, sides);
        Vector3 tip = p + Vector3.up * (height + roofHeight);
        gold.Frustum(tip - Vector3.up * 0.3f, 0.05f, 0.04f, 1.9f, 6);

        // Pennant
        for (int side = -1; side <= 1; side += 2)
            glow.Triangle(tip + Vector3.up * 1.5f, tip + Vector3.up * 0.8f, tip + new Vector3(1.6f, 1.05f, 0.35f), Vector3.back * side);

        for (int i = 0; i < 3; i++)
        {
            float y = height * (0.38f + 0.2f * i);
            Window(p + new Vector3((i - 1) * radius * 0.25f, y, -radius * 0.98f), 0.32f, 1.1f);
        }
    }

    void Window(Vector3 p, float width, float height)
    {
        darkStone.Box(p + Vector3.forward * 0.05f, new Vector3(width + 0.35f, height + 0.35f, 0.3f), Quaternion.identity);
        glow.Box(p - Vector3.forward * 0.08f, new Vector3(width, height, 0.12f), Quaternion.identity);
        iron.Box(p - Vector3.forward * 0.15f, new Vector3(0.05f, height, 0.04f), Quaternion.identity);
    }

    void BuildLand()
    {
        grass.Disc(new Vector3(0f, -0.02f, 0f), 420f, 64);

        // Village houses on both sides of the road
        foreach (Vector3 h in new[]
                 {
                     new Vector3(-10f, 25f, 20f), new Vector3(-15.5f, -15f, 27f), new Vector3(-20f, 40f, 17f),
                     new Vector3(10.5f, -25f, 21f), new Vector3(16f, 10f, 28f), new Vector3(21f, -40f, 18f),
                 })
            House(new Vector3(h.x, 0f, h.z), h.y);

        // Woods: not on the road, in the courtyard, or in front of the castle
        for (int i = 0; i < 260; i++)
        {
            float angle = Rand(0f, 360f), distance = Mathf.Lerp(16f, 105f, Mathf.Sqrt(Rand(0f, 1f)));
            Vector3 p = Quaternion.Euler(0f, angle, 0f) * Vector3.forward * distance;
            if (p.z > 8f && Mathf.Abs(p.x) < 33f && p.z < 82f) continue;
            Tree(p, Rand(0.8f, 1.5f));
        }

        // Rolling hills, then mountains with snow, all round
        for (int i = 0; i < 26; i++)
        {
            float angle = i * 360f / 26f + Rand(-5f, 5f), distance = Rand(130f, 185f);
            Vector3 p = Quaternion.Euler(0f, angle, 0f) * Vector3.forward * distance;
            hill.Dome(p + Vector3.down * 3f, Rand(38f, 62f), Rand(12f, 24f), 24, 7);
        }
        for (int i = 0; i < 24; i++)
        {
            float angle = i * 15f + Rand(-4f, 4f), distance = Rand(270f, 330f);
            Peak(Quaternion.Euler(0f, angle, 0f) * Vector3.forward * distance, Rand(48f, 80f), Rand(62f, 120f));
        }
    }

    void House(Vector3 p, float yaw)
    {
        Quaternion turn = Quaternion.Euler(0f, yaw, 0f);
        Vector3 At(float x, float y, float z) => p + turn * new Vector3(x, y, z);
        darkStone.Box(At(0f, 0.3f, 0f), new Vector3(4.3f, 0.6f, 3.5f), turn);
        plaster.Box(At(0f, 1.6f, 0f), new Vector3(4.1f, 2.4f, 3.3f), turn);
        foreach (float x in new[] { -2f, -0.7f, 0.7f, 2f })
            wood.Box(At(x, 1.6f, 0f), new Vector3(0.16f, 2.4f, 3.42f), turn);
        wood.Box(At(0f, 2.75f, 0f), new Vector3(4.3f, 0.18f, 3.45f), turn);
        wood.Box(At(0f, 1.05f, -1.7f), new Vector3(0.9f, 1.7f, 0.1f), turn);
        foreach (float x in new[] { -1.35f, 1.35f }) glow.Box(At(x, 1.75f, -1.68f), new Vector3(0.6f, 0.65f, 0.08f), turn);

        // Gable ends and the two sides of the roof
        const float top = 4.7f, eave = 2.7f;
        for (int side = -1; side <= 1; side += 2)
        {
            plaster.Triangle(At(side * 2.05f, 2.8f, -1.65f), At(side * 2.05f, 2.8f, 1.65f), At(side * 2.05f, top - 0.15f, 0f), turn * Vector3.right * side);
            Vector3 slope = new Vector3(0f, top - eave, -side * 2.05f);
            Quaternion tilt = turn * Quaternion.LookRotation(slope, Vector3.Cross(slope, Vector3.right) * side);
            roof.Box(At(0f, (top + eave) / 2f, side * 1.02f), new Vector3(4.7f, 0.16f, slope.magnitude + 0.1f), tilt);
        }
        darkStone.Box(At(1.3f, 4.5f, 0.6f), new Vector3(0.55f, 1.7f, 0.55f), turn);
    }

    void Tree(Vector3 p, float size)
    {
        wood.Frustum(p, 0.17f * size, 0.12f * size, 1.2f * size, 7);
        Geo g = random.Next(2) == 0 ? leaves : darkLeaves;
        for (int i = 0; i < 3; i++)
            g.Frustum(p + Vector3.up * (0.9f + 1.15f * i) * size, (1.35f - 0.34f * i) * size, 0f, 2.1f * size, 9);
    }

    // A cone with a rough outline. The part above the snow line uses the snow material.
    void Peak(Vector3 p, float radius, float height)
    {
        const int sides = 13, rings = 6;
        var grid = new Vector3[rings + 1, sides];
        for (int r = 0; r <= rings; r++)
            for (int s = 0; s < sides; s++)
            {
                float t = r / (float)rings, angle = 2f * Mathf.PI * s / sides;
                float rough = r == rings ? 0f : 1f + Rand(-0.22f, 0.22f);
                float lift = r == 0 || r == rings ? 0f : Rand(-0.05f, 0.05f);
                float w = radius * (1f - Mathf.Pow(t, 0.8f)) * rough;
                grid[r, s] = p + new Vector3(Mathf.Cos(angle) * w, (t + lift) * height - 4f, Mathf.Sin(angle) * w);
            }
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < sides; s++)
            {
                int s2 = (s + 1) % sides;
                Geo g = r >= rings - 2 ? snow : mountain;
                Vector3 outward = (grid[r, s] + grid[r, s2]) / 2f - p;
                outward = new Vector3(outward.x, radius * 0.4f, outward.z);
                g.Triangle(grid[r, s], grid[r, s2], grid[r + 1, s2], outward);
                g.Triangle(grid[r, s], grid[r + 1, s2], grid[r + 1, s], outward);
            }
    }

    // ---------------------------------------------------------------- light and sky

    void SetUpLight()
    {
        Vector3 sunDirection = toSun.normalized;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            if (l.type == LightType.Directional) { sun = l; break; }
        if (sun == null)
        {
            sun = new GameObject("Sun").AddComponent<Light>();
            sun.transform.SetParent(transform, false);
            sun.type = LightType.Directional;
        }
        sun.transform.rotation = Quaternion.LookRotation(-sunDirection);
        sun.color = new Color(1f, 0.84f, 0.62f);
        sun.intensity = 1.7f;
        sun.shadows = LightShadows.Soft;
        RenderSettings.sun = sun;

        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.46f, 0.52f, 0.66f);
        RenderSettings.ambientEquatorColor = new Color(0.55f, 0.46f, 0.40f);
        RenderSettings.ambientGroundColor = new Color(0.22f, 0.20f, 0.16f);
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Exponential;
        RenderSettings.fogDensity = 0.0034f;
        RenderSettings.fogColor = new Color(0.86f, 0.70f, 0.58f);

        Shader shader = Shader.Find("Skybox/Panoramic");
        if (shader == null) return;                   // not included in a build: the old sky stays
        sky = new Material(shader) { name = "Kingdom sky" };
        owned.Add(sky);
        sky.SetTexture("_MainTex", SkyTexture(sunDirection));
        sky.SetFloat("_Exposure", 1f);
        RenderSettings.skybox = sky;
        DynamicGI.UpdateEnvironment();                // so that steel and gold reflect the new sky
    }

    // ---------------------------------------------------------------- facing the player

    // The headset may start facing any way, so the castle is put in front of the player: one second after the
    // headset is put on, and whenever X (left controller) or V is pressed.
    void CentreWhenNeeded()
    {
        bool worn = HeadsetWorn();
        if (!worn) centreAt = float.PositiveInfinity;
        else if (!wasWorn) centreAt = Time.unscaledTime + 1f;       // time to settle it on the head
        wasWorn = worn;
        if (Time.unscaledTime < centreAt && !centreButton.WasPressedThisFrame()) return;
        centreAt = float.PositiveInfinity;
        Centre();
    }

    static bool HeadsetWorn()
    {
        UnityEngine.XR.InputDevice head = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.Head);
        return !head.isValid || !head.TryGetFeatureValue(UnityEngine.XR.CommonUsages.userPresence, out bool worn) || worn;
    }

    /// <summary>Turns and moves the kingdom so that the player looks straight at the castle.
    /// The XR Origin stays where it is, because the camera alignment is only valid for that position.</summary>
    public void Centre()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        Vector3 ahead = cam.transform.forward;
        if (Mathf.Abs(ahead.y) > 0.9f) ahead = -Mathf.Sign(ahead.y) * cam.transform.up;      // looking at the floor or the sky
        ahead.y = 0f;
        Quaternion turn = Quaternion.LookRotation(ahead);
        Vector3 position = cam.transform.position - turn * PlayerSpot;
        position.y = 0f;                              // the ground stays on the real floor
        transform.SetPositionAndRotation(position, turn);

        sun.transform.rotation = turn * Quaternion.LookRotation(-toSun);
        if (sky != null) sky.SetFloat("_Rotation", Mathf.Repeat(-turn.eulerAngles.y, 360f));  // this shader turns the other way
        DynamicGI.UpdateEnvironment();

        AlignmentCalibrator alignment = FindAnyObjectByType<AlignmentCalibrator>();
        if (alignment != null) alignment.MoveStart(position, turn, cam.transform.position + turn * new Vector3(0.16f, -0.32f, 0.45f));
        KingdomUI board = FindAnyObjectByType<KingdomUI>();
        if (board != null) board.PlaceAgain();
    }

    // ---------------------------------------------------------------- movement

    void Update()
    {
        CentreWhenNeeded();
        float t = Time.time;
        foreach (Flag f in flags)
        {
            for (int i = 0; i < f.rest.Length; i++)
            {
                Vector3 p = f.rest[i];
                float down = -p.y;                    // the top edge is fixed to the pole
                p.z += f.amount * Mathf.Min(down, 2f) * (Mathf.Sin(t * 1.7f + f.phase - down * 2.2f + p.x * 1.4f) + 0.4f * Mathf.Sin(t * 3.9f + f.phase + p.x * 4f) - 1.4f);   // -1.4: blows away from the pole
                f.moved[i] = p;
            }
            f.mesh.SetVertices(f.moved);
            f.mesh.RecalculateNormals();
        }
        for (int i = 0; i < flames.Count; i++)
        {
            float n = Mathf.PerlinNoise(t * 6f + i * 3.7f, i * 1.3f), m = Mathf.PerlinNoise(i * 2.1f, t * 5f);
            flames[i].localScale = Vector3.Scale(flameScales[i], new Vector3(0.85f + 0.3f * m, 0.6f + 0.8f * n, 0.85f + 0.3f * m));
        }
        for (int i = 0; i < fireLights.Count; i++) fireLights[i].intensity = 1.9f + 1.3f * Mathf.PerlinNoise(t * 7f, i * 5.3f);
    }

    // ---------------------------------------------------------------- materials and textures

    void NewGeometry()
    {
        stone = new Geo(2.4f); darkStone = new Geo(2.4f); paving = new Geo(2.6f); grass = new Geo(7f); road = new Geo(3f);
        roof = new Geo(1.6f); wood = new Geo(1f); plaster = new Geo(3f); leaves = new Geo(3f); darkLeaves = new Geo(3f);
        hill = new Geo(30f); mountain = new Geo(60f); snow = new Geo(60f); iron = new Geo(1f); gold = new Geo(1f);
        glow = new Geo(1f); dark = new Geo(1f);
    }

    void FinishGeometry()
    {
        Texture2D bricks = BrickTexture(4, 8, 0.05f, 0.22f), tiles = BrickTexture(6, 6, 0.07f, 0.25f);
        Texture2D cobbles = CobbleTexture(), noise = NoiseTexture();
        Add("Stone", stone, NewMaterial("Stone", new Color(0.80f, 0.74f, 0.66f), 0f, 0.12f, bricks));
        Add("Dark stone", darkStone, NewMaterial("Dark stone", new Color(0.52f, 0.48f, 0.45f), 0f, 0.12f, bricks));
        Add("Paving", paving, NewMaterial("Paving", new Color(0.72f, 0.66f, 0.59f), 0f, 0.2f, cobbles));
        Add("Road", road, NewMaterial("Road", new Color(0.66f, 0.56f, 0.44f), 0f, 0.1f, cobbles));
        Add("Grass", grass, NewMaterial("Grass", new Color(0.36f, 0.46f, 0.20f), 0f, 0.05f, noise));
        Add("Roofs", roof, NewMaterial("Roofs", new Color(0.24f, 0.33f, 0.52f), 0f, 0.3f, tiles));
        Add("Wood", wood, NewMaterial("Wood", new Color(0.36f, 0.23f, 0.13f), 0f, 0.2f, noise));
        Add("Plaster", plaster, NewMaterial("Plaster", new Color(0.88f, 0.80f, 0.66f), 0f, 0.05f, noise));
        Add("Leaves", leaves, NewMaterial("Leaves", new Color(0.22f, 0.36f, 0.16f), 0f, 0.05f, noise));
        Add("Dark leaves", darkLeaves, NewMaterial("Dark leaves", new Color(0.15f, 0.28f, 0.15f), 0f, 0.05f, noise));
        Add("Hills", hill, NewMaterial("Hills", new Color(0.33f, 0.43f, 0.22f), 0f, 0.05f, noise), false);
        Add("Mountains", mountain, NewMaterial("Mountains", new Color(0.42f, 0.42f, 0.50f), 0f, 0.05f, noise), false);
        Add("Snow", snow, NewMaterial("Snow", new Color(0.95f, 0.95f, 1f), 0f, 0.2f), false);
        Add("Iron", iron, NewMaterial("Iron", new Color(0.16f, 0.16f, 0.18f), 0.8f, 0.4f));
        Add("Gold", gold, NewMaterial("Gold", new Color(0.95f, 0.70f, 0.28f), 0.9f, 0.65f));
        Add("Warm light", glow, NewMaterial("Warm light", new Color(1f, 0.68f, 0.28f), 0f, 0f, null, unlit: true), false);
        Add("Gate shadow", dark, NewMaterial("Gate shadow", new Color(0.03f, 0.025f, 0.02f), 0f, 0f, null, unlit: true), false);
    }

    void Add(string label, Geo geo, Material mat, bool shadows = true)
    {
        Mesh mesh = geo.ToMesh(label);
        owned.Add(mesh);
        NewObject(label, mesh, mat, shadows);
    }

    GameObject NewObject(string label, Mesh mesh, Material mat, bool shadows)
    {
        var go = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
        go.transform.SetParent(transform, false);
        go.GetComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        return go;
    }

    Mesh sphere;
    Mesh SphereMesh()
    {
        if (sphere != null) return sphere;
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        sphere = go.GetComponent<MeshFilter>().sharedMesh;
        go.SetActive(false);
        Destroy(go);
        return sphere;
    }

    Material NewMaterial(string label, Color color, float metallic, float smoothness, Texture2D texture = null,
                         bool unlit = false, bool transparent = false)
    {
        var mat = new Material(Shader.Find(unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit")) { name = label };
        owned.Add(mat);
        mat.SetColor("_BaseColor", color);
        if (texture != null) mat.SetTexture("_BaseMap", texture);
        if (!unlit)
        {
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);
        }
        if (transparent) HeldObjects.SetTransparent(mat, true);
        return mat;
    }

    Texture2D NewTexture(int width, int height, Color[] pixels, bool mipmaps = true)
    {
        var tex = new Texture2D(width, height, TextureFormat.RGBA32, mipmaps) { anisoLevel = 8, filterMode = FilterMode.Trilinear };
        tex.SetPixels(pixels);
        tex.Apply(true, true);
        owned.Add(tex);
        return tex;
    }

    static float Hash(int x, int y) => Mathf.Repeat(Mathf.Sin(x * 127.1f + y * 311.7f) * 43758.547f, 1f);

    // Noise that repeats at the texture edge, so tiles join without a seam.
    static float TileNoise(float u, float v, int cells)
    {
        float x = u * cells, y = v * cells;
        int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
        float fx = Mathf.SmoothStep(0f, 1f, x - x0), fy = Mathf.SmoothStep(0f, 1f, y - y0);
        int x1 = (x0 + 1) % cells, y1 = (y0 + 1) % cells;
        x0 %= cells; y0 %= cells;
        return Mathf.Lerp(Mathf.Lerp(Hash(x0, y0), Hash(x1, y0), fx), Mathf.Lerp(Hash(x0, y1), Hash(x1, y1), fx), fy);
    }

    static float Fractal(float u, float v) =>
        0.4f * TileNoise(u, v, 5) + 0.3f * TileNoise(u, v, 13) + 0.2f * TileNoise(u, v, 31) + 0.1f * TileNoise(u, v, 79);

    Texture2D NoiseTexture()
    {
        const int n = 256;
        var px = new Color[n * n];
        for (int i = 0; i < px.Length; i++)
        {
            float g = Mathf.Lerp(0.62f, 1.15f, Fractal((i % n) / (float)n, (i / n) / (float)n));
            px[i] = new Color(g, g, g, 1f);
        }
        return NewTexture(n, n, px);
    }

    Texture2D BrickTexture(int columns, int rows, float gap, float variation)
    {
        const int n = 512;
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                int row = Mathf.FloorToInt(v * rows);
                float shifted = Mathf.Repeat(u * columns + (row % 2) * 0.5f, columns);
                int column = Mathf.FloorToInt(shifted);
                float fx = shifted - column, fy = v * rows - row;
                float edge = Mathf.Min(Mathf.Min(fx, 1f - fx) * rows / columns, Mathf.Min(fy, 1f - fy));
                float brick = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(gap * 0.4f, gap * 1.8f, edge));
                float g = (1f - variation + 2f * variation * Hash(column + 3, row + 11)) * Mathf.Lerp(0.82f, 1.12f, Fractal(u, v));
                g = Mathf.Lerp(0.5f, g, brick);
                float warm = 0.04f * (Hash(column, row) - 0.5f);
                px[y * n + x] = new Color(g + warm, g, g - warm, 1f);
            }
        return NewTexture(n, n, px);
    }

    // Irregular paving stones: each pixel belongs to its nearest point, with dark joints between the stones.
    Texture2D CobbleTexture()
    {
        const int n = 512, cells = 7;
        var px = new Color[n * n];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x * cells / (float)n, v = y * cells / (float)n;
                int cx = Mathf.FloorToInt(u), cy = Mathf.FloorToInt(v);
                float first = 9f, second = 9f, shade = 0f;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int wx = (cx + dx + cells) % cells, wy = (cy + dy + cells) % cells;
                        float qx = cx + dx + 0.2f + 0.6f * Hash(wx, wy + 40), qy = cy + dy + 0.2f + 0.6f * Hash(wx + 40, wy);
                        float d = Mathf.Sqrt((u - qx) * (u - qx) + (v - qy) * (v - qy));
                        if (d < first) { second = first; first = d; shade = Hash(wx + 9, wy + 5); }
                        else if (d < second) second = d;
                    }
                float stoneAmount = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.02f, 0.13f, second - first));
                float g = (0.78f + 0.36f * shade) * Mathf.Lerp(0.82f, 1.12f, Fractal(x / (float)n, y / (float)n));
                g = Mathf.Lerp(0.42f, g, stoneAmount);
                px[y * n + x] = new Color(g, g, g, 1f);
            }
        return NewTexture(n, n, px);
    }

    Texture2D BannerTexture(Color color)
    {
        const int w = 128, h = 256;
        var px = new Color[w * h];
        Color goldThread = new Color(0.93f, 0.70f, 0.28f);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w, v = (y + 0.5f) / h;
                float weave = 0.92f + 0.08f * ((x + y) % 2);
                Color c = color * weave;
                float side = Mathf.Min(u, 1f - u) * w;
                if (side > 5f && side < 10f) c = goldThread * weave;

                // Crown: a band, three points and three balls
                float cx = (u - 0.5f) * w, cy = (v - 0.58f) * h;
                bool band = Mathf.Abs(cx) < 30f && cy > -16f && cy < -8f;
                float point = Mathf.Abs(Mathf.Repeat(cx + 30f, 20f) - 10f);       // three zig-zag points
                bool points = Mathf.Abs(cx) < 30f && cy >= -6f && cy < 18f - 2.2f * point;
                bool balls = false;
                for (int k = -1; k <= 1; k++) balls |= (cx - 20f * k) * (cx - 20f * k) + (cy - 21f) * (cy - 21f) < 14f;
                if (band || points || balls) c = goldThread * weave;
                c.a = 1f;
                px[y * w + x] = c;
            }
        return NewTexture(w, h, px);
    }

    // Golden-hour sky with clouds, drawn as one 360 degree picture for Unity's panoramic skybox.
    Texture2D SkyTexture(Vector3 sunDirection)
    {
        const int w = 1024, h = 512;
        var px = new Color[w * h];
        Color horizon = new Color(0.96f, 0.76f, 0.58f), middle = new Color(0.62f, 0.68f, 0.80f), top = new Color(0.20f, 0.37f, 0.66f);
        for (int y = 0; y < h; y++)
        {
            float polar = Mathf.PI * (1f - (y + 0.5f) / h);
            float up = Mathf.Cos(polar), flat = Mathf.Sin(polar);
            float height = Mathf.Max(up, 0f);
            Color sky = height < 0.25f ? Color.Lerp(horizon, middle, Mathf.SmoothStep(0f, 1f, height / 0.25f))
                                       : Color.Lerp(middle, top, Mathf.SmoothStep(0f, 1f, (height - 0.25f) / 0.6f));
            for (int x = 0; x < w; x++)
            {
                float longitude = (0.5f - (x + 0.5f) / w) * 2f * Mathf.PI;
                var dir = new Vector3(Mathf.Cos(longitude) * flat, up, Mathf.Sin(longitude) * flat);
                float toward = Mathf.Max(0f, Vector3.Dot(dir, sunDirection));
                Color c = sky + new Color(1f, 0.7f, 0.4f) * (0.35f * Mathf.Pow(toward, 8f) + 0.9f * Mathf.Pow(toward, 260f));
                if (up > 0.02f)
                {
                    float cx = dir.x / (up + 0.18f) * 1.5f + 40f, cy = dir.z / (up + 0.18f) * 1.5f + 40f;
                    float n = 0.5f * Mathf.PerlinNoise(cx, cy) + 0.27f * Mathf.PerlinNoise(cx * 2.3f, cy * 2.3f)
                              + 0.15f * Mathf.PerlinNoise(cx * 5.1f, cy * 5.1f) + 0.08f * Mathf.PerlinNoise(cx * 11f, cy * 11f);
                    float cover = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.5f, 0.72f, n)) * Mathf.InverseLerp(0.02f, 0.14f, up);
                    Color cloud = Color.Lerp(new Color(1f, 0.90f, 0.80f), new Color(0.80f, 0.70f, 0.72f), Mathf.InverseLerp(0.6f, 0.85f, n));
                    c = Color.Lerp(c, cloud, 0.85f * cover);
                }
                c.a = 1f;
                px[y * w + x] = c;
            }
        }
        Texture2D tex = NewTexture(w, h, px, false);
        tex.wrapModeV = TextureWrapMode.Clamp;
        return tex;
    }

    // ---------------------------------------------------------------- mesh building

    /// <summary>Collects many simple shapes into one mesh. Texture coordinates are in real metres / tile size.</summary>
    class Geo
    {
        readonly List<Vector3> v = new List<Vector3>(), n = new List<Vector3>();
        readonly List<Vector2> uv = new List<Vector2>();
        readonly List<int> tris = new List<int>();
        readonly float tile;

        public Geo(float tileSize) { tile = tileSize; }

        void Vertex(Vector3 p, Vector3 normal, Vector2 t) { v.Add(p); n.Add(normal); uv.Add(t / tile); }

        void Face(int a, int b, int c, Vector3 outward)
        {
            if (Vector3.Dot(Vector3.Cross(v[b] - v[a], v[c] - v[a]), outward) < 0f) (b, c) = (c, b);
            tris.Add(a); tris.Add(b); tris.Add(c);
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, Vector3 outward)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
            Vector3 right = Mathf.Abs(normal.y) > 0.9f ? Vector3.right : Vector3.Cross(Vector3.up, normal).normalized;
            Vector3 up = Vector3.Cross(normal, right);
            int i = v.Count;
            foreach (Vector3 p in new[] { a, b, c }) Vertex(p, normal, new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up)));
            Face(i, i + 1, i + 2, normal);
        }

        public void Box(Vector3 centre, Vector3 size, Quaternion turn)
        {
            for (int axis = 0; axis < 3; axis++)
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 normal = Vector3.zero, a = Vector3.zero, b = Vector3.zero;
                    normal[axis] = side;
                    int ia = axis == 0 ? 2 : 0, ib = axis == 1 ? 2 : 1;       // keep "up" along Y on the four sides
                    a[ia] = size[ia] / 2f;
                    b[ib] = size[ib] / 2f;
                    Vector3 mid = normal * size[axis] / 2f;
                    int i = v.Count;
                    for (int k = 0; k < 4; k++)
                    {
                        float sa = k == 0 || k == 3 ? -1f : 1f, sb = k < 2 ? -1f : 1f;
                        Vertex(centre + turn * (mid + a * sa + b * sb), turn * normal,
                               new Vector2(sa * size[ia] / 2f + centre.x, sb * size[ib] / 2f + centre.y));
                    }
                    Face(i, i + 1, i + 2, turn * normal);
                    Face(i, i + 2, i + 3, turn * normal);
                }
        }

        // Upright cylinder, cone (r1 = 0) or part of a cone, with a flat top
        public void Frustum(Vector3 p, float r0, float r1, float height, int sides)
        {
            float slope = (r0 - r1) / height;
            int start = v.Count;
            for (int i = 0; i <= sides; i++)
            {
                float angle = 2f * Mathf.PI * i / sides;
                var dir = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                Vector3 normal = (dir + Vector3.up * slope).normalized;
                float along = angle * Mathf.Max(r0, r1);
                Vertex(p + dir * r0, normal, new Vector2(along, p.y));
                Vertex(p + dir * r1 + Vector3.up * height, normal, new Vector2(along, p.y + height));
            }
            for (int i = 0; i < sides; i++)
            {
                int a = start + 2 * i;
                Vector3 outward = n[a] + n[a + 2];
                Face(a, a + 2, a + 3, outward);
                if (r1 > 0f) Face(a, a + 3, a + 1, outward);
                else Face(a, a + 2, a + 1, outward);
            }
            if (r1 > 0f) Disc(p + Vector3.up * height, r1, sides);
        }

        public void Disc(Vector3 centre, float radius, int sides)
        {
            int c = v.Count;
            Vertex(centre, Vector3.up, new Vector2(centre.x, centre.z));
            for (int i = 0; i <= sides; i++)
            {
                float angle = 2f * Mathf.PI * i / sides;
                Vector3 p = centre + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * radius;
                Vertex(p, Vector3.up, new Vector2(p.x, p.z));
            }
            for (int i = 1; i <= sides; i++) Face(c, c + i, c + i + 1, Vector3.up);
        }

        // Flat kerb around a circle
        public void Ring(Vector3 centre, float inner, float outer, float height, int sides, float from, float to)
        {
            for (int i = 0; i < sides; i++)
            {
                float a = Mathf.Lerp(from, to, (i + 0.5f) / sides);
                Quaternion turn = Quaternion.Euler(0f, a, 0f);
                float length = 2f * Mathf.PI * outer / sides * (to - from) / 360f;
                Box(centre + turn * new Vector3(0f, height / 2f, (inner + outer) / 2f), new Vector3(length, height, outer - inner), turn);
            }
        }

        // Upper half of a squashed sphere
        public void Dome(Vector3 centre, float radius, float height, int sides, int rings)
        {
            int start = v.Count;
            for (int r = 0; r <= rings; r++)
                for (int s = 0; s <= sides; s++)
                {
                    float up = Mathf.PI / 2f * r / rings, angle = 2f * Mathf.PI * s / sides;
                    var dir = new Vector3(Mathf.Cos(angle) * Mathf.Cos(up), Mathf.Sin(up), Mathf.Sin(angle) * Mathf.Cos(up));
                    Vector3 p = centre + new Vector3(dir.x * radius, dir.y * height, dir.z * radius);
                    Vertex(p, new Vector3(dir.x / radius, dir.y / height, dir.z / radius).normalized, new Vector2(p.x, p.z));
                }
            for (int r = 0; r < rings; r++)
                for (int s = 0; s < sides; s++)
                {
                    int a = start + r * (sides + 1) + s, b = a + sides + 1;
                    Vector3 outward = n[a] + n[b + 1];
                    Face(a, a + 1, b + 1, outward);
                    Face(a, b + 1, b, outward);
                }
        }

        public Mesh ToMesh(string label)
        {
            var mesh = new Mesh { name = label, indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(v);
            mesh.SetNormals(n);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}

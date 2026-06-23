using System.Collections.Generic;
using UnityEngine;

// CHAIN BLAST — 3D slingshot DEMOLITION with chain-reaction explosions (Angry-Birds-in-3D, but bombs).
// ONE control: DRAG BACK & RELEASE to lob a heavy BOMB in a 3D arc (dotted trajectory preview).
// The bomb DETONATES on impact with a radial blast that flings crates and shatters anything in range.
// The hook (and the difference from a plain knock-down game): the fortress is laced with RED TNT.
// Any TNT caught in a blast PRIMES and detonates a fraction of a second later — igniting the TNT next
// to it — so ONE good shot can cascade into a screen-filling chain reaction. Every detonation in a single
// shot bumps the CHAIN multiplier (×2, ×3 ...). Destroy all the glowing GOLD CORES to clear the level;
// the catch is the cores are buried/at the edges, reachable only by riding a chain through the TNT vein.
// Limited bombs. Levels add a second fortress and thin the TNT so you must aim, not spray.
//
// Built entirely from code (CreatePrimitive) so it renders & simulates reliably in WebGL with engine-code
// stripping DISABLED (see AutoBuilder). Uses ONLY Box/Sphere colliders that ship with primitives — never
// MeshCollider. Real Rigidbody physics drives the toppling & explosion scatter (AddExplosionForce); the
// chain itself is area-based (distance tests), and blast/flash FX are collider-free. Coexists with Juice & AutoShot.
public class ChainBlast : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__ChainBlast");
        go.AddComponent<ChainBlast>();
        DontDestroyOnLoad(go);
    }

    // ---- scene refs ----
    Transform cam; Camera camComp;
    Transform pouch, band0, band1;
    Vector3 pouchRest;
    TextMesh hudScore, hudBest, hudLevel, hudBombs, hudCores, hudHint, comboText, bannerText, dbg;

    readonly List<DemoBlock> blocks = new List<DemoBlock>();
    readonly List<Transform> dots = new List<Transform>();
    readonly List<Fuse> fuses = new List<Fuse>();
    Bomb activeBomb;

    // ---- state ----
    enum State { Idle, Flying, Cleared, GameOver }
    State state = State.Idle;
    int score, best, level = 1, bombs, coresRemaining;
    int chain, bestChain;
    float comboTimer, comboFlash, clearTimer, lastEventTime, shotTimer;
    bool bombActive;
    bool aiming; Vector2 dragStart; Vector3 lastVel; float lastSpeed01, lastYaw;
    bool kbActive; float kbYaw = 0f, kbPower = 0.55f;
    bool attract = true, started; float attractTimer;
    float aspect = 1.78f, hudScale = 1f, halfH, halfW;
    Vector3 camFocus;

    // ---- tuning ----
    const float TOWER_Z = 6.0f;
    static readonly Vector3 LAUNCH = new Vector3(0f, 2.45f, -2.2f);
    const float MAXDRAG = 260f;
    const float MINSPEED = 9f, MAXSPEED = 22f;
    const float MAXYAW = 44f;
    const float KILL_Y = -3.5f;
    const float HUD_Z = 6.5f;
    const int DOT_COUNT = 22;

    const float BOMB_R = 2.4f, BOMB_F = 12f;   // bomb blast radius / explosion force (cracks the impact cluster)
    const float TNT_R  = 1.85f, TNT_F = 9f;    // chained TNT reaches only adjacent blocks -> chains follow dense veins
    float structTopY = 6f;

    // debug
    bool showDbg; int dbgChains, dbgDetons;

    Material crateMat, crateMat2, tntMat, tntPrimedMat, coreMat, coreCoolMat, steelMat,
             platMat, edgeMat, bombMat, bombCore, bandMat, postMat, dotMat, dotMatFar;

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        // nuke any leftover scene meshes (the built scene ships a default Cube at the origin) before we build ours
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)) Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("chainblast_best", 0);
        bestChain = PlayerPrefs.GetInt("chainblast_bestchain", 0);

        Physics.gravity = new Vector3(0f, -22f, 0f);
        Physics.defaultSolverIterations = 10;

        BuildMaterials();
        BuildWorld();
        BuildCamera();
        BuildSling();
        BuildHud();
        BuildDots();

        level = 1; score = 0;
        BuildLevel();
        attractTimer = 1.0f;
        camFocus = new Vector3(0f, 2.6f, TOWER_Z);
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metal = 0f, float smooth = 0.25f, bool emi = false, float ei = 0.8f)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit"); if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metal);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi && m.HasProperty("_EmissionColor")) { m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", c * ei); }
        return m;
    }

    void BuildMaterials()
    {
        crateMat     = Mat(new Color(0.74f, 0.50f, 0.26f), 0f, 0.16f);
        crateMat2    = Mat(new Color(0.82f, 0.58f, 0.30f), 0f, 0.16f);
        tntMat       = Mat(new Color(0.92f, 0.20f, 0.14f), 0f, 0.35f, true, 0.55f);
        tntPrimedMat = Mat(new Color(1.00f, 0.92f, 0.45f), 0f, 0.6f, true, 2.2f);
        coreMat      = Mat(new Color(1.00f, 0.80f, 0.16f), 0.1f, 0.7f, true, 1.6f);
        coreCoolMat  = Mat(new Color(0.30f, 0.95f, 0.90f), 0.1f, 0.7f, true, 1.5f);
        steelMat     = Mat(new Color(0.52f, 0.56f, 0.62f), 0.55f, 0.45f);
        platMat      = Mat(new Color(0.16f, 0.22f, 0.28f), 0.1f, 0.20f);
        edgeMat      = Mat(new Color(0.30f, 0.85f, 0.95f), 0f, 0.5f, true, 0.9f);
        bombMat      = Mat(new Color(0.12f, 0.13f, 0.16f), 0.5f, 0.55f);
        bombCore     = Mat(new Color(1.00f, 0.45f, 0.10f), 0f, 0.6f, true, 1.8f);
        bandMat      = Mat(new Color(0.50f, 0.18f, 0.15f), 0f, 0.3f);
        postMat      = Mat(new Color(0.30f, 0.33f, 0.38f), 0.3f, 0.3f);
        dotMat       = Mat(new Color(1.00f, 0.70f, 0.25f), 0f, 0.5f, true, 1.3f);
        dotMatFar    = Mat(new Color(1.00f, 0.40f, 0.30f), 0f, 0.5f, true, 1.0f);
    }

    // ===================================================================== world
    static GameObject Prim(PrimitiveType pt, Vector3 pos, Vector3 scale, Material m, bool keepCollider)
    {
        var g = GameObject.CreatePrimitive(pt);
        if (!keepCollider) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }
        g.transform.position = pos; g.transform.localScale = scale;
        g.GetComponent<Renderer>().sharedMaterial = m;
        return g;
    }

    void BuildWorld()
    {
        var sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(1.0f, 0.92f, 0.80f);
        sun.intensity = 1.10f;
        sun.transform.rotation = Quaternion.Euler(48f, 28f, 0f);
        sun.shadows = LightShadows.Soft;
        sun.shadowStrength = 0.55f;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.42f, 0.50f, 0.66f);
        RenderSettings.ambientEquatorColor = new Color(0.32f, 0.34f, 0.40f);
        RenderSettings.ambientGroundColor  = new Color(0.14f, 0.15f, 0.18f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.40f, 0.46f, 0.58f);
        RenderSettings.fogStartDistance = 30f;
        RenderSettings.fogEndDistance = 100f;

        // finite platform — blocks blown past the edge fall into the void
        var plat = Prim(PrimitiveType.Cube, new Vector3(0f, -0.5f, TOWER_Z - 0.5f), new Vector3(16f, 1f, 13f), platMat, true);
        plat.name = "Platform";
        for (int s = -1; s <= 1; s += 2)
            Prim(PrimitiveType.Cube, new Vector3(s * 8f, 0.02f, TOWER_Z - 0.5f), new Vector3(0.18f, 0.07f, 13f), edgeMat, false);
        Prim(PrimitiveType.Cube, new Vector3(0f, 0.02f, TOWER_Z + 6f), new Vector3(16f, 0.07f, 0.18f), edgeMat, false);
        Prim(PrimitiveType.Cube, new Vector3(0f, 0.02f, TOWER_Z - 7f), new Vector3(16f, 0.07f, 0.18f), edgeMat, false);

        // distant silhouettes for depth (a demolition skyline)
        for (int i = 0; i < 7; i++)
        {
            float x = (i - 3f) * 11f;
            Prim(PrimitiveType.Cube, new Vector3(x, 5f, TOWER_Z + 42f + (i % 2) * 7f), new Vector3(4f, 10f + (i % 3) * 4f, 4f),
                 Mat(new Color(0.24f, 0.28f, 0.38f), 0f, 0.1f), false);
        }
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera"); cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.30f, 0.38f, 0.52f);
        camComp.fieldOfView = 54f;
        camComp.farClipPlane = 240f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 6.6f, -12.0f);
        cam.rotation = Quaternion.LookRotation(new Vector3(0f, 2.6f, TOWER_Z) - cam.position, Vector3.up);
    }

    void BuildSling()
    {
        for (int s = -1; s <= 1; s += 2)
            Prim(PrimitiveType.Cube, new Vector3(s * 0.65f, 1.0f, LAUNCH.z - 0.1f), new Vector3(0.22f, 2.0f, 0.22f), postMat, false);
        pouchRest = LAUNCH;
        var p = Prim(PrimitiveType.Sphere, pouchRest, Vector3.one * 0.55f, bombMat, false);
        p.name = "Pouch"; pouch = p.transform;
        Prim(PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.62f, bombCore, false).transform.SetParent(pouch, false);

        band0 = MakeBand(); band1 = MakeBand();
        UpdateBands();
    }

    Transform MakeBand()
    {
        var b = Prim(PrimitiveType.Cube, Vector3.zero, new Vector3(0.06f, 0.06f, 1f), bandMat, false);
        return b.transform;
    }

    void UpdateBands()
    {
        if (band0 == null) return;
        PlaceBand(band0, new Vector3(-0.65f, 1.95f, LAUNCH.z - 0.1f), pouch.position);
        PlaceBand(band1, new Vector3( 0.65f, 1.95f, LAUNCH.z - 0.1f), pouch.position);
    }

    void PlaceBand(Transform b, Vector3 a, Vector3 c)
    {
        Vector3 mid = (a + c) * 0.5f; float len = (c - a).magnitude;
        b.position = mid;
        b.rotation = Quaternion.LookRotation((c - a).normalized, Vector3.up);
        b.localScale = new Vector3(0.06f, 0.06f, Mathf.Max(0.01f, len));
    }

    // ===================================================================== HUD
    TextMesh MakeText(float size, Color c, TextAnchor anchor)
    {
        var t = new GameObject("T").AddComponent<TextMesh>();
        t.fontSize = 96; t.characterSize = size; t.color = c; t.anchor = anchor;
        t.alignment = TextAlignment.Center;
        t.transform.SetParent(cam, false);
        t.transform.localRotation = Quaternion.identity;
        return t;
    }

    void BuildHud()
    {
        hudScore   = MakeText(0.085f, Color.white, TextAnchor.UpperLeft);
        hudBest    = MakeText(0.052f, new Color(1f, 0.92f, 0.7f), TextAnchor.UpperRight);
        hudLevel   = MakeText(0.052f, new Color(0.6f, 0.95f, 1f), TextAnchor.UpperRight);
        hudBombs   = MakeText(0.075f, new Color(1f, 0.6f, 0.3f), TextAnchor.LowerLeft);
        hudCores   = MakeText(0.06f, new Color(1f, 0.85f, 0.25f), TextAnchor.LowerRight);
        hudHint    = MakeText(0.052f, new Color(1f, 1f, 0.92f), TextAnchor.MiddleCenter);
        comboText  = MakeText(0.11f, new Color(1f, 0.6f, 0.2f), TextAnchor.MiddleCenter);
        bannerText = MakeText(0.13f, Color.white, TextAnchor.MiddleCenter);
        dbg        = MakeText(0.04f, new Color(0.7f, 1f, 0.7f), TextAnchor.LowerLeft);
        dbg.gameObject.SetActive(false);
        comboText.text = ""; bannerText.text = "";
        AdjustHud();
        hudHint.text = "DRAG BACK & RELEASE  (or ARROWS + SPACE)\nlob a bomb into the TNT";
    }

    void AdjustHud()
    {
        if (camComp == null) return;
        aspect = Mathf.Max(0.3f, camComp.aspect);
        halfH = HUD_Z * Mathf.Tan(camComp.fieldOfView * 0.5f * Mathf.Deg2Rad);
        halfW = halfH * aspect;
        hudScale = Mathf.Clamp(halfW / 6.0f, 0.16f, 1.3f);
        float ix = halfW * 0.95f, iy = halfH * 0.93f;

        hudScore.transform.localPosition   = new Vector3(-ix, iy, HUD_Z);                  hudScore.characterSize = 0.085f * hudScale;
        hudBest.transform.localPosition     = new Vector3( ix, iy, HUD_Z);                  hudBest.characterSize  = 0.052f * hudScale;
        hudLevel.transform.localPosition    = new Vector3( ix, iy - 0.32f * halfH, HUD_Z);  hudLevel.characterSize = 0.052f * hudScale;
        hudBombs.transform.localPosition    = new Vector3(-ix, -iy, HUD_Z);                 hudBombs.characterSize = 0.075f * hudScale;
        hudCores.transform.localPosition    = new Vector3( ix, -iy, HUD_Z);                 hudCores.characterSize = 0.06f  * hudScale;
        hudHint.transform.localPosition     = new Vector3(0f, iy * 0.55f, HUD_Z);           hudHint.characterSize  = 0.052f * hudScale;
        dbg.transform.localPosition         = new Vector3(-ix, -iy * 0.40f, HUD_Z);         dbg.characterSize      = 0.04f  * hudScale;
        comboText.transform.localPosition   = new Vector3(0f, halfH * 0.5f, HUD_Z);
        if (comboFlash <= 0f) comboText.characterSize = 0.11f * hudScale;
    }

    void RefreshHud()
    {
        if (hudScore) hudScore.text = "SCORE  " + score;
        if (hudBest)  hudBest.text  = "BEST  " + best;
        if (hudLevel) hudLevel.text = "LEVEL  " + level;
        if (hudBombs) hudBombs.text = "BOMBS  " + Mathf.Max(0, bombs);
        if (hudCores) hudCores.text = "CORES  " + coresRemaining;
    }

    void SetHudVisible(bool v)
    {
        hudScore.gameObject.SetActive(v);
        hudBest.gameObject.SetActive(v);
        hudLevel.gameObject.SetActive(v);
        hudBombs.gameObject.SetActive(v);
        hudCores.gameObject.SetActive(v);
    }

    void BuildDots()
    {
        for (int i = 0; i < DOT_COUNT; i++)
        {
            var d = Prim(PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.16f, dotMat, false);
            d.name = "dot"; d.SetActive(false);
            dots.Add(d.transform);
        }
    }

    // ===================================================================== level build
    void BuildLevel()
    {
        ClearBlocks();
        fuses.Clear();
        chain = 0;
        int numWalls = level >= 3 ? 2 : 1;
        bombs = (numWalls == 1 ? 3 : 4) + (level >= 6 ? 1 : 0);
        int wantCores = Mathf.Clamp(level + 1, 2, 5);
        // dense TNT early (big satisfying chains while you learn), thinning later so you must aim at clusters
        float tntChance = Mathf.Clamp(0.60f - level * 0.035f, 0.33f, 0.60f);
        int rows = Mathf.Clamp(3 + level, 4, 6);

        coresRemaining = 0;
        structTopY = 0.5f + (rows - 1) * 1.0f + 1.0f;

        if (numWalls == 1)
        {
            BuildWall(0f, 5, rows, tntChance, wantCores);
        }
        else
        {
            int left = wantCores / 2, right = wantCores - left;
            BuildWall(-3.2f, 3, rows, tntChance, left);
            BuildWall( 3.2f, 3, rows, tntChance, right);
        }

        RefreshHud();
        if (!started) hudHint.text = "DRAG BACK & RELEASE  (or ARROWS + SPACE)\nlob a bomb into the TNT";
    }

    void BuildWall(float xc, int cols, int rows, float tntChance, int wantCores)
    {
        int n = 2 * rows * cols;
        var pos = new Vector3[n];
        int[] type = new int[n];       // 0 crate, 1 tnt, 2 core
        int Idx(int dp, int r, int c) => dp * rows * cols + r * cols + c;

        for (int dp = 0; dp < 2; dp++)
        {
            float z = TOWER_Z + (dp == 0 ? -0.5f : 0.5f);
            for (int r = 0; r < rows; r++)
            {
                float y = 0.5f + r * 1.0f;
                for (int c = 0; c < cols; c++)
                {
                    float x = xc + (c - (cols - 1) * 0.5f) * 1.0f;
                    pos[Idx(dp, r, c)] = new Vector3(x, y, z);
                    type[Idx(dp, r, c)] = (Random.value < tntChance) ? 1 : 0;
                }
            }
        }

        // cores spread through the wall; each gets a guaranteed adjacent TNT so a blast that reaches
        // its neighbourhood will chain into it (but a poor shot elsewhere leaves it standing)
        int placed = 0, guard = 0;
        while (placed < wantCores && guard++ < 800)
        {
            int dp = Random.Range(0, 2), r = Random.Range(0, rows), c = Random.Range(0, cols);
            int i = Idx(dp, r, c);
            if (type[i] == 2) continue;
            type[i] = 2; placed++;

            // ensure at least one orthogonal neighbour is TNT
            bool hasTnt = false;
            var nb = new List<int>();
            void Consider(int dp2, int r2, int c2) {
                if (r2 < 0 || r2 >= rows || c2 < 0 || c2 >= cols) return;
                int j = Idx(dp2, r2, c2);
                if (type[j] == 1) hasTnt = true;
                else if (type[j] == 0) nb.Add(j);
            }
            Consider(dp, r - 1, c); Consider(dp, r + 1, c);
            Consider(dp, r, c - 1); Consider(dp, r, c + 1);
            Consider(1 - dp, r, c);
            if (!hasTnt && nb.Count > 0) type[nb[Random.Range(0, nb.Count)]] = 1;
        }

        for (int i = 0; i < n; i++)
            MakeBlock(pos[i], type[i]);
    }

    void MakeBlock(Vector3 pos, int type)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Cube);   // keeps BoxCollider (WebGL-safe)
        float sc = type == 2 ? 0.84f : 0.96f;
        g.transform.position = pos;
        g.transform.localScale = Vector3.one * sc;

        Material m;
        switch (type)
        {
            case 1:  m = tntMat; g.name = "tnt"; break;
            case 2:  m = (Random.value < 0.5f ? coreMat : coreCoolMat); g.name = "core"; break;
            case 3:  m = steelMat; g.name = "steel"; break;
            default: m = (Random.value < 0.5f ? crateMat : crateMat2); g.name = "crate"; break;
        }
        g.GetComponent<Renderer>().sharedMaterial = m;

        var rb = g.AddComponent<Rigidbody>();
        rb.mass = type == 3 ? 4.0f : (type == 2 ? 0.7f : 1.0f);
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.maxDepenetrationVelocity = 3f;
        rb.sleepThreshold = 0.06f;

        var pm = new PhysicsMaterial { dynamicFriction = 0.6f, staticFriction = 0.7f, bounciness = 0.03f,
            frictionCombine = PhysicsMaterialCombine.Average, bounceCombine = PhysicsMaterialCombine.Minimum };
        g.GetComponent<Collider>().material = pm;

        var b = g.AddComponent<DemoBlock>();
        b.Init(this, type, rb, g.GetComponent<MeshRenderer>());
        blocks.Add(b);
        rb.Sleep();

        if (type == 2) coresRemaining++;
    }

    void ClearBlocks()
    {
        foreach (var b in blocks) if (b) Destroy(b.gameObject);
        blocks.Clear();
    }

    // ===================================================================== input + aim
    void Update()
    {
        float dt = Time.deltaTime;
        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        bool down = Input.GetMouseButtonDown(0);
        bool held = Input.GetMouseButton(0);
        bool up = Input.GetMouseButtonUp(0);
        Vector2 ptr = Input.mousePosition;
        for (int i = 0; i < Input.touchCount; i++)
        {
            var t = Input.GetTouch(i);
            if (t.phase == TouchPhase.Began) { down = true; ptr = t.position; }
            if (t.phase == TouchPhase.Moved || t.phase == TouchPhase.Stationary) { held = true; ptr = t.position; }
            if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled) { up = true; ptr = t.position; }
        }

        if (down) { attract = false; started = true; if (hudHint) hudHint.text = ""; }

        switch (state)
        {
            case State.Idle:   HandleAimInput(down, held, up, ptr); HandleKeyboardAim(dt); break;
            case State.Flying: break;
            case State.Cleared:
                clearTimer -= dt;
                if (clearTimer <= 0f) { level++; BuildLevel(); ReturnToIdle(); bannerText.text = ""; }
                break;
            case State.GameOver:
                if (down || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return)
                    || Input.GetKeyDown(KeyCode.R)) RestartGame();
                break;
        }

        if (attract && state == State.Idle && !bombActive)
        {
            attractTimer -= dt;
            if (attractTimer <= 0f) { AttractShoot(); attractTimer = 2.6f; }
        }

        TickFuses(dt);
        UpdateShotResolution(dt);
        CullBlocks();
        UpdateCamera(dt);
        UpdatePouch(dt);
        TickHud(dt);
        if (chain > 0 && state != State.Flying) { comboTimer -= dt; if (comboTimer <= 0f) EndChainDisplay(); }
        if (showDbg) UpdateDbg();
    }

    void HandleAimInput(bool down, bool held, bool up, Vector2 ptr)
    {
        if (down) { aiming = true; dragStart = ptr; }
        if (aiming && (held || up))
        {
            Vector2 d = ptr - dragStart;
            float back = Mathf.Clamp(-d.y, 0f, MAXDRAG);
            float side = Mathf.Clamp(d.x, -MAXDRAG, MAXDRAG);
            float power01 = back / MAXDRAG;
            float yawDeg = (side / MAXDRAG) * MAXYAW;
            lastSpeed01 = power01; lastYaw = yawDeg;
            lastVel = LaunchVel(power01, yawDeg);

            Vector3 pull = new Vector3(side / MAXDRAG * 0.9f, -power01 * 0.9f, -power01 * 1.1f);
            pouch.position = pouchRest + pull;
            UpdateBands();

            if (power01 > 0.06f) ShowPreview(lastVel); else HidePreview();

            if (up)
            {
                aiming = false;
                if (power01 > 0.08f) Launch(lastVel);
                else { pouch.position = pouchRest; UpdateBands(); HidePreview(); }
            }
        }
    }

    // keyboard control scheme (arrows / WASD aim & charge, Space/Enter to fire) — desktop-friendly & QA-verifiable
    void HandleKeyboardAim(float dt)
    {
        if (aiming) return;   // mouse drag takes priority while held
        bool steer = false;
        // discrete step on each press (crisp + QA-friendly) plus continuous while held (smooth for humans)
        if (Input.GetKeyDown(KeyCode.LeftArrow)  || Input.GetKeyDown(KeyCode.A)) { kbYaw -= 9f; steer = true; }
        if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D)) { kbYaw += 9f; steer = true; }
        if (Input.GetKeyDown(KeyCode.UpArrow)    || Input.GetKeyDown(KeyCode.W)) { kbPower += 0.12f; steer = true; }
        if (Input.GetKeyDown(KeyCode.DownArrow)  || Input.GetKeyDown(KeyCode.S)) { kbPower -= 0.12f; steer = true; }
        if (Input.GetKey(KeyCode.LeftArrow)  || Input.GetKey(KeyCode.A)) { kbYaw -= 45f * dt; steer = true; }
        if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) { kbYaw += 45f * dt; steer = true; }
        if (Input.GetKey(KeyCode.UpArrow)    || Input.GetKey(KeyCode.W)) { kbPower += 0.45f * dt; steer = true; }
        if (Input.GetKey(KeyCode.DownArrow)  || Input.GetKey(KeyCode.S)) { kbPower -= 0.45f * dt; steer = true; }
        kbYaw = Mathf.Clamp(kbYaw, -MAXYAW, MAXYAW);
        kbPower = Mathf.Clamp(kbPower, 0.12f, 1f);

        if (steer) { attract = false; started = true; kbActive = true; if (hudHint) hudHint.text = ""; }

        if (kbActive)
        {
            lastSpeed01 = kbPower; lastYaw = kbYaw;
            lastVel = LaunchVel(kbPower, kbYaw);
            Vector3 pull = new Vector3(kbYaw / MAXYAW * 0.9f, -kbPower * 0.9f, -kbPower * 1.1f);
            pouch.position = pouchRest + pull;
            UpdateBands();
            ShowPreview(lastVel);
        }

        if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return))
        {
            attract = false; started = true; kbActive = false;
            if (hudHint) hudHint.text = "";
            Launch(LaunchVel(kbPower, kbYaw));
        }
    }

    Vector3 LaunchVel(float power01, float yawDeg)
    {
        float speed = Mathf.Lerp(MINSPEED, MAXSPEED, power01);
        float pitch = Mathf.Lerp(36f, 20f, power01);
        Vector3 dir = Quaternion.Euler(-pitch, yawDeg, 0f) * Vector3.forward;
        return dir * speed;
    }

    void ShowPreview(Vector3 vel)
    {
        Vector3 p = pouchRest; Vector3 v = vel; float h = 0.05f;
        for (int i = 0; i < dots.Count; i++)
        {
            for (int s = 0; s < 4; s++) { p += v * h; v += Physics.gravity * h; }
            var d = dots[i];
            if (p.y < -1f) { d.gameObject.SetActive(false); continue; }
            d.gameObject.SetActive(true);
            d.position = p;
            float f = i / (float)dots.Count;
            d.localScale = Vector3.one * Mathf.Lerp(0.30f, 0.14f, f);
            d.GetComponent<Renderer>().sharedMaterial = f > 0.6f ? dotMatFar : dotMat;
        }
    }

    void HidePreview() { foreach (var d in dots) d.gameObject.SetActive(false); }

    void Launch(Vector3 vel)
    {
        var g = GameObject.CreatePrimitive(PrimitiveType.Sphere);   // keeps SphereCollider
        g.name = "Bomb";
        g.transform.position = pouchRest;
        g.transform.localScale = Vector3.one * 0.78f;
        g.GetComponent<Renderer>().sharedMaterial = bombMat;
        var core = Prim(PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.7f, bombCore, false);
        core.transform.SetParent(g.transform, false);
        // a tiny fuse spark on top
        var spark = Prim(PrimitiveType.Sphere, new Vector3(0f, 0.55f, 0f), Vector3.one * 0.22f, tntPrimedMat, false);
        spark.transform.SetParent(g.transform, false);

        var rb = g.AddComponent<Rigidbody>();
        rb.mass = 8f;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        rb.linearVelocity = vel;

        activeBomb = g.AddComponent<Bomb>();
        activeBomb.Init(this);
        bombActive = true;

        if (!attract) bombs--;
        chain = 0;
        if (bannerText) bannerText.text = "";   // clear lingering float before the next shot
        state = State.Flying;
        shotTimer = 0f;
        lastEventTime = Time.time;
        HidePreview();
        pouch.gameObject.SetActive(false);
        Juice.Blip(300f + lastSpeed01 * 220f, 0.09f, 0.45f);
        Juice.Shake(0.12f);
        RefreshHud();
    }

    void AttractShoot()
    {
        float power = 0.55f; float yaw = Random.Range(-6f, 6f);
        // bias toward whichever wall still has cores
        Vector3 target = NearestCorePos();
        if (target.x < -1f) yaw = Random.Range(-26f, -14f);
        else if (target.x > 1f) yaw = Random.Range(14f, 26f);
        for (float p = 0.34f; p <= 0.9f; p += 0.04f)
            if (ArcHitsStructure(LaunchVel(p, yaw))) { power = p; break; }
        lastSpeed01 = power;
        Launch(LaunchVel(power, yaw));
    }

    Vector3 NearestCorePos()
    {
        Vector3 best = new Vector3(0f, 2f, TOWER_Z); float bd = 1e9f;
        foreach (var b in blocks) if (b != null && b.type == 2)
        {
            float d = b.transform.position.z;
            if (d < bd) { bd = d; best = b.transform.position; }
        }
        return best;
    }

    bool ArcHitsStructure(Vector3 v)
    {
        Vector3 p = pouchRest; float h = 0.02f;
        for (int i = 0; i < 380; i++)
        {
            p += v * h; v += Physics.gravity * h;
            if (p.z > TOWER_Z - 1.4f && p.z < TOWER_Z + 1.4f && p.y > 0.25f && p.y < structTopY && Mathf.Abs(p.x) < 6f)
                return true;
            if (p.y < -1f) break;
        }
        return false;
    }

    // ===================================================================== explosions & chain
    public void BombDetonate(Bomb b, Vector3 pos)
    {
        if (activeBomb == b) { activeBomb = null; bombActive = false; }
        if (b != null) Destroy(b.gameObject);
        Detonate(pos, BOMB_R, BOMB_F);
    }

    void Detonate(Vector3 pos, float radius, float force)
    {
        chain++;
        dbgDetons++;
        lastEventTime = Time.time;
        float forceR = radius * 1.45f;

        SpawnBlast(pos, radius);
        Juice.Shake(Mathf.Min(0.5f, 0.16f + chain * 0.02f));
        Juice.Blip(180f + Mathf.Min(chain, 16) * 28f, 0.07f, 0.34f);

        int detScore = 0;
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            var bk = blocks[i];
            if (bk == null) { blocks.RemoveAt(i); continue; }
            float d = Vector3.Distance(bk.transform.position, pos);
            if (d > forceR) continue;

            if (d <= radius)
            {
                if (bk.type == 1)        // TNT -> prime the chain (don't shove; it detonates)
                {
                    PrimeTnt(bk);
                    continue;
                }
                if (bk.type == 2)        // CORE -> destroyed
                {
                    blocks.RemoveAt(i);
                    PopCore(bk);
                    continue;
                }
                if (bk.type == 0)        // CRATE -> shatter
                {
                    blocks.RemoveAt(i);
                    DestroyCrate(bk);
                    detScore += 10;
                    continue;
                }
            }
            // steel & anything in outer ring -> just get flung
            if (bk.rb != null)
            {
                bk.rb.WakeUp();
                bk.rb.AddExplosionForce(force, pos, forceR, 0.5f, ForceMode.Impulse);
            }
        }

        if (chain >= 2)
        {
            dbgChains = Mathf.Max(dbgChains, chain);
            if (chain > bestChain) { bestChain = chain; PlayerPrefs.SetInt("chainblast_bestchain", bestChain); }
            comboText.text = "CHAIN  ×" + chain;
            comboFlash = 1f;
            comboText.color = chain >= 8 ? new Color(1f, 0.35f, 0.25f)
                            : chain >= 4 ? new Color(1f, 0.6f, 0.2f)
                                         : new Color(1f, 0.8f, 0.3f);
            comboTimer = 2.2f;
            detScore += 40 * chain;     // escalating reward for longer cascades
        }
        score += detScore;
        RefreshHud();
        if (coresRemaining <= 0 && (state == State.Flying || state == State.Idle)) { /* resolved after cascade */ }
    }

    void PrimeTnt(DemoBlock b)
    {
        if (b == null || b.primed || b.dead) return;
        b.primed = true;
        if (b.mr != null) b.mr.sharedMaterial = tntPrimedMat;
        fuses.Add(new Fuse { tnt = b, timer = Random.Range(0.07f, 0.15f) });
    }

    void TickFuses(float dt)
    {
        for (int i = fuses.Count - 1; i >= 0; i--)
        {
            fuses[i].timer -= dt;
            if (fuses[i].timer <= 0f)
            {
                var b = fuses[i].tnt;
                fuses.RemoveAt(i);
                if (b != null && !b.dead)
                {
                    b.dead = true;
                    Vector3 p = b.transform.position;
                    blocks.Remove(b);
                    Destroy(b.gameObject);
                    Detonate(p, TNT_R, TNT_F);    // may prime more TNT -> cascade continues next frame
                }
            }
        }
    }

    void DestroyCrate(DemoBlock b)
    {
        if (b == null || b.dead) return;
        b.dead = true;
        Vector3 wp = b.transform.position;
        Color c = b.mr != null ? b.mr.sharedMaterial.color : new Color(0.8f, 0.55f, 0.3f);
        Juice.Pop(wp, c, 6);
        Destroy(b.gameObject);
    }

    void PopCore(DemoBlock b)
    {
        if (b == null || b.dead) return;
        b.dead = true;
        coresRemaining = Mathf.Max(0, coresRemaining - 1);
        Vector3 wp = b.transform.position;
        int gain = 250 + 50 * Mathf.Max(1, chain);
        score += gain;
        Juice.Score(wp);
        Juice.Pop(wp, new Color(1f, 0.85f, 0.3f), 16);
        Juice.Pop(wp, new Color(0.4f, 1f, 0.9f), 8);
        Juice.Shake(0.28f);
        Juice.Blip(640f + Mathf.Min(chain, 14) * 55f, 0.09f, 0.42f);
        FloatText("CORE +" + gain, new Color(1f, 0.85f, 0.3f));
        Destroy(b.gameObject);
        RefreshHud();
    }

    void SpawnBlast(Vector3 pos, float r)
    {
        var sh = Shader.Find("Sprites/Default"); if (sh == null) sh = Shader.Find("Unlit/Color");
        var g = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        var col = g.GetComponent<Collider>(); if (col) Destroy(col);
        g.transform.position = pos; g.transform.localScale = Vector3.one * 0.6f;
        var mr = g.GetComponent<MeshRenderer>(); mr.material = new Material(sh) { color = new Color(1f, 0.55f, 0.12f, 0.8f) };
        g.AddComponent<BlastFx>().Init(r * 1.9f, mr, 0.36f);

        var c2 = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        var col2 = c2.GetComponent<Collider>(); if (col2) Destroy(col2);
        c2.transform.position = pos; c2.transform.localScale = Vector3.one * 0.5f;
        var cmr = c2.GetComponent<MeshRenderer>(); cmr.material = new Material(sh) { color = new Color(1f, 0.97f, 0.78f, 0.95f) };
        c2.AddComponent<BlastFx>().Init(r * 1.05f, cmr, 0.22f);

        Juice.Pop(pos, new Color(1f, 0.6f, 0.18f), 10);
    }

    // ===================================================================== shot resolution
    void UpdateShotResolution(float dt)
    {
        if (state != State.Flying) return;
        shotTimer += dt;
        bool quiet = !bombActive && fuses.Count == 0 && (Time.time - lastEventTime) > 1.0f;
        if (quiet || shotTimer > 7f)
            OnShotResolved();
    }

    void OnShotResolved()
    {
        if (state != State.Flying) return;
        pouch.gameObject.SetActive(true);
        pouch.position = pouchRest; UpdateBands();

        if (coresRemaining <= 0) { LevelClear(); return; }
        if (bombs <= 0)          { GameOver();  return; }
        if (bannerText) bannerText.text = "";   // clear any lingering "CORE +XXX" float
        state = State.Idle;
    }

    void ReturnToIdle() { state = State.Idle; pouch.gameObject.SetActive(true); pouch.position = pouchRest; UpdateBands(); }

    void EndChainDisplay() { if (comboText) comboText.text = ""; }

    void LevelClear()
    {
        state = State.Cleared;
        int bonus = 500 + Mathf.Max(0, bombs) * 300;
        score += bonus;
        if (score > best) { best = score; PlayerPrefs.SetInt("chainblast_best", best); PlayerPrefs.Save(); }
        Juice.Score(new Vector3(0, 3f, TOWER_Z));
        Juice.Shake(0.4f);
        bannerText.transform.localPosition = new Vector3(0, 0.2f * halfH, HUD_Z);
        bannerText.characterSize = 0.1f * hudScale; bannerText.color = new Color(0.5f, 1f, 0.7f);
        bannerText.text = "FORTRESS DOWN!\n+" + bonus + " BONUS";
        RefreshHud();
        clearTimer = 2.0f;
    }

    void GameOver()
    {
        state = State.GameOver;
        bool nb = score >= best;
        if (score > best) { best = score; PlayerPrefs.SetInt("chainblast_best", best); PlayerPrefs.Save(); }
        Juice.Lose();
        hudHint.gameObject.SetActive(false);
        comboText.text = "";
        SetHudVisible(false);
        bannerText.transform.localPosition = new Vector3(0, 0, HUD_Z);
        bannerText.characterSize = 0.082f * hudScale; bannerText.color = Color.white;
        bannerText.text = "OUT OF BOMBS\n\nSCORE  " + score + (nb ? "\nNEW BEST!" : "\nBEST  " + best)
                        + "\nREACHED LEVEL " + level + "\nBEST CHAIN  ×" + bestChain
                        + "\n\nTAP TO PLAY AGAIN";
    }

    void RestartGame()
    {
        bannerText.text = ""; comboText.text = ""; chain = 0;
        hudHint.gameObject.SetActive(true); hudHint.text = "";
        SetHudVisible(true);
        level = 1; score = 0;
        BuildLevel(); ReturnToIdle();
    }

    void CullBlocks()
    {
        for (int i = blocks.Count - 1; i >= 0; i--)
        {
            var b = blocks[i];
            if (b == null) { blocks.RemoveAt(i); continue; }
            Vector3 p = b.transform.position;
            // gone for good: fell into the void, flew off the sides, or got blasted into the near
            // third of the arena toward the launcher (structures live at z~5-6.5, so this is stray rubble)
            if (p.y < KILL_Y || Mathf.Abs(p.x) > 8.5f || p.z < 1.5f)
            {
                blocks.RemoveAt(i);
                if (b.type == 2 && !b.dead) { PopCore(b); }   // a core dislodged off the fortress still counts
                else Destroy(b.gameObject);
            }
        }
    }

    // ===================================================================== camera / pouch / hud tick
    void UpdateCamera(float dt)
    {
        if (cam == null) return;
        Vector3 look = new Vector3(0f, 2.6f, TOWER_Z);
        // aspect-adaptive: narrow (portrait) screens pull the camera back & up so both fortresses stay in frame
        float pull = aspect < 1.45f ? Mathf.Lerp(0f, 10f, Mathf.InverseLerp(1.45f, 0.45f, aspect)) : 0f;
        Vector3 wantPos = new Vector3(0f, 6.6f + pull * 0.45f, -12.0f - pull);

        if (state == State.Flying && activeBomb != null)
        {
            Vector3 bp = activeBomb.transform.position;
            camFocus = Vector3.Lerp(camFocus, new Vector3(bp.x * 0.5f, Mathf.Max(1.6f, bp.y), Mathf.Clamp(bp.z, -2f, TOWER_Z + 4f)), 0.5f);
            wantPos.x = Mathf.Clamp(bp.x * 0.22f, -3.5f, 3.5f);
            look = camFocus;
        }
        else if (state == State.Flying)   // cascade in progress (bomb gone)
        {
            look = Vector3.Lerp(camFocus, new Vector3(0f, 2.8f, TOWER_Z), 0.05f);
            camFocus = look;
        }

        cam.position = Vector3.Lerp(cam.position, wantPos, 1f - Mathf.Exp(-4f * dt));
        Quaternion q = Quaternion.LookRotation(look - cam.position, Vector3.up);
        cam.rotation = Quaternion.Slerp(cam.rotation, q, 1f - Mathf.Exp(-6f * dt));
        AdjustHud();
    }

    void UpdatePouch(float dt)
    {
        if (pouch == null || !pouch.gameObject.activeSelf) return;
        if (!aiming && state != State.Flying)
        {
            pouch.position = Vector3.Lerp(pouch.position, pouchRest, 1f - Mathf.Exp(-14f * dt));
            UpdateBands();
        }
    }

    void TickHud(float dt)
    {
        if (comboFlash > 0f)
        {
            comboFlash -= dt * 2.0f;
            if (comboText) comboText.characterSize = 0.11f * hudScale * (1f + Mathf.Max(0f, comboFlash) * 0.7f);
        }
        // only show the prompt when it won't collide with the CHAIN / banner text
        if (hudHint)
        {
            bool showHint = !started && state == State.Idle && chain == 0
                            && string.IsNullOrEmpty(bannerText.text) && string.IsNullOrEmpty(comboText.text);
            if (hudHint.gameObject.activeSelf != showHint) hudHint.gameObject.SetActive(showHint);
            if (showHint)
            {
                float a = 0.55f + 0.45f * Mathf.Sin(Time.time * 4f);
                hudHint.color = new Color(1f, 1f, 0.92f, a);
            }
        }
    }

    void FloatText(string s, Color c)
    {
        bannerText.transform.localPosition = new Vector3(0, -halfH * 0.35f, HUD_Z);
        bannerText.characterSize = 0.095f * hudScale;
        bannerText.text = s; bannerText.color = c;
    }

    void UpdateDbg()
    {
        Vector3 nz = Vector3.zero; float minz = 1e9f; string nname = "-";
        foreach (var b in blocks) if (b != null && b.transform.position.z < minz)
        { minz = b.transform.position.z; nz = b.transform.position; nname = b.name; }
        dbg.text = "near " + nname + string.Format(" ({0:0.0},{1:0.0},{2:0.0})\n", nz.x, nz.y, nz.z) + string.Format(
            "state {0}  lvl {1}  bombs {2}\nscore {3}  best {4}\nchain {5}  bestChain {6}  detons {7}\ncores {8}  blocks {9}  fuses {10}\nbomb {11}  pwr {12:0.00} yaw {13:0.0}\nfps {14:0}  asp {15:0.00}",
            state, level, bombs, score, best, chain, bestChain, dbgDetons, coresRemaining, blocks.Count, fuses.Count,
            bombActive ? 1 : 0, lastSpeed01, lastYaw,
            1f / Mathf.Max(0.0001f, Time.smoothDeltaTime), aspect);
    }

    // small helper struct for fuse timers
    class Fuse { public DemoBlock tnt; public float timer; }
}

// ---------------------------------------------------------------------------- a fortress block
public class DemoBlock : MonoBehaviour
{
    public ChainBlast game; public int type; public Rigidbody rb; public MeshRenderer mr;
    public bool dead, primed;
    public void Init(ChainBlast g, int t, Rigidbody r, MeshRenderer m) { game = g; type = t; rb = r; mr = m; }
}

// ---------------------------------------------------------------------------- the launched bomb
public class Bomb : MonoBehaviour
{
    ChainBlast game; Rigidbody rb; float age; bool done;
    public void Init(ChainBlast g) { game = g; rb = GetComponent<Rigidbody>(); }

    void Update()
    {
        age += Time.deltaTime;
        transform.Rotate(150f * Time.deltaTime, 90f * Time.deltaTime, 0f, Space.Self);
        if (!done && (transform.position.y < -3.5f || age > 4.8f))
        {
            done = true;
            game.BombDetonate(this, transform.position);
        }
    }

    void OnCollisionEnter(Collision c)
    {
        if (done) return;
        done = true;
        Vector3 p = c.contactCount > 0 ? c.GetContact(0).point : transform.position;
        game.BombDetonate(this, p);
    }
}

// ---------------------------------------------------------------------------- expanding blast flash
public class BlastFx : MonoBehaviour
{
    float age, life; float maxR; MeshRenderer mr; Color baseCol;
    public void Init(float r, MeshRenderer m, float lifeT) { maxR = r; mr = m; life = lifeT; baseCol = m != null ? m.material.color : Color.white; }
    void Update()
    {
        age += Time.deltaTime;
        float t = Mathf.Clamp01(age / life);
        float s = Mathf.Lerp(0.5f, maxR, Mathf.Sqrt(t));
        transform.localScale = Vector3.one * s;
        if (mr != null) { var c = baseCol; c.a = baseCol.a * (1f - t); mr.material.color = c; }
        if (age >= life) Destroy(gameObject);
    }
}

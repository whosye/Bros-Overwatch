using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// Kotel na drevene piliny v kotelne hlavni chaty (prizemi, prvni mistnost vpravo od vchodu). Kdo stoji u packy,
// muze ji na vyzvani klavesou R zatahnout (jednou za 'Cooldown' s pro vsechny): kotel na 'HeatSeconds' s
// prehreje horni patra chaty a vsem, kdo tam jsou (i tomu, kdo zatopil), ubere celkem 'TotalDamage' zivotu.
// Stav sdili MatchManager (MatchManagerBoiler.cs); tady je vzhled, vyzva a ovladani pro mistniho hrace.
public class Boiler : MonoBehaviour
{
    public const float Cooldown = 35f;
    public const float HeatSeconds = 10f;
    public const float TotalDamage = 60f;
    public const float UseDistance = 2.2f;
    // Ladeni: pri prehrati vypsat do konzole, kde hraci jsou, kdyz nikdo neni v horni oblasti.
    public const bool LogMisses = true;

    public Transform lever;          // kloub packy (otaci se kolem mistni osy z)
    public Light fireLight;          // plamen za dvirky
    public Light[] heatLights;       // oranzova svetla v hornich patrech (sviti jen pri prehrati)
    public Vector3 heatMin, heatMax; // oblast hornich pater (svet) - kde prehrati boli
    // Prehrati saha o patro vys nez heatMax ze sceny (at to jde poznat i nahore pod strechou).
    public const float ExtraHeight = 3f;
    public const float FloorHeight = 3f;
    public Vector3 HeatTop => heatMax + Vector3.up * ExtraHeight;

    const float LeverIdle = -30f, LeverPulled = 45f;
    public static readonly Color HeatColor = new Color(1f, 0.55f, 0.2f);

    public static Boiler Instance { get; private set; }

    // Mistni hrac stoji u packy a kotel je pripraven (R pak nenabiji zbran).
    public static bool LocalCanUse { get; private set; }
    // Text vyzvy pod zamerovacem (prazdny = nic).
    public static string PromptText { get; private set; } = "";

    readonly System.Collections.Generic.List<ParticleSystem> heatHaze = new System.Collections.Generic.List<ParticleSystem>();
    readonly System.Collections.Generic.List<Light> extraLights = new System.Collections.Generic.List<Light>();
    bool hazeBuilt;
    AudioSource roar;
    // Oranzove ztmaveni okraju obrazu, kdyz je mistni hrac v prehratych patrech.
    static UnityEngine.UI.RawImage heatVignette;
    static Texture2D vignetteTexture;
    float vignette;
    bool wasHeating;

    // Domovska poloha kotle a packy (jak je ve scene). Packa se jen otaci - kdyby ji neco posunulo nebo
    // prevesilo jinam (hlaseno: pri posledni casti utoku byla videt jinde v chate), vrati se zpet a zapise se to.
    Vector3 boilerHome;
    Transform leverParent;
    Vector3 leverHomeLocal;
    bool homeSet, driftLogged;

    void Awake() => RememberHome();

    void RememberHome()
    {
        if (homeSet || lever == null) return;
        homeSet = true;
        boilerHome = transform.position;
        leverParent = lever.parent;
        leverHomeLocal = lever.localPosition;
    }

    void KeepLeverHome()
    {
        if (!homeSet || lever == null) return;
        bool boilerMoved = (transform.position - boilerHome).sqrMagnitude > 0.0001f;
        bool leverMoved = lever.parent != leverParent || (lever.localPosition - leverHomeLocal).sqrMagnitude > 0.0001f;
        if (!boilerMoved && !leverMoved) return;
        if (!driftLogged)
        {
            driftLogged = true;
            Debug.LogWarning($"[Kotel] Packa/kotel se posunuly (kotel {boilerHome} -> {transform.position}, packa -> {lever.position}, " +
                $"rodic packy {(lever.parent != null ? lever.parent.name : "zadny")}) - vracim zpet.", this);
        }
        if (boilerMoved) transform.position = boilerHome;
        if (lever.parent != leverParent) lever.SetParent(leverParent, false);
        lever.localPosition = leverHomeLocal;
    }

    void OnEnable() => Instance = this;

    void OnDisable()
    {
        if (Instance == this) Instance = null;
        LocalCanUse = false;
        PromptText = "";
    }

    public Vector3 LeverPoint => lever != null ? lever.position : transform.position;

    // heatMin/heatMax jsou ve svete puvodniho Domasova - kopie mapy pro Tlacenici je posunuta o DomasovPushOrigin
    Vector3 zoneOffset;
    bool zoneOffsetSet;

    Vector3 ZoneOffset
    {
        get
        {
            if (zoneOffsetSet) return zoneOffset;
            zoneOffsetSet = true;
            for (var t = transform; t != null; t = t.parent)
                if (t.name == "Map_DomasovPush") { zoneOffset = MatchManager.DomasovPushOrigin; break; }
            return zoneOffset;
        }
    }

    public bool InHeatZone(Vector3 feet) => InZone(feet - ZoneOffset);

    bool InZone(Vector3 feet) =>
        feet.x >= heatMin.x && feet.x <= heatMax.x && feet.y >= heatMin.y && feet.y <= HeatTop.y && feet.z >= heatMin.z && feet.z <= heatMax.z;

    void Update()
    {
        using var perfScope = PerfMarkers.MapObjects.Auto();
        var match = MatchManager.Instance;
        bool live = match != null && match.IsSpawned;
        bool heating = live && match.BoilerHeating;
        // POTG / killcam: kotel a horko v patrech, jak byly v zaznamu (hrac, z jehoz pohledu se prehrava)
        bool shown = ReplayPlayer.Active ? ReplayPlayer.BoilerHeating : heating;

        UpdateLocalPlayer(match, live, heating);
        UpdateLook(shown);
        UpdateVignette(ReplayPlayer.Active ? shown : live && heating && !match.IsLobby);

        if (heating && !wasHeating) OnStarted();
        wasHeating = heating;
    }

    void UpdateLocalPlayer(MatchManager match, bool live, bool heating)
    {
        LocalCanUse = false;
        PromptText = "";
        if (!live || match.IsLobby || match.IsOver) return;

        var network = NetworkManager.Singleton;
        var local = network != null && network.LocalClient != null ? network.LocalClient.PlayerObject : null;
        if (local == null) return;
        var fpc = local.GetComponent<FirstPersonController>();
        if (fpc == null || fpc.IsDead || fpc.playerCamera == null) return;
        if (Vector3.Distance(fpc.playerCamera.transform.position, LeverPoint) > UseDistance) return;

        if (heating)
        {
            PromptText = "Kotel topí naplno";
            return;
        }
        float wait = match.BoilerCooldownLeft;
        if (wait > 0f)
        {
            PromptText = $"Kotel: znovu za {Mathf.CeilToInt(wait)} s";
            return;
        }

        LocalCanUse = true;
        PromptText = match.feederLoaded.Value ? "[R] Zatopit v kotli (podavač je plný pelet!)" : "[R] Zatopit v kotli";
        if (GameSettings.CursorLocked && !fpc.InputBlocked && Keyboard.current != null && Keyboard.current.rKey.wasPressedThisFrame)
            match.UseBoilerRpc();
    }

    // ---------------- vzhled ----------------

    void UpdateLook(bool heating)
    {
        KeepLeverHome();
        if (lever != null)
        {
            float z = lever.localEulerAngles.z;
            if (z > 180f) z -= 360f;
            z = Mathf.MoveTowards(z, heating ? LeverPulled : LeverIdle, Time.deltaTime * (heating ? 400f : 60f));
            lever.localRotation = Quaternion.Euler(0f, 0f, z);
        }

        float flicker = Mathf.PerlinNoise(Time.time * 7f, 0.3f);
        if (fireLight != null)
            fireLight.intensity = heating ? 3f + flicker * 2.5f : 0.5f + flicker * 0.3f;

        if (heatLights != null)
            foreach (var l in heatLights)
                FlickerHeat(l, heating);
        foreach (var l in extraLights)
            FlickerHeat(l, heating);

        foreach (var haze in heatHaze)
        {
            if (haze == null) continue;
            var emission = haze.emission;
            emission.rateOverTime = heating ? 150f : 0f;
        }
        if (roar != null)
        {
            roar.volume = Mathf.MoveTowards(roar.volume, heating ? 0.9f * GameSettings.EffectsVolume : 0f, Time.deltaTime * 0.8f);
            if (!heating && roar.volume <= 0.001f && roar.isPlaying) roar.Stop();
        }
    }

    static void FlickerHeat(Light l, bool heating)
    {
        if (l == null) return;
        if (l.enabled != heating) l.enabled = heating;
        if (heating) l.intensity = 2.4f + Mathf.PerlinNoise(Time.time * 2.5f, l.transform.position.x) * 2f;
    }

    // Mistni hrac v prehratych patrech: okraje obrazu pulzuji do oranzova.
    void UpdateVignette(bool heating)
    {
        bool inside = false;
        if (heating && ReplayPlayer.Active)
            inside = ReplayPlayer.PovFeet(out var feet) && InHeatZone(feet);
        else if (heating)
        {
            var network = NetworkManager.Singleton;
            var local = network != null && network.LocalClient != null ? network.LocalClient.PlayerObject : null;
            var fpc = local != null ? local.GetComponent<FirstPersonController>() : null;
            inside = fpc != null && !fpc.IsDead && InHeatZone(local.transform.position);
        }
        vignette = Mathf.MoveTowards(vignette, inside ? 1f : 0f, Time.deltaTime * (inside ? 2.5f : 1.2f));
        if (vignette <= 0.001f)
        {
            if (heatVignette != null && heatVignette.enabled) heatVignette.enabled = false;
            return;
        }
        if (heatVignette == null) BuildVignette();
        heatVignette.enabled = true;
        float pulse = 0.75f + 0.25f * Mathf.Sin(Time.time * 5f);
        var c = HeatColor;
        c.a = vignette * pulse * 0.8f;
        heatVignette.color = c;
    }

    static void BuildVignette()
    {
        var canvasObject = new GameObject("KotelHorkoObraz");
        DontDestroyOnLoad(canvasObject);
        var canvas = canvasObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = -10;   // pod HUD
        var imageObject = new GameObject("Okraje", typeof(RectTransform));
        imageObject.transform.SetParent(canvasObject.transform, false);
        var rect = (RectTransform)imageObject.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        heatVignette = imageObject.AddComponent<UnityEngine.UI.RawImage>();
        heatVignette.raycastTarget = false;
        if (vignetteTexture == null)
        {
            const int size = 128;
            vignetteTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "KotelOkraje" };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f) / size * 2f - 1f, dy = (y + 0.5f) / size * 2f - 1f;
                float d = Mathf.Sqrt(dx * dx + dy * dy) / 1.414f;
                float a = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 1f, d));
                pixels[y * size + x] = new Color(1f, 1f, 1f, a);
            }
            vignetteTexture.SetPixels32(pixels);
            vignetteTexture.Apply(false, true);
        }
        heatVignette.texture = vignetteTexture;
    }

    void OnStarted()
    {
        if (lever != null) Debug.Log($"[Kotel] Zatopeno - packa je na {lever.position}, kotel na {transform.position}.", this);
        ProceduralSfx.Play(ProceduralSfx.Explosion, LeverPoint, 0.45f);
        ProceduralSfx.Play(ProceduralSfx.Reload, LeverPoint, 0.9f);
        // (oznameni dostane jen ten, kdo zatopil - MatchManager.BoilerLitClientRpc)

        if (!hazeBuilt) BuildHaze();
        if (roar == null)
        {
            // huceni ohne: zpomalene huceni vody
            roar = gameObject.AddComponent<AudioSource>();
            roar.clip = CollectedAudioBank.Pick("world_boiler_fire", ProceduralSfx.WaterRush);
            roar.loop = true;
            roar.pitch = roar.clip == ProceduralSfx.WaterRush ? 0.35f : 1f;
            roar.spatialBlend = 1f;
            roar.rolloffMode = AudioRolloffMode.Linear;
            roar.minDistance = 4f;
            roar.maxDistance = 22f;
            roar.dopplerLevel = 0f;
            roar.volume = 0f;
        }
        roar.transform.position = LeverPoint;
        if (!roar.isPlaying) roar.Play();
    }

    // Tetelici se horko nad podlahou kazdeho prehrateho patra + svetla o patro vys nad nejvyssimi svetly ze sceny.
    void BuildHaze()
    {
        hazeBuilt = true;
        for (float y = heatMin.y; y < HeatTop.y - 1f; y += FloorHeight)
            heatHaze.Add(BuildHazeLayer(y));

        if (heatLights == null) return;
        float highest = float.MinValue;
        foreach (var l in heatLights)
            if (l != null) highest = Mathf.Max(highest, l.transform.position.y);
        foreach (var l in heatLights)
        {
            if (l == null || l.transform.position.y < highest - 0.1f) continue;
            var copy = Instantiate(l.gameObject, l.transform.parent);
            copy.name = l.name + "_PatroVys";
            copy.transform.position = l.transform.position + Vector3.up * ExtraHeight;
            extraLights.Add(copy.GetComponent<Light>());
        }
    }

    ParticleSystem BuildHazeLayer(float floorY)
    {
        var go = new GameObject("FX_Horko");
        go.transform.SetParent(transform, false);
        go.transform.SetPositionAndRotation(ZoneOffset + new Vector3((heatMin.x + heatMax.x) * 0.5f, floorY + 0.6f, (heatMin.z + heatMax.z) * 0.5f),
            Quaternion.Euler(-90f, 0f, 0f));
        var heatHaze = go.AddComponent<ParticleSystem>();
        heatHaze.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = heatHaze.main;
        main.loop = true;
        main.startLifetime = new ParticleSystem.MinMaxCurve(1.2f, 2.2f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0.3f, 0.9f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.5f, 1.4f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.6f, 0.25f, 0.26f), new Color(1f, 0.35f, 0.1f, 0.4f));
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 600;
        var emission = heatHaze.emission;
        emission.rateOverTime = 0f;
        var shape = heatHaze.shape;
        shape.shapeType = ParticleSystemShapeType.Box;
        shape.scale = new Vector3(heatMax.x - heatMin.x - 1f, heatMax.z - heatMin.z - 1f, 0.1f);
        var fade = heatHaze.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.3f), new GradientAlphaKey(0f, 1f) });
        fade.color = gradient;
        go.GetComponent<ParticleSystemRenderer>().material = Fx.ParticleMaterial;
        heatHaze.Play();
        return heatHaze;
    }
}

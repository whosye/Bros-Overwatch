using System.Collections.Generic;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

// Prubezny zaznam pro "play of the game" (jen u sebe, pro vlastni pohled): 30x za sekundu stav sveta
// (vsichni hraci, vlastni kamera a HUD, obecne zachycene efekty) a mezi tim udalosti z ReplayLog.
// Drzi se poslednich RingSeconds; PotgRecorder si z nej po akci odlozi klip.
public class ReplayCapture : MonoBehaviour
{
    public const float RingSeconds = 25.5f;   // (delsi klip, kdyz akce zacala dlouhou hlaskou ultimatky)
    const float FrameInterval = 1f / 30f;
    const int MaxNodes = 96;   // (Mirkova smrst s hlavou ma 65 uzlu)
    const int MaxObjects = 96;

    public static ReplayCapture Local { get; private set; }

    PlayerHero hero;
    FirstPersonController fpc;
    WeaponShooting shooting;
    Health health;

    readonly List<ReplayFrame> frames = new List<ReplayFrame>();
    readonly List<ReplayEvent> events = new List<ReplayEvent>();
    readonly Dictionary<int, ReplayObjectTemplate> templates = new Dictionary<int, ReplayObjectTemplate>();
    float nextFrame;

    // obecne zachycene efekty
    class Tracked
    {
        public int id;
        public Transform[] nodes;
        public LineRenderer[] lines;
        public Light[] lights;
    }

    readonly Dictionary<GameObject, Tracked> tracked = new Dictionary<GameObject, Tracked>();
    readonly HashSet<GameObject> baseline = new HashSet<GameObject>();
    readonly HashSet<GameObject> rejected = new HashSet<GameObject>();
    readonly List<GameObject> roots = new List<GameObject>();
    static int nextTemplateId = 1;
    float nextPrune;

    // hraci
    readonly List<PlayerHero> players = new List<PlayerHero>();
    float nextPlayerRefresh;
    readonly List<PlayerHero.AbilitySlot> slotBuffer = new List<PlayerHero.AbilitySlot>();

    public bool IsRecording { get; private set; }

    void Awake()
    {
        hero = GetComponent<PlayerHero>();
        fpc = GetComponent<FirstPersonController>();
        shooting = GetComponent<WeaponShooting>();
        health = GetComponent<Health>();
    }

    void OnEnable()
    {
        Local = this;
        MarkBaseline();
    }

    void OnDisable()
    {
        if (Local == this)
            Local = null;
    }

    // Co uz ve scene je (mapa, systemy), se nezaznamenava.
    void MarkBaseline()
    {
        baseline.Clear();
        SceneManager.GetActiveScene().GetRootGameObjects(roots);
        foreach (var root in roots)
            baseline.Add(root);
    }

    // Po konci zapasu se jeste chvili nahrava: posledni zabiti (casto to nejlepsi) ukonci zapas hned,
    // a jeho efekty (vybuch, sloup svetla...) by jinak v zaznamu chybely. Play of the game zacina az po 3,5 s.
    const float AfterMatchSeconds = 3f;
    float matchOverSince = -1f;

    bool ShouldRecord()
    {
        var match = MatchManager.Instance;
        if (match == null || match.IsLobby) return false;
        if (!match.IsOver) matchOverSince = -1f;
        else if (matchOverSince < 0f) matchOverSince = Time.unscaledTime;
        bool overGrace = match.IsOver && Time.unscaledTime - matchOverSince < AfterMatchSeconds;
        return (!match.IsOver || overGrace) && hero != null && hero.IsSpawned && BotBrain.IsLocalHuman(hero)
            && !hero.IsJoining && hero.Hero != null && !ReplayPlayer.Active;
    }

    // Chvili po zacatku nahravani v zapase si prehravac predpocita index materialu (prvni killcam bez ~0,4 s zaseku).
    // Jednou za zapas (v lobby se zapomene - novy zapas doplni, co mezitim pribylo).
    const float WarmReplayAfter = 4f;
    float recordingSince = -1f;
    bool replayIndexWarmed;

    void WarmReplayIndex()
    {
        var match = MatchManager.Instance;
        if (match != null && match.IsLobby) replayIndexWarmed = false;
        if (!IsRecording)
        {
            recordingSince = -1f;
            return;
        }
        if (recordingSince < 0f) recordingSince = Time.unscaledTime;
        if (replayIndexWarmed || Time.unscaledTime - recordingSince < WarmReplayAfter) return;
        replayIndexWarmed = true;
        ReplayPlayer.Prewarm();
    }

    public void Clear()
    {
        frames.Clear();
        events.Clear();
        templates.Clear();
        tracked.Clear();
        rejected.Clear();
    }

    public void AddEvent(ReplayEvent e)
    {
        if (!IsRecording) return;
        e.time = Time.unscaledTime;
        events.Add(e);
    }

    void LateUpdate()
    {
        using var perfScope = PerfMarkers.CaptureRecord.Auto();
        IsRecording = ShouldRecord();
        WarmReplayIndex();
        if (!IsRecording || Time.unscaledTime < nextFrame) return;
        nextFrame = Time.unscaledTime + FrameInterval;

        var frame = new ReplayFrame { time = Time.unscaledTime };
        RecordPlayers(frame);
        RecordView(frame);
        RecordObjects(frame);
        frames.Add(frame);

        // Starsi nez RingSeconds pryc.
        float oldest = Time.unscaledTime - RingSeconds;
        int dropFrames = 0;
        while (dropFrames < frames.Count && frames[dropFrames].time < oldest) dropFrames++;
        if (dropFrames > 0) frames.RemoveRange(0, dropFrames);
        int dropEvents = 0;
        while (dropEvents < events.Count && events[dropEvents].time < oldest) dropEvents++;
        if (dropEvents > 0) events.RemoveRange(0, dropEvents);
    }

    // ---------------- hraci ----------------

    void RecordPlayers(ReplayFrame frame)
    {
        if (Time.unscaledTime >= nextPlayerRefresh)
        {
            nextPlayerRefresh = Time.unscaledTime + 1f;
            players.Clear();
            players.AddRange(PlayerHero.Spawned);
        }

        var list = new List<ReplayPlayerSnap>();
        foreach (var p in players)
        {
            if (p == null || !p.IsSpawned || p.Hero == null || p.IsJoining) continue;

            var h = p.GetComponent<Health>();
            var team = p.GetComponent<PlayerTeam>();
            var rush = p.GetComponent<RushAbility>();
            var block = p.GetComponent<BlockAbility>();
            var bow = p.GetComponent<WeaponShooting>();

            byte flags = 0;
            if (h != null && h.currentHealth.Value > 0f) flags |= ReplayPlayerSnap.Alive;
            if (rush != null && rush.enabled && rush.IsSpawned && rush.IsRushing) flags |= ReplayPlayerSnap.Rushing;
            if (block != null && block.enabled && block.IsBlocking) flags |= ReplayPlayerSnap.Blocking;
            if (p.IsBoosted) flags |= ReplayPlayerSnap.Boosted;
            if (p.revealed.Value) flags |= ReplayPlayerSnap.Revealed;
            var ezekiel = p.GetComponent<EzekielAbility>();
            bool preaching = ezekiel != null && ezekiel.IsSpawned && ezekiel.IsCasting;
            if (preaching) flags |= ReplayPlayerSnap.Preaching;
            var mover = p.GetComponent<FirstPersonController>();
            if (mover != null && mover.IsSpawned && mover.scoped.Value) flags |= ReplayPlayerSnap.Scoped;
            var visor = p.GetComponent<VisorAbility>();
            // Max: stinova forma a schovani v obeti (killcam a POTG je musi ukazat jako ve hre)
            ushort state = 0;
            var max = p.GetComponent<MaxAbility>();
            if (max != null && max.IsSpawned && max.ShadowFormActive) state |= ReplayPlayerSnap.StateShadow;
            if (p.IsHidden) state |= ReplayPlayerSnap.StateHidden;
            if (p.NetworkObjectId == MatchManager.RampageHolderId)
            {
                state |= ReplayPlayerSnap.StateRampage;
                if (MatchManager.RampageGolden) state |= ReplayPlayerSnap.StateRampageGold;
            }
            // Mosinova aura (noty a svetlo), nasazeny Prsten, Povin hnev v sekyrkach
            var bard = p.GetComponent<BardAbility>();
            if (bard != null && bard.AuraVisible)
            {
                state |= ReplayPlayerSnap.StateBardAura;
                if (bard.SpeedMode) state |= ReplayPlayerSnap.StateBardSpeed;
                if (bard.Amped) state |= ReplayPlayerSnap.StateBardAmped;
            }
            if (p.RingInvisible) state |= ReplayPlayerSnap.StateRing;
            byte rage = 0;
            if (block != null && block.HasCounter && block.IsSpawned)
            {
                rage = (byte)Mathf.RoundToInt(Mathf.Clamp01(block.Rage / BlockAbility.MaxRage) * 255f);
                if (block.CounterReady) state |= ReplayPlayerSnap.StateRageReady;
            }

            list.Add(new ReplayPlayerSnap
            {
                id = (int)p.NetworkObjectId,
                hero = (short)p.heroId.Value,
                team = (byte)(team != null ? team.teamId.Value : 0),
                position = p.transform.position,
                yaw = p.transform.eulerAngles.y,
                flags = flags,
                state = state,
                health = h != null ? h.currentHealth.Value : 0f,
                maxHealth = h != null ? h.maxHealth : 100f,
                charge = (byte)Mathf.RoundToInt(Mathf.Clamp01(bow != null ? bow.ChargeFraction : 0f) * 255f),
                rage = rage,
                slivovice = (byte)Mathf.Clamp(Mathf.CeilToInt(p.SlivoviceRemaining * 10f), 0, 255),
                visor = visor != null && visor.enabled && visor.IsSpawned && (visor.IsScanning || (visor.IsOwner && visor.IsActive)),
                holyAim = preaching && ezekiel.AimValid,
                holyPoint = preaching ? ezekiel.Aim : Vector3.zero,
                holyRadius = preaching ? ezekiel.Radius : 0f,
                holyProgress = preaching ? ezekiel.CastProgress : 0f,
            });
        }
        frame.players = list.ToArray();
    }

    // ---------------- vlastni pohled a HUD ----------------

    void RecordView(ReplayFrame frame)
    {
        var cam = fpc != null ? fpc.playerCamera : null;
        if (cam != null)
        {
            frame.cameraPosition = cam.transform.position;
            frame.cameraRotation = cam.transform.rotation;
            frame.fov = cam.fieldOfView;
        }
        frame.thirdPerson = fpc != null && fpc.ThirdPerson;
        frame.ultCasting = fpc != null && fpc.UltCasting;
        frame.ultWindup = fpc != null ? fpc.UltWindup : 0f;
        var block = GetComponent<BlockAbility>();
        frame.blocking = block != null && block.enabled && block.IsBlocking;
        frame.charge = shooting != null ? shooting.ChargeFraction : 0f;

        frame.hudHero = (short)hero.heroId.Value;
        var team = GetComponent<PlayerTeam>();
        frame.hudTeam = (byte)(team != null ? team.teamId.Value : 0);
        frame.health = health != null ? health.currentHealth.Value : 0f;
        frame.maxHealth = health != null ? health.maxHealth : 100f;
        if (shooting != null)
        {
            frame.ammo = (short)shooting.CurrentAmmo;
            frame.maxAmmo = (short)shooting.MaxAmmo;
            frame.reloading = shooting.IsReloading;
        }

        frame.locked = HudUI.LockFrame >= Time.frameCount - 1;
        frame.lockPoint = HudUI.LockPoint;

        var match = MatchManager.Instance;
        frame.pickupMask = match != null ? match.pickupMask.Value : ulong.MaxValue;
        bool spawnedMatch = match != null && match.IsSpawned;
        frame.ringCarried = spawnedMatch && match.HasRing(hero.NetworkObjectId);
        frame.ringWorn = spawnedMatch && match.WearsRing(hero.NetworkObjectId);
        frame.gollumChasing = frame.ringCarried && match.gollumActive.Value;
        frame.matchPoint = match != null && match.IsSpawned && match.IsAttackMode && !match.IsLobby ? (sbyte)match.pointIndex.Value : (sbyte)-1;
        frame.buffs = BuffUI.CaptureLive();
        frame.hasBlock = block != null && block.enabled && block.ability != null;
        if (frame.hasBlock)
        {
            frame.blockFraction = (byte)Mathf.RoundToInt(block.Fraction * 255f);
            frame.hasCounter = block.HasCounter;
            frame.rage = (byte)Mathf.RoundToInt(Mathf.Clamp01(block.Rage / BlockAbility.MaxRage) * 255f);
            frame.counterReady = block.CounterReady;
            frame.counterCooldown = block.CounterCooldownRemaining;
        }
        frame.boilerHeating = spawnedMatch && match.BoilerHeating;
        if (spawnedMatch && match.TractorRunning && !match.tractorDestroyed.Value)
        {
            frame.tractorHealth = Mathf.Max(0f, match.tractorHealth.Value);
            frame.tractorDriver = (int)match.tractorDriver.Value;
            frame.tractorPassenger = match.tractorPassenger.Value == ulong.MaxValue ? -1 : (int)match.tractorPassenger.Value;
        }
        if (match != null && match.IsSpawned && match.IsPushMode && !match.IsLobby && PushRobot.DisplayRobot >= 0f)
        {
            frame.pushRobot = PushRobot.DisplayRobot;
            frame.pushCar0 = PushRobot.DisplayCars[0];
            frame.pushCar1 = PushRobot.DisplayCars[1];
            frame.pushRate = match.pushRobotRate.Value;
            frame.pushOwner = (sbyte)match.PushOwner;
            frame.pushState = (sbyte)match.pushState.Value;
            frame.pushSwapped = match.pushSwapped.Value;
        }

        hero.GetAbilitySlots(slotBuffer);
        var slots = new ReplaySlot[slotBuffer.Count];
        for (int i = 0; i < slotBuffer.Count; i++)
        {
            var s = slotBuffer[i];
            slots[i] = new ReplaySlot
            {
                abilitySlot = (byte)Mathf.Max(0, HeroVoice.SlotOf(hero.Hero, s.ability)),
                key = (byte)Mathf.Max(0, System.Array.IndexOf(ReplaySlot.Keys, s.key)),
                remaining = s.remaining,
                active = s.active,
                charge = s.charge,
                count = (byte)Mathf.Clamp(s.count, 0, 255),
                fullOnly = s.fullOnly,
            };
        }
        frame.slots = slots;
    }

    // ---------------- obecne efekty ----------------

    static bool IgnoredByName(string name)
    {
        return name.StartsWith("FX_") || name.StartsWith("SFX_") || name == "Tracer" || name.StartsWith("Projectile")
            || name.StartsWith("Ghost") || name.StartsWith("Replay") || name.StartsWith("SpawnZone") || name.StartsWith("CapturePoint")
            || name == "One shot audio"
            || name == "BulletHoleDecals";   // diry po kulkach se v zaznamu prehravaji vlastni udalosti (SurfaceMark)
    }

    bool Candidate(GameObject root)
    {
        if (baseline.Contains(root) || rejected.Contains(root)) return false;
        if (IgnoredByName(root.name) || root.GetComponent<ReplayIgnore>() != null) { rejected.Add(root); return false; }
        if (root.GetComponentInChildren<NetworkObject>(true) != null || root.GetComponentInChildren<Canvas>(true) != null
            || root.GetComponentInChildren<Camera>(true) != null) { rejected.Add(root); return false; }

        bool visible = root.GetComponentInChildren<MeshRenderer>(true) != null || root.GetComponentInChildren<LineRenderer>(true) != null
            || root.GetComponentInChildren<Light>(true) != null || root.GetComponentInChildren<TextMeshPro>(true) != null;
        return visible;   // (bez vizualu se mozna jeste naplni - zkusi se znovu)
    }

    void RecordObjects(ReplayFrame frame)
    {
        SceneManager.GetActiveScene().GetRootGameObjects(roots);

        // Zrusene objekty pryc (i ze seznamu odmitnutych, at behem dlouheho zapasu neroste).
        if (Time.unscaledTime >= nextPrune)
        {
            nextPrune = Time.unscaledTime + 5f;
            rejected.RemoveWhere(g => g == null);

            // Vzory efektu, na ktere uz zadny snimek neodkazuje (a objekt uz neexistuje), pryc.
            var used = new HashSet<int>();
            foreach (var f in frames)
                foreach (var o in f.objects) used.Add(o.id);
            foreach (var t in tracked.Values) used.Add(t.id);
            var stale = new List<int>();
            foreach (int id in templates.Keys)
                if (!used.Contains(id)) stale.Add(id);
            foreach (int id in stale) templates.Remove(id);
        }
        var dead = new List<GameObject>();
        foreach (var key in tracked.Keys)
            if (key == null) dead.Add(key);
        foreach (var key in dead) tracked.Remove(key);

        foreach (var root in roots)
        {
            if (root == null) continue;

            if (!tracked.TryGetValue(root, out var t))
            {
                if (tracked.Count >= MaxObjects && root.GetComponent<ReplayTrack>() == null)
                {
                    if (!limitWarned && Candidate(root))
                    {
                        limitWarned = true;
                        Debug.LogWarning($"[Zaznam] Plny limit {MaxObjects} objektu - {root.name} a dalsi se do POTG nedostanou.");
                    }
                    continue;
                }
                if (!Candidate(root)) continue;
                t = Track(root);
                if (t == null) continue;
                tracked[root] = t;
            }
            else if (root.GetComponentsInChildren<Transform>(true).Length != t.nodes.Length)
            {
                // Zmenila se stavba objektu: novy vzor.
                t = Track(root);
                if (t == null) { tracked.Remove(root); continue; }
                tracked[root] = t;
            }

            frame.objects.Add(Capture(t));
        }
    }

    bool limitWarned;

    Tracked Track(GameObject root)
    {
        var nodes = root.GetComponentsInChildren<Transform>(true);
        if (nodes.Length > MaxNodes)
        {
            rejected.Add(root);
            return null;
        }

        var t = new Tracked { id = nextTemplateId++, nodes = nodes, lines = new LineRenderer[nodes.Length], lights = new Light[nodes.Length] };
        var template = new ReplayObjectTemplate { id = t.id, nodes = new ReplayNodeTemplate[nodes.Length] };
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            var n = new ReplayNodeTemplate { parent = i == 0 ? -1 : System.Array.IndexOf(nodes, node.parent) };

            var filter = node.GetComponent<MeshFilter>();
            var renderer = node.GetComponent<MeshRenderer>();
            if (filter != null && filter.sharedMesh != null && renderer != null && renderer.enabled)
            {
                n.mesh = filter.sharedMesh.name;
                var material = renderer.sharedMaterial;
                if (material != null)
                {
                    n.material = material.name;
                    n.color = material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor")
                        : material.HasProperty("_Color") ? material.color : Color.white;
                }
            }

            var line = node.GetComponent<LineRenderer>();
            if (line != null)
            {
                t.lines[i] = line;
                n.hasLine = true;
                n.lineWorld = line.useWorldSpace;
                n.lineStartWidth = line.startWidth;
                n.lineEndWidth = line.endWidth;
                if (line.sharedMaterial != null)
                    n.material = line.sharedMaterial.name;
            }

            var light = node.GetComponent<Light>();
            if (light != null)
            {
                t.lights[i] = light;
                n.hasLight = true;
                n.lightType = (byte)light.type;
                n.lightColor = light.color;
                n.lightRange = light.range;
            }

            var text = node.GetComponent<TextMeshPro>();
            if (text != null)
            {
                n.text = text.text;
                n.textSize = text.fontSize;
                n.textColor = text.color;
            }

            template.nodes[i] = n;
        }

        templates[t.id] = template;
        return t;
    }

    ReplayObjectState Capture(Tracked t)
    {
        var state = ReplayClip.NewState(t.id, t.nodes.Length);
        for (int i = 0; i < t.nodes.Length; i++)
        {
            var node = t.nodes[i];
            if (node == null)
            {
                state.active[i] = false;
                state.rotation[i] = Quaternion.identity;
                state.scale[i] = Vector3.one;
                state.lightIntensity[i] = -1f;
                continue;
            }

            state.active[i] = node.gameObject.activeSelf;
            if (i == 0)
            {
                state.position[i] = node.position;
                state.rotation[i] = node.rotation;
                state.scale[i] = node.lossyScale;
            }
            else
            {
                state.position[i] = node.localPosition;
                state.rotation[i] = node.localRotation;
                state.scale[i] = node.localScale;
            }

            var line = t.lines[i];
            if (line != null)
            {
                var points = new Vector3[line.positionCount];
                line.GetPositions(points);
                state.linePoints[i] = points;
                state.lineStart[i] = line.startColor;
                state.lineEnd[i] = line.endColor;
            }

            state.lightIntensity[i] = t.lights[i] != null ? (t.lights[i].enabled ? t.lights[i].intensity : 0f) : -1f;
        }
        return state;
    }

    // ---------------- vyber klipu ----------------

    // Poslednich 'seconds' sekund jako samostatny klip (casy od zacatku klipu).
    const float VoiceLead = 20f;   // (Sindelova ultimatka ma hlasku pres 17 s)

    // Pred kolika sekundami (od posledniho snimku) zacala hlaska ultimatky tohoto hrace; -1 = v zaznamu neni.
    public float SecondsSinceOwnUltVoice()
    {
        if (frames.Count == 0 || hero == null) return -1f;
        float end = frames[frames.Count - 1].time;
        int self = (int)hero.NetworkObjectId;
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var e = events[i];
            if (e.type == ReplayEventType.Voice && e.player == self && e.id == (int)VoiceKind.Ability && e.a == 0)
                return end - e.time;
        }
        return -1f;
    }

    public ReplayClip Extract(float seconds)
    {
        using (PerfMarkers.CaptureExtract.Auto())
            return ExtractClip(seconds);
    }

    ReplayClip ExtractClip(float seconds)
    {
        if (frames.Count < 10) return null;

        float end = frames[frames.Count - 1].time;
        float start = Mathf.Max(frames[0].time, end - seconds);

        var clip = new ReplayClip { povId = (int)hero.NetworkObjectId, duration = end - start };
        var used = new HashSet<int>();
        foreach (var f in frames)
        {
            if (f.time < start) continue;
            var copy = (ReplayFrame)f;
            clip.frames.Add(Shift(copy, start));
            foreach (var o in f.objects) used.Add(o.id);
        }
        foreach (var e in events)
        {
            // hlaska, ktera zacala kousek pred klipem, v nem jeste zni - vzit ji taky (prehraje se od spravneho mista)
            float lead = e.type == ReplayEventType.Voice ? VoiceLead
                : e.type == ReplayEventType.SniperTracer ? SniperShotTrail.Lifetime
                : e.type == ReplayEventType.Storm ? e.f1 + StormVisual.FadeOut : 0.05f;
            float earliest = start - lead;
            if (e.time < earliest || e.time > end) continue;
            clip.events.Add(new ReplayEvent
            {
                time = e.time - start, type = e.type, player = e.player, id = e.id, a = e.a, b = e.b,
                p0 = e.p0, p1 = e.p1, p2 = e.p2, color = e.color, f0 = e.f0, f1 = e.f1, f2 = e.f2, flag = e.flag, name = e.name,
            });
        }
        foreach (int id in used)
            if (templates.TryGetValue(id, out var template))
                clip.templates[id] = template;
        return clip;
    }

    static ReplayFrame Shift(ReplayFrame f, float start)
    {
        return new ReplayFrame
        {
            time = f.time - start, players = f.players,
            cameraPosition = f.cameraPosition, cameraRotation = f.cameraRotation, fov = f.fov,
            thirdPerson = f.thirdPerson, ultCasting = f.ultCasting, blocking = f.blocking, ultWindup = f.ultWindup, charge = f.charge,
            hudHero = f.hudHero, hudTeam = f.hudTeam, health = f.health, maxHealth = f.maxHealth, slots = f.slots,
            ammo = f.ammo, maxAmmo = f.maxAmmo, reloading = f.reloading, locked = f.locked, lockPoint = f.lockPoint,
            ringCarried = f.ringCarried, ringWorn = f.ringWorn, gollumChasing = f.gollumChasing,
            pickupMask = f.pickupMask, matchPoint = f.matchPoint, buffs = f.buffs,
            hasBlock = f.hasBlock, hasCounter = f.hasCounter, counterReady = f.counterReady, blockFraction = f.blockFraction, rage = f.rage,
            counterCooldown = f.counterCooldown, boilerHeating = f.boilerHeating,
            tractorHealth = f.tractorHealth, tractorDriver = f.tractorDriver, tractorPassenger = f.tractorPassenger,
            pushRobot = f.pushRobot, pushCar0 = f.pushCar0, pushCar1 = f.pushCar1, pushRate = f.pushRate, pushOwner = f.pushOwner, pushState = f.pushState, pushSwapped = f.pushSwapped,
            objects = f.objects,
        };
    }
}

// Udalosti pro zaznam: volaji je efekty, zvuky, zbrane a HUD. Kdyz se zrovna nenahrava (nebo se prehrava), nic.
public static class ReplayLog
{
    public static bool Recording => muted == 0 && ReplayCapture.Local != null && ReplayCapture.Local.IsRecording;

    // Udalost, ktera pri prehrani sama vyvola dalsi (napr. konec projektilu -> vybuch), vnorene udalosti nezapisuje.
    static int muted;

    public struct MuteScope : System.IDisposable
    {
        public void Dispose() { muted--; }
    }

    public static MuteScope Mute()
    {
        muted++;
        return new MuteScope();
    }

    static void Add(ReplayEvent e)
    {
        if (Recording)
            ReplayCapture.Local.AddEvent(e);
    }

    // Hrac, ke kteremu komponenta patri (NetworkObjectId jeho postavy), nebo -1.
    public static int PlayerOf(Component c)
    {
        var hero = c != null ? c.GetComponentInParent<PlayerHero>() : null;
        return hero != null && hero.IsSpawned ? (int)hero.NetworkObjectId : -1;
    }

    public static void Explosion(Vector3 p, float radius) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Explosion, p0 = p, f0 = radius }); }
    public static void Sparks(Vector3 p, Color c) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Sparks, p0 = p, color = c }); }
    public static void Impact(Vector3 p, Color c, float scale) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Impact, p0 = p, color = c, f0 = scale }); }
    public static void SurfaceMark(Vector3 point, Vector3 normal, SurfaceMarkKind kind, float angle)
    {
        if (Recording) Add(new ReplayEvent { type = ReplayEventType.SurfaceMark, p0 = point, p1 = normal, a = (int)kind, f0 = angle });
    }
    public static void Tracer(Vector3 from, Vector3 to, Color c, bool strong) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Tracer, p0 = from, p1 = to, color = c, flag = strong }); }
    public static void SniperTracer(Vector3 from, Vector3 to, int shooterTeam, bool full)
    {
        if (Recording) Add(new ReplayEvent { type = ReplayEventType.SniperTracer, p0 = from, p1 = to, a = shooterTeam, flag = full });
    }

    public static void SpatialSound(AudioClip clip, Vector3 p, float volume, float min, float max)
    {
        if (Recording && clip != null)
            Add(new ReplayEvent { type = ReplayEventType.SpatialSound, name = clip.name, p0 = p, f0 = volume, f1 = min, f2 = max });
    }

    public static void GlobalSound(AudioClip clip, float volume)
    {
        if (Recording && clip != null)
            Add(new ReplayEvent { type = ReplayEventType.GlobalSound, name = clip.name, f0 = volume });
    }

    public static void Sfx(AudioClip clip, Vector3 p, float volume, float range = 30f, float pitch = 1f)
    {
        if (Recording && clip != null)
            Add(new ReplayEvent { type = ReplayEventType.Sfx, name = clip.name, p0 = p, f0 = volume, f1 = range, f2 = pitch });
    }

    public static void ProjectileSpawn(int id, Vector3 p, Vector3 v, WeaponDefinition weapon, Vector3 offset)
    {
        if (Recording && weapon != null)
            Add(new ReplayEvent { type = ReplayEventType.ProjectileSpawn, id = id, p0 = p, p1 = v, p2 = offset, name = weapon.name });
    }

    public static void ProjectileEnd(int id, Vector3 p, int kind, WeaponDefinition weapon,
        Vector3 normal = default, Vector3 direction = default, bool embedArrow = false)
    {
        if (Recording)
            Add(new ReplayEvent { type = ReplayEventType.ProjectileEnd, id = id, p0 = p, p1 = normal, p2 = direction,
                flag = embedArrow, a = kind, name = weapon != null ? weapon.name : "" });
    }

    public static void Voice(Component speaker, VoiceKind kind, int slot, int pick)
    {
        if (Recording)
            Add(new ReplayEvent { type = ReplayEventType.Voice, player = PlayerOf(speaker), id = (int)kind, a = slot, b = pick });
    }

    public static void Taunt(Component player) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Taunt, player = PlayerOf(player) }); }
    public static void SayWhatWave(Vector3 origin, Vector3 direction, float range) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.SayWhatWave, p0 = origin, p1 = direction, f0 = range }); }
    public static void FearShow(Transform player, float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.FearShow, player = PlayerOf(player), f0 = seconds }); }
    public static void Swing(Component player, bool scoped) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Swing, player = PlayerOf(player), flag = scoped }); }
    public static void BoltCycle(Component player, float duration) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.BoltCycle, player = PlayerOf(player), f0 = duration }); }
    public static void Reload(Component player, float duration) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Reload, player = PlayerOf(player), f0 = duration }); }
    public static void StopReload(Component player) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.StopReload, player = PlayerOf(player) }); }
    public static void Kick(Component player, float duration) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Kick, player = PlayerOf(player), f0 = duration }); }
    public static void FirstPersonKick() { if (Recording) Add(new ReplayEvent { type = ReplayEventType.FirstPersonKick }); }
    // animace ultimatky pres cele telo (Mosinuv tanec); 0 = konec
    public static void Ultimate(Component player, float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Ultimate, player = PlayerOf(player), f0 = seconds }); }
    public static void Ability(Component player, int which, float from, float to, float duration) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.Ability, player = PlayerOf(player), a = which, f0 = from, f1 = to, f2 = duration }); }

    public static void HudHit(bool kill) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudHit, flag = kill }); }
    public static void HudFlash(float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudFlash, f0 = seconds }); }
    public static void HudSleep(float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudSleep, f0 = seconds }); }
    public static void HudTint(Color c, float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudTint, color = c, f0 = seconds }); }
    public static void HudEnd() { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudEnd }); }
    public static void HudTrap(string caught) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.HudTrap, name = caught ?? "" }); }
    public static void SmokePuff(Vector3 p) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.SmokePuff, p0 = p }); }
    public static void Storm(Component player, int hero, Vector3 origin, Vector3 direction, float speed, float seconds, float radius, Color color)
    {
        if (Recording)
            Add(new ReplayEvent { type = ReplayEventType.Storm, player = PlayerOf(player), id = hero, p0 = origin, p1 = direction,
                f0 = speed, f1 = seconds, f2 = radius, color = color });
    }
    // Napis na stredu obrazovky (jak ho videl hrac 'player'); 'headline' = velky s podtitulkem.
    public static void Announce(ulong player, string title, string subtitle, Color color, float seconds, bool headline)
    {
        if (Recording) Add(new ReplayEvent { type = ReplayEventType.Announce, player = (int)player, name = title + "\n" + (subtitle ?? ""), color = color, f0 = seconds, flag = headline });
    }
    public static void KillFeed(string killer, int killerTeam, string victim, int victimTeam, bool local, string icon)
    {
        if (Recording) Add(new ReplayEvent { type = ReplayEventType.KillFeed, name = killer + "\n" + victim + "\n" + icon, a = killerTeam, b = victimTeam, flag = local });
    }

    public static void NanoAura(Transform player, bool on) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.NanoAura, player = PlayerOf(player), flag = on }); }
    public static void SleepShow(Transform player, float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.SleepShow, player = PlayerOf(player), f0 = seconds }); }
    public static void StunShow(Transform player, float seconds) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.StunShow, player = PlayerOf(player), f0 = seconds }); }
    public static void SleepHide(Transform player) { if (Recording) Add(new ReplayEvent { type = ReplayEventType.SleepHide, player = PlayerOf(player) }); }
}

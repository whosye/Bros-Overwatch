using System.Collections.Generic;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering.Universal;

// Prehravani "play of the game" primo ve hre: z ReplayClip postavi "duchy" hracu (model, zbrane, hlas), znovu
// vytvori zachycene efekty a v case spousti udalosti (vystrely, projektily, zvuky, hlasky, animace, HUD).
// Obraz kresli vlastni kamera z pohledu hrace, ktery akci predvedl - v plnem rozliseni a s jeho HUD.
// Zivi hraci jsou behem prehravani skryti (CharacterVisual / HeldWeapons se ridi ReplayPlayer.Active).
public class ReplayPlayer : MonoBehaviour
{
    static ReplayPlayer instance;

    public static bool Active => instance != null && instance.clip != null;
    // Killcam: prehrava se z pohledu vraha (clip.povId) ze zaznamu obeti - kamera z jeho polohy smerem k obeti.
    public static bool IsKillcam => Active && instance.killcamVictim >= 0;
    public static bool Finished => instance == null || instance.clip == null || instance.time >= instance.clip.duration;
    public static ReplayFrame Frame => instance != null ? instance.current : null;

    // Bod, o ktery se v zaznamu prave hralo (-1 = jiny rezim); null = neprehrava se.
    // (jen POTG / zaznam po zapase; killcam je par sekund stary a host by si jim prepinal kolize uprostred hry)
    public static int? RecordedPoint => Active && !IsKillcam && Frame != null ? Frame.matchPoint : (int?)null;
    // Tlacenice v zaznamu (POTG, ne killcam - tam bezi ziva hra): snimek s polohou Honzy a Yarisu, jinak null.
    public static ReplayFrame RecordedPush => Active && !IsKillcam && Frame != null && Frame.pushRobot >= 0f ? Frame : null;

    // Stav ze zaznamu pro mapu a HUD: balicky k sebrani a buffy hrace, z jehoz pohledu se prehrava.
    public static bool PickupAvailable(int index)
    {
        var f = Frame;
        return f == null || index < 0 || index >= 64 || (f.pickupMask & (1UL << index)) != 0;
    }

    // Buff HUDu ze zaznamu (index v BuffUI.Defs): POTG = buffy hrace, z jehoz pohledu se prehrava; killcam (vrah, jehoz
    // buffy zaznam nema) = jen jeho nesmrtelnost z dedovy slivovice ze snimku postav.
    public static bool Buff(int index, out float remaining, out int detail)
    {
        remaining = 0f;
        detail = 0;
        var f = Frame;
        if (f == null) return false;
        if (IsKillcam)
        {
            if (index != BuffUI.SlivoviceIndex) return false;
            foreach (var p in f.players)
                if (p.id == instance.clip.povId) remaining = p.slivovice / 10f;
            return remaining > 0f;
        }
        if (f.buffs == null) return false;
        foreach (var b in f.buffs)
            if (b.index == index)
            {
                remaining = b.remaining;
                detail = b.detail;
                return true;
            }
        return false;
    }

    // Hrac, z jehoz pohledu se prehrava, ma nasazeny Prsten (zsedly zavoj): POTG z HUDu, killcam ze snimku vraha.
    public static bool PovRingWorn
    {
        get
        {
            var f = Frame;
            if (f == null || f.players == null) return false;
            if (!IsKillcam) return f.ringWorn && f.health > 0f;
            foreach (var p in f.players)
                if (p.id == instance.clip.povId)
                    return (p.state & ReplayPlayerSnap.StateRing) != 0 && (p.flags & ReplayPlayerSnap.Alive) != 0;
            return false;
        }
    }

    // Kde stoji (chodidla) hrac, z jehoz pohledu se prehrava - false, kdyz je mrtvy (napr. horko v patrech u kotle).
    public static bool PovFeet(out Vector3 feet)
    {
        feet = Vector3.zero;
        var f = Frame;
        if (f == null || f.players == null) return false;
        foreach (var p in f.players)
        {
            if (p.id != instance.clip.povId) continue;
            if ((p.flags & ReplayPlayerSnap.Alive) == 0) return false;
            feet = instance.ghosts.TryGetValue(p.id, out var g) && g.go != null && g.go.activeSelf ? g.go.transform.position : p.position;
            return true;
        }
        return false;
    }

    // Kotel v zaznamu topil.
    public static bool BoilerHeating => Frame != null && Frame.boilerHeating;

    // Id postavy hrace, z jehoz pohledu se prehrava (POTG = kdo akci predvedl, killcam = vrah); -1 = neprehrava se.
    public static int PovId => Active && instance.clip != null ? instance.clip.povId : -1;
    public static Camera Camera => instance != null ? instance.view : null;

    // Hrac, z jehoz pohledu se prehrava (POTG v 1. osobe, killcam = vrah), ma nasazene Viktorovy bryle (VisorOverlay).
    public static bool PovVisor
    {
        get
        {
            var f = Frame;
            if (f == null || f.players == null || (!IsKillcam && f.thirdPerson)) return false;
            foreach (var p in f.players)
                if (p.id == instance.clip.povId) return p.visor && (p.flags & ReplayPlayerSnap.Alive) != 0;
            return false;
        }
    }

    // Jmenovka nad hlavou hrace v prehravani (stejne jako v zapase).
    public struct Plate
    {
        public Vector3 head;
        public string name;
        public int team;
        public float health01;
        public bool revealed;
    }

    // Jmenovky ostatnich hracu (ne toho, z jehoz pohledu se prehrava) v aktualnim okamziku; tym = jeho tym.
    public static int PovTeam => instance != null && instance.current != null
        ? (instance.killcamVictim >= 0 ? instance.TeamOf(instance.clip.povId) : instance.current.hudTeam) : -1;

    // Killcam: zdravi vraha (z jehoz pohledu se prehrava) v aktualnim okamziku zaznamu.
    public static bool KillerHealth(out int hero, out int team, out float health, out float maxHealth)
    {
        hero = -1; team = -1; health = 0f; maxHealth = 100f;
        if (!IsKillcam || instance.current == null || instance.current.players == null) return false;
        foreach (var p in instance.current.players)
        {
            if (p.id != instance.clip.povId) continue;
            hero = p.hero;
            team = p.team;
            health = p.health;
            maxHealth = p.maxHealth;
            return true;
        }
        return false;
    }

    int TeamOf(int id)
    {
        if (current != null)
            foreach (var p in current.players)
                if (p.id == id) return p.team;
        return -1;
    }

    int killcamVictim = -1;

    public static void GetPlates(List<Plate> plates)
    {
        plates.Clear();
        if (instance == null || instance.clip == null || instance.current == null) return;

        int povTeam = PovTeam;
        foreach (var p in instance.current.players)
        {
            if (p.id == instance.clip.povId || (p.flags & ReplayPlayerSnap.Alive) == 0) continue;
            if ((p.state & ReplayPlayerSnap.StateRing) != 0 && p.team != povTeam) continue;   // (nepritel s Prstenem)
            if (!instance.ghosts.TryGetValue(p.id, out var g) || g.go == null || !g.go.activeSelf) continue;

            plates.Add(new Plate
            {
                head = g.go.transform.position + Vector3.up * 2.0f,
                name = instance.NameOf(p.id),
                team = p.team,
                health01 = p.maxHealth > 0f ? Mathf.Clamp01(p.health / p.maxHealth) : 1f,
                revealed = (p.flags & ReplayPlayerSnap.Revealed) != 0,
            });
        }
    }

    readonly Dictionary<int, string> names = new Dictionary<int, string>();

    // Jmeno hrace podle jeho id (hraci jsou na konci zapasu porad pripojeni).
    string NameOf(int id)
    {
        if (names.TryGetValue(id, out var name)) return name;

        name = $"Hráč {id}";
        foreach (var hero in FindObjectsByType<PlayerHero>())
            if (hero.IsSpawned && (int)hero.NetworkObjectId == id)
            {
                name = hero.DisplayName;
                break;
            }
        names[id] = name;
        return name;
    }

    ReplayClip clip;
    float time;
    int nextEvent;
    ReplayFrame current;

    Camera view;
    readonly List<Behaviour> disabledLive = new List<Behaviour>();

    class Ghost
    {
        public GameObject go;
        public CharacterVisual visual;
        public HeldWeapons held;
        public HeroVoice voice;
        public int hero = -1;
        public ParticleSystem rushAura;
        public ParticleSystem holyAura;
        public bool boosted;
        public bool slivovice;
        public bool shadow;             // Max ve stinove forme
        public ParticleSystem shadowAura;
        public bool rampage;            // RAMPAGE - cervena aura
        public bool rampageGold;        //   ... po splneni zlata
        public ParticleSystem rampageAura;
        public ParticleSystem bardNotes;   // Mosinova aura (noty a svetlo)
        public Light bardGlow;
        public Light holyLight;
        public GameObject holyCircle;
        public int session = -1;        // ve kterem prehravani byla postava naposledy pouzita
        public bool firstPerson;        // zbrane u kamery (pohled tohoto hrace)
    }

    // Postavy ze zaznamu se po killcamu / POTG nerusi, jen schovaji - priste se pouziji znovu (postaveni modelu
    // trvalo u kazde postavy desitky ms a start killcamu se zasekl). Nad tento pocet (stare zapasy) se zrusi.
    const int MaxPooledGhosts = 16;
    int session;

    readonly Dictionary<int, Ghost> ghosts = new Dictionary<int, Ghost>();
    readonly Dictionary<int, GameObject[]> objects = new Dictionary<int, GameObject[]>();
    readonly Dictionary<string, AudioClip> sounds = new Dictionary<string, AudioClip>();
    readonly Dictionary<string, Mesh> meshes = new Dictionary<string, Mesh>();
    readonly Dictionary<string, Material> materials = new Dictionary<string, Material>();
    float feetOffset = -1f;

    const int ProjectileIdOffset = 1000000;

    // killcamVictim >= 0: killcam (pohled vraha = clip.povId, kamera miri na tuto obet)
    public static void Play(ReplayClip replay, int killcamVictim = -1)
    {
        if (replay == null || replay.frames.Count < 2) return;
        if (instance == null)
            instance = new GameObject("ReplayPlayer").AddComponent<ReplayPlayer>();
        instance.Begin(replay, killcamVictim);
    }

    public static void Stop()
    {
        if (instance != null)
            instance.End();
    }

    // ---------------- zacatek a konec ----------------

    void Begin(ReplayClip replay, int killcam = -1)
    {
        using (PerfMarkers.ReplayBegin.Auto())
            BeginClip(replay, killcam);
    }

    void BeginClip(ReplayClip replay, int killcam)
    {
        MatchOverlayUI.ClearKills();
        End();
        killcamVictim = killcam;
        session++;
        killcamFov = KillcamFov;
        killcamScope = 0f;
        clip = replay;
        time = 0f;
        nextEvent = 0;
        current = clip.frames[0];

        PrepareLookups();

        // Vlastni kamera (kopie nastaveni hracovy kamery), zive kamery a posluchace vypnout.
        Camera live = null;
        foreach (var cam in FindObjectsByType<Camera>())
            if (cam.enabled && cam.gameObject.activeInHierarchy && cam.targetTexture == null)
            {
                // (kamera menu nic ze sceny nekresli - jeji nastaveni se nekopiruje)
                if (cam.GetComponent<MenuCamera>() == null && (live == null || cam == Camera.main)) live = cam;
                cam.enabled = false;
                disabledLive.Add(cam);
            }
        foreach (var listener in FindObjectsByType<AudioListener>())
            if (listener.enabled)
            {
                listener.enabled = false;
                disabledLive.Add(listener);
            }

        var camObject = new GameObject("ReplayCamera");
        camObject.tag = "MainCamera";   // efekty natacene ke kamere (Zzz, jmenovky) ji pak najdou
        view = camObject.AddComponent<Camera>();
        if (live != null)
        {
            view.clearFlags = live.clearFlags;
            view.backgroundColor = live.backgroundColor;
            view.cullingMask = live.cullingMask;
            view.nearClipPlane = live.nearClipPlane;
            view.farClipPlane = live.farClipPlane;
            var liveData = live.GetUniversalAdditionalCameraData();
            var data = view.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = liveData.renderPostProcessing;
            data.antialiasing = liveData.antialiasing;
        }
        camObject.AddComponent<AudioListener>();

        // Kde ma postava chodidla vuci stredu hrace (stejne jako u zivych hracu).
        foreach (var player in FindObjectsByType<FirstPersonController>())
        {
            var controller = player.GetComponent<CharacterController>();
            if (controller != null)
            {
                feetOffset = controller.center.y - player.standHeight * 0.5f;
                break;
            }
        }

        Apply(0f);
    }

    void End()
    {
        if (ghosts.Count > MaxPooledGhosts) DestroyGhosts();
        else
            foreach (var g in ghosts.Values) HideGhost(g);

        foreach (var nodes in objects.Values)
            if (nodes.Length > 0 && nodes[0] != null) Destroy(nodes[0]);
        objects.Clear();

        if (view != null) Destroy(view.gameObject);
        view = null;

        foreach (var b in disabledLive)
            if (b != null) b.enabled = true;
        disabledLive.Clear();

        clip = null;
        current = null;
        killcamVictim = -1;
        names.Clear();
    }

    void OnDestroy()
    {
        End();
        DestroyGhosts();
        if (instance == this) instance = null;
    }

    void DestroyGhosts()
    {
        foreach (var g in ghosts.Values)
        {
            if (g.held != null) g.held.ReleaseFirstPersonArms();
            if (g.go != null) Destroy(g.go);
        }
        ghosts.Clear();
    }

    // Konec prehravani: postava se schova a vypnou se jeji efekty (aura, svatozar, kruh) - pri dalsim pouziti
    // je zapne zase ApplyPlayers podle zaznamu.
    static void HideGhost(Ghost g)
    {
        if (g.go == null) return;
        if (g.boosted) { g.boosted = false; NanoAura.Set(g.go.transform, false); }
        if (g.slivovice) { g.slivovice = false; SlivoviceAura.Set(g.go.transform, false); }
        if (g.holyAura != null) g.holyAura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (g.shadow) { g.shadow = false; if (g.visual != null) g.visual.SetShadow(false); }
        if (g.shadowAura != null) g.shadowAura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        g.rampage = false;
        if (g.rampageAura != null) g.rampageAura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (g.bardNotes != null) g.bardNotes.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        if (g.bardGlow != null) g.bardGlow.enabled = false;
        if (g.held != null)
        {
            g.held.GhostUntargetable = false;
            g.held.GhostRage = 0f;
            g.held.GhostRageReady = false;
            g.held.ReleaseFirstPersonArms();   // (pred znicenim kamery prehravani)
        }
        if (g.holyLight != null) g.holyLight.enabled = false;
        if (g.holyCircle != null) g.holyCircle.SetActive(false);
        if (g.rushAura != null) g.rushAura.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        g.go.SetActive(false);
    }

    // ---------------- prehravani ----------------

    void Update()
    {
        if (clip == null) return;

        time += Time.unscaledDeltaTime;
        Apply(time);
    }

    void Apply(float t)
    {
        // Snimky kolem casu t (interpolace pro plynuly pohyb pri libovolnem FPS).
        var frames = clip.frames;
        int i = 0;
        while (i < frames.Count - 2 && frames[i + 1].time <= t) i++;
        var a = frames[i];
        var b = frames[Mathf.Min(i + 1, frames.Count - 1)];
        float k = b.time > a.time ? Mathf.Clamp01((t - a.time) / (b.time - a.time)) : 0f;
        current = a;

        ApplyPlayers(a, b, k);
        ApplyView(a, b, k);
        ApplyObjects(a, b, k);

        while (nextEvent < clip.events.Count && clip.events[nextEvent].time <= t)
            Fire(clip.events[nextEvent++]);
    }

    readonly HashSet<int> seen = new HashSet<int>();

    void ApplyPlayers(ReplayFrame a, ReplayFrame b, float k)
    {
        seen.Clear();
        foreach (var p in a.players)
        {
            seen.Add(p.id);
            var g = GetGhost(p.id, p.hero);
            if (g == null) continue;

            Vector3 position = p.position;
            float yaw = p.yaw;
            foreach (var q in b.players)
                if (q.id == p.id)
                {
                    if ((q.position - p.position).sqrMagnitude < 9f)
                    {
                        position = Vector3.Lerp(p.position, q.position, k);
                        yaw = Mathf.LerpAngle(p.yaw, q.yaw, k);
                    }
                    break;
                }

            if (!g.go.activeSelf)
                using (PerfMarkers.GhostActivate.Auto())
                    g.go.SetActive(true);
            g.go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));

            bool pov = p.id == clip.povId;
            bool alive = (p.flags & ReplayPlayerSnap.Alive) != 0;
            // (killcam: vrah vzdy z prvni osoby; HUD a stav schopnosti v zaznamu patri obeti)
            bool povThird = killcamVictim < 0 && a.thirdPerson;
            g.visual.GhostDead = !alive;
            // Max schovany v obeti (ultimatka): neni videt (jako ve hre)
            bool hiddenInVictim = (p.state & ReplayPlayerSnap.StateHidden) != 0 && alive;
            // nasazeny Prsten: nepratele hrace, z jehoz pohledu se prehrava, ho nevidi - model, zbran ani jmenovku (jako ve hre)
            bool ringHidden = (p.state & ReplayPlayerSnap.StateRing) != 0 && alive && !pov && p.team != PovTeam;
            g.visual.GhostHidden = (pov && !povThird) || hiddenInVictim || ringHidden;
            // Max ve stinove forme: pruhledny fialovy s fialovou aurou, bez zbrane (jako ve hre)
            bool shadow = (p.state & ReplayPlayerSnap.StateShadow) != 0 && alive;
            if (shadow != g.shadow)
            {
                g.shadow = shadow;
                g.visual.SetShadow(shadow);
                if (shadow && g.shadowAura == null)
                {
                    g.shadowAura = Fx.CreateAura(g.go.transform, MaxAbility.ShadowColor);
                    g.shadowAura.transform.localPosition = new Vector3(0f, 0.8f, 0f);
                }
                if (g.shadowAura != null)
                {
                    if (shadow) g.shadowAura.Play();
                    else g.shadowAura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }
            g.held.GhostUntargetable = shadow || hiddenInVictim || ringHidden;
            // RAMPAGE: cervena aura, po splneni zlata (ne kolem kamery, kdyz se prehrava z jeho oci)
            bool rampage = (p.state & ReplayPlayerSnap.StateRampage) != 0 && alive && !(pov && !povThird);
            bool rampageGold = rampage && (p.state & ReplayPlayerSnap.StateRampageGold) != 0;
            if (rampage != g.rampage || (rampage && rampageGold != g.rampageGold))
            {
                g.rampage = rampage;
                if (rampage && (g.rampageAura == null || rampageGold != g.rampageGold))
                {
                    if (g.rampageAura != null) Destroy(g.rampageAura.gameObject);
                    g.rampageAura = Fx.CreateAura(g.go.transform, rampageGold ? MatchManager.RampageGoldColor : MatchManager.RampageColor);
                    g.rampageAura.transform.localPosition = new Vector3(0f, 0.8f, 0f);
                    g.rampageGold = rampageGold;
                }
                if (g.rampageAura != null)
                {
                    if (rampage) g.rampageAura.Play();
                    else g.rampageAura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }
            // Mosinova aura: noty a svetlo kolem nej (zelena leceni / zluta zrychleni, zesilena jasnejsi) - jako ve hre
            bool bardAura = (p.state & ReplayPlayerSnap.StateBardAura) != 0 && alive;
            if (bardAura && g.bardNotes == null)
                BardAbility.CreateAuraVisual(g.go.transform, out g.bardNotes, out g.bardGlow);
            if (g.bardNotes != null)
                BardAbility.ApplyAuraVisual(g.bardNotes, g.bardGlow, bardAura, (p.state & ReplayPlayerSnap.StateBardSpeed) != 0,
                    (p.state & ReplayPlayerSnap.StateBardAmped) != 0);
            // Pova: hnev v sekyrkach (zare, plameny, pulzovani pri pripravene Odvete)
            g.held.GhostRage = alive ? p.rage / 255f : 0f;
            g.held.GhostRageReady = alive && (p.state & ReplayPlayerSnap.StateRageReady) != 0;

            g.visual.GhostFrenzy = (p.flags & ReplayPlayerSnap.Rushing) != 0;
            g.visual.GhostBlocking = (p.flags & ReplayPlayerSnap.Blocking) != 0;

            g.held.GhostDead = !alive;
            g.held.GhostThirdPerson = pov && povThird;
            g.held.GhostBlocking = g.visual.GhostBlocking;
            g.held.GhostScoped = (p.flags & ReplayPlayerSnap.Scoped) != 0;
            // natazeni luku: kazda postava ze sveho zaznamu (killcam z pohledu vraha, ostatni ve 3. osobe);
            // POTG z pohledu nahravajiciho hrace ma presnejsi hodnotu z jeho snimku
            g.held.GhostCharge = p.charge / 255f;
            if (pov && killcamVictim < 0)
            {
                g.held.GhostUltCasting = a.ultCasting;
                g.held.GhostUltWindup = a.ultWindup;
                g.held.GhostCharge = a.charge;
            }

            // posileni (Annina ultimatka, slivovice): modra aura jako ve hre - i kdyz zacalo pred klipem
            bool boosted = (p.flags & ReplayPlayerSnap.Boosted) != 0 && alive;
            if (boosted != g.boosted)
            {
                g.boosted = boosted;
                NanoAura.Set(g.go.transform, boosted);
            }

            // dedova slivovice (nesmrtelnost): zlata aura jako ve hre
            bool slivovice = p.slivovice > 0 && alive && !(pov && !povThird);   // (z pohledu nositele v 1. osobe ne - jiskry pred kamerou)
            if (slivovice != g.slivovice)
            {
                g.slivovice = slivovice;
                SlivoviceAura.Set(g.go.transform, slivovice);
            }

            // Sindelova ultimatka: zarici aura a svetlo kolem postavy (jako ve hre)
            bool preaching = (p.flags & ReplayPlayerSnap.Preaching) != 0 && alive;
            if (preaching && g.holyAura == null)
            {
                g.holyAura = Fx.CreateAura(g.go.transform, EzekielAbility.HolyColor);
                g.holyAura.transform.localPosition = new Vector3(0f, 0.6f, 0f);
                var glow = new GameObject("HolyGlow");
                glow.transform.SetParent(g.go.transform, false);
                glow.transform.localPosition = new Vector3(0f, 2.2f, 0f);
                g.holyLight = glow.AddComponent<Light>();
                g.holyLight.type = LightType.Point;
                g.holyLight.color = EzekielAbility.HolyColor;
                g.holyLight.range = 6f;
                g.holyLight.shadows = LightShadows.None;
            }
            if (g.holyAura != null)
            {
                if (preaching && !g.holyAura.isPlaying) g.holyAura.Play();
                if (!preaching && g.holyAura.isPlaying) g.holyAura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                g.holyLight.enabled = preaching;
                if (preaching) g.holyLight.intensity = 2.5f + Mathf.Sin(Time.time * 6f) * 0.7f;
            }

            // kruh dopadu (ve hre ho videl jen Sindel; v killcamu a POTG ho vidi vsichni)
            bool aiming = preaching && p.holyAim;
            if (aiming && g.holyCircle == null)
                g.holyCircle = EzekielCircleVisual.Create(g.go.transform);
            if (g.holyCircle != null)
            {
                if (g.holyCircle.activeSelf != aiming) g.holyCircle.SetActive(aiming);
                if (aiming) EzekielCircleVisual.Place(g.holyCircle, p.holyPoint, p.holyRadius, p.holyProgress);
            }

            bool rushing = g.visual.GhostFrenzy && alive;
            if (rushing && g.rushAura == null)
                g.rushAura = Fx.CreateAura(g.go.transform, new Color(0.35f, 0.6f, 1f));
            if (g.rushAura != null)
            {
                if (rushing && !g.rushAura.isPlaying) g.rushAura.Play();
                if (!rushing && g.rushAura.isPlaying) g.rushAura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        foreach (var pair in ghosts)
            if (!seen.Contains(pair.Key) && pair.Value.go != null && pair.Value.go.activeSelf)
                pair.Value.go.SetActive(false);
    }

    Ghost GetGhost(int id, int heroIndex)
    {
        var definition = HeroRegistry.Get(heroIndex);
        if (definition == null) return null;

        if (!ghosts.TryGetValue(id, out var g))
        {
            var go = new GameObject("Ghost_" + id);
            g = new Ghost { go = go };
            g.visual = go.AddComponent<CharacterVisual>();
            g.visual.IsGhost = true;
            g.held = go.AddComponent<HeldWeapons>();
            g.voice = go.AddComponent<HeroVoice>();
            ghosts[id] = g;
        }

        bool firstPerson = id == clip.povId;
        if (g.hero != heroIndex)
        {
            // (i zmena hrdiny behem klipu)
            g.hero = heroIndex;
            g.visual.SetFeetOffset(feetOffset);
            using (PerfMarkers.GhostModel.Auto())
            {
                g.visual.SetModel(definition.characterPrefab, definition.tintCharacter ? definition.color : Color.white, definition.animations);
                // Postava se mezi prehravanimi vypina (HideGhost) - pri znovuzapnuti by Unity animator znovu napojoval
                // na kosti (Animator.Rebind, ~10 ms na postavu). Se zachovanym stavem se jen pokracuje.
                foreach (var anim in g.go.GetComponentsInChildren<Animator>(true))
                    anim.keepAnimatorStateOnDisable = true;
            }
            using (PerfMarkers.GhostWeapons.Auto())
                g.held.SetGhost(definition, firstPerson, view != null ? view.transform : null);
        }
        else if (g.session != session && (firstPerson || g.firstPerson))
        {
            // znovu pouzita postava: zbrane u nove kamery prehravani (nebo zpet do rukou postavy)
            g.visual.SetFeetOffset(feetOffset);
            using (PerfMarkers.GhostWeapons.Auto())
                g.held.SetGhost(definition, firstPerson, view != null ? view.transform : null);
        }
        g.session = session;
        g.firstPerson = firstPerson;
        return g;
    }

    void ApplyView(ReplayFrame a, ReplayFrame b, float k)
    {
        if (view == null) return;
        if (killcamVictim >= 0)
        {
            KillcamView(a, b, k);
            return;
        }
        view.transform.SetPositionAndRotation(
            (a.cameraPosition - b.cameraPosition).sqrMagnitude < 9f ? Vector3.Lerp(a.cameraPosition, b.cameraPosition, k) : a.cameraPosition,
            Quaternion.Slerp(a.cameraRotation, b.cameraRotation, k));
        view.fieldOfView = Mathf.Lerp(a.fov, b.fov, k) > 1f ? Mathf.Lerp(a.fov, b.fov, k) : 60f;
    }

    // Killcam: oci vraha (poloha a natoceni ze snimku), pohled nahoru/dolu smerem k obeti.
    const float EyeHeight = 1.62f;
    const float KillcamFov = 75f;
    float killcamPitch;
    float killcamFov = KillcamFov, killcamScope;

    // Killcam: jak moc je obraz pres zamerovac odstrelovacky (kruh zamerovace v MatchUI), 0 = bez.
    public static float KillcamScopeBlend => IsKillcam ? instance.killcamScope : 0f;

    void KillcamView(ReplayFrame a, ReplayFrame b, float k)
    {
        if (!Snap(a, b, k, clip.povId, out Vector3 killer, out float yaw)) return;
        Vector3 eye = killer + Vector3.up * EyeHeight;
        float pitch = 0f;
        if (Snap(a, b, k, killcamVictim, out Vector3 victim, out _))
        {
            Vector3 to = victim + Vector3.up * 1.2f - eye;
            float flat = new Vector2(to.x, to.z).magnitude;
            pitch = Mathf.Clamp(-Mathf.Atan2(to.y, Mathf.Max(0.01f, flat)) * Mathf.Rad2Deg, -70f, 70f);
        }
        killcamPitch = Mathf.LerpAngle(killcamPitch, pitch, Mathf.Clamp01(Time.unscaledDeltaTime * 8f));
        view.transform.SetPositionAndRotation(eye, Quaternion.Euler(killcamPitch, yaw, 0f));

        // vrah miril pres zamerovac: priblizit jako ve hre (u odstrelovacky i s kruhem zamerovace)
        float wantFov = KillcamFov, scopeFov = 0f;
        bool scopedShot = false;
        foreach (var p in a.players)
        {
            if (p.id != clip.povId) continue;
            var weapon = HeroRegistry.Get(p.hero) != null ? HeroRegistry.Get(p.hero).weapon : null;
            if ((p.flags & ReplayPlayerSnap.Scoped) != 0 && weapon != null && weapon.scopeFov > 0f)
            {
                scopeFov = weapon.scopeFov;
                if (!ghosts.TryGetValue(p.id, out var actor) || !actor.held.SniperHandling)
                    wantFov = scopeFov;
                scopedShot = weapon.HasScopedShot;
            }
            break;
        }
        killcamFov = Mathf.Lerp(killcamFov, wantFov, 1f - Mathf.Exp(-20f * Time.unscaledDeltaTime));
        view.fieldOfView = killcamFov;
        killcamScope = scopedShot ? ScopeZoom.BlendForFov(killcamFov, KillcamFov, scopeFov) : 0f;
    }

    static bool Snap(ReplayFrame a, ReplayFrame b, float k, int id, out Vector3 position, out float yaw)
    {
        position = Vector3.zero;
        yaw = 0f;
        bool found = false;
        foreach (var p in a.players)
            if (p.id == id) { position = p.position; yaw = p.yaw; found = true; break; }
        if (!found) return false;
        foreach (var q in b.players)
            if (q.id == id && (q.position - position).sqrMagnitude < 9f)
            {
                position = Vector3.Lerp(position, q.position, k);
                yaw = Mathf.LerpAngle(yaw, q.yaw, k);
                break;
            }
        return true;
    }

    // ---------------- zachycene efekty ----------------

    void ApplyObjects(ReplayFrame a, ReplayFrame b, float k)
    {
        var seen = new HashSet<int>();
        foreach (var state in a.objects)
        {
            if (!clip.templates.TryGetValue(state.id, out var template)) continue;
            seen.Add(state.id);

            if (!objects.TryGetValue(state.id, out var nodes))
            {
                nodes = Build(template);
                objects[state.id] = nodes;
            }

            ReplayObjectState next = null;
            foreach (var s in b.objects)
                if (s.id == state.id) { next = s; break; }

            for (int i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (node == null) continue;
                if (node.activeSelf != state.active[i]) node.SetActive(state.active[i]);

                Vector3 pos = state.position[i];
                Quaternion rot = state.rotation[i];
                Vector3 scale = state.scale[i];
                if (next != null)
                {
                    pos = Vector3.Lerp(pos, next.position[i], k);
                    rot = Quaternion.Slerp(rot, next.rotation[i], k);
                    scale = Vector3.Lerp(scale, next.scale[i], k);
                }

                if (i == 0)
                {
                    node.transform.SetPositionAndRotation(pos, rot);
                    node.transform.localScale = scale;
                }
                else
                {
                    node.transform.localPosition = pos;
                    node.transform.localRotation = rot;
                    node.transform.localScale = scale;
                }

                var points = state.linePoints[i];
                if (points != null)
                {
                    var line = node.GetComponent<LineRenderer>();
                    if (line != null)
                    {
                        line.positionCount = points.Length;
                        line.SetPositions(points);
                        line.startColor = state.lineStart[i];
                        line.endColor = state.lineEnd[i];
                    }
                }

                if (state.lightIntensity[i] >= 0f)
                {
                    var light = node.GetComponent<Light>();
                    if (light != null) light.intensity = state.lightIntensity[i];
                }
            }
        }

        var gone = new List<int>();
        foreach (var pair in objects)
            if (!seen.Contains(pair.Key)) gone.Add(pair.Key);
        foreach (int id in gone)
        {
            var nodes = objects[id];
            if (nodes.Length > 0 && nodes[0] != null) Destroy(nodes[0]);
            objects.Remove(id);
        }
    }

    GameObject[] Build(ReplayObjectTemplate template)
    {
        using (PerfMarkers.ReplayObjects.Auto())
            return BuildNodes(template);
    }

    GameObject[] BuildNodes(ReplayObjectTemplate template)
    {
        var nodes = new GameObject[template.nodes.Length];
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = template.nodes[i];
            var go = new GameObject(i == 0 ? "ReplayObject" : "Node");
            if (n.parent >= 0 && n.parent < i && nodes[n.parent] != null)
                go.transform.SetParent(nodes[n.parent].transform, false);
            nodes[i] = go;

            if (!string.IsNullOrEmpty(n.mesh))
            {
                var mesh = FindMesh(n.mesh);
                if (mesh != null)
                {
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    var renderer = go.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = FindMaterial(n.material, n.color);
                }
            }

            if (n.hasLine)
            {
                var line = go.AddComponent<LineRenderer>();
                line.useWorldSpace = n.lineWorld;
                line.startWidth = n.lineStartWidth;
                line.endWidth = n.lineEndWidth;
                line.sharedMaterial = FindMaterial(n.material, Color.white, Fx.ParticleMaterial);
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            if (n.hasLight)
            {
                var light = go.AddComponent<Light>();
                light.type = (LightType)n.lightType;
                light.color = n.lightColor;
                light.range = n.lightRange;
                light.shadows = LightShadows.None;
            }

            if (n.text != null)
            {
                var text = go.AddComponent<TextMeshPro>();
                text.text = n.text;
                text.fontSize = n.textSize;
                text.color = n.textColor;
                text.alignment = TextAlignmentOptions.Center;
            }
        }
        return nodes;
    }

    // ---------------- udalosti ----------------

    void Fire(ReplayEvent e)
    {
        ghosts.TryGetValue(e.player, out var g);

        switch (e.type)
        {
            case ReplayEventType.Explosion: Fx.Explosion(e.p0, e.f0); break;
            case ReplayEventType.Sparks: Fx.Sparks(e.p0, e.color); break;
            case ReplayEventType.Impact: Fx.BulletImpact(e.p0, e.color, e.f0); break;
            case ReplayEventType.SurfaceMark:
                if (BulletHoleDecals.TryResolveSurface(e.p0, e.p1, out var surface))
                    BulletHoleDecals.Place(surface.collider, surface.point, surface.normal, (SurfaceMarkKind)e.a, e.f0);
                break;
            case ReplayEventType.Tracer: Fx.Tracer(e.p0, e.p1, e.color, e.flag); break;
            case ReplayEventType.SniperTracer:
                Fx.SniperTracer(e.p0, e.p1, e.a, e.flag, Mathf.Max(0f, time - e.time));
                break;
            case ReplayEventType.SpatialSound: Fx.PlaySpatial(FindSound(e.name), e.p0, e.f0, e.f1, e.f2); break;
            case ReplayEventType.GlobalSound: Fx.PlayGlobal(FindSound(e.name), e.f0); break;
            case ReplayEventType.Sfx:
                ProceduralSfx.PlayTracked(FindSound(e.name), e.p0, e.f0, e.f1 > 0f ? e.f1 : 30f,
                    spatial: true, pitch: e.f2 > 0f ? e.f2 : 1f, kind: ProceduralSfx.KindOf(FindSound(e.name)));
                break;
            case ReplayEventType.ProjectileSpawn:
                var weapon = FindWeapon(e.name);
                if (weapon != null) ProjectileVisual.Spawn(e.id + ProjectileIdOffset, e.p0, e.p1, weapon, e.p2);
                break;
            case ReplayEventType.ProjectileEnd:
                ProjectileVisual.End(e.id + ProjectileIdOffset, e.p0, e.a, FindWeapon(e.name), e.p1, e.p2, e.flag);
                break;
            case ReplayEventType.Voice:
                // presne jak zaznelo (bez preskakovani, kdyz mluvi vic postav); zacala-li pred klipem, od spravneho mista
                if (g != null && g.voice != null)
                    g.voice.PlayReplay(HeroRegistry.Get(g.hero), (VoiceKind)e.id, e.a, e.b, Mathf.Max(0f, -e.time), e.player == clip.povId);
                break;
            case ReplayEventType.Swing: if (g != null) g.held.Swing(1f, e.flag); break;
            case ReplayEventType.Taunt: if (g != null) g.held.PlayTaunt(); break;
            case ReplayEventType.SayWhatWave: SayWhatWave.Spawn(e.p0, e.p1, e.f0); break;
            case ReplayEventType.FearShow: if (g != null) FearMarker.Show(g.go.transform, e.f0); break;
            case ReplayEventType.Reload: if (g != null) g.held.PlayReload(e.f0); break;
            case ReplayEventType.BoltCycle: if (g != null) g.held.PlayBoltCycle(e.f0); break;
            case ReplayEventType.StopReload: if (g != null) g.held.StopReload(); break;
            case ReplayEventType.Kick: if (g != null) g.visual.PlayKick(e.f0); break;
            case ReplayEventType.Ultimate: if (g != null) { if (e.f0 > 0f) g.visual.PlayUltimate(e.f0); else g.visual.StopUltimate(); } break;
            case ReplayEventType.Ability: if (g != null) g.visual.PlayAbility((CharacterVisual.AbilityAnim)e.a, e.f0, e.f1, e.f2); break;
            case ReplayEventType.FirstPersonKick: if (view != null) FirstPersonKick.Play(view); break;
            // (HUD udalosti patri hraci, ktery nahraval - v killcamu je to obet, pohled je ale vraha)
            case ReplayEventType.HudHit: if (killcamVictim < 0) HudUI.NotifyHit(e.flag); break;
            case ReplayEventType.HudFlash: if (killcamVictim < 0) HudUI.NotifyFlash(e.f0); break;
            case ReplayEventType.HudSleep: if (killcamVictim < 0) HudUI.NotifySleep(e.f0); break;
            case ReplayEventType.HudTint: if (killcamVictim < 0) HudUI.NotifyTint(e.color, e.f0); break;
            case ReplayEventType.HudTrap: if (killcamVictim < 0) HudUI.NotifyTrap(e.name); break;
            case ReplayEventType.HudEnd: HudUI.EndOverlay(); break;
            case ReplayEventType.SmokePuff: SmokeCapsuleAbility.Puff(e.p0); break;
            case ReplayEventType.Storm:
            {
                var stormHero = HeroRegistry.Get(e.id);
                StormVisual.SpawnReplay(e.p0, e.p1, e.f0, e.f1, e.f2, e.color, stormHero != null ? stormHero.characterPrefab : null,
                    Mathf.Max(0f, time - e.time));
                break;
            }
            case ReplayEventType.Announce:
                if (e.player == clip.povId)
                {
                    var lines = (e.name ?? "").Split('\n');
                    if (e.flag) CaptureUI.Headline(lines[0], lines.Length > 1 ? lines[1] : "", e.color, e.f0);
                    else CaptureUI.Announce(lines[0], e.color, e.f0);
                }
                break;
            case ReplayEventType.KillFeed:
                var names = (e.name ?? "").Split('\n');
                MatchOverlayUI.AddKill(names[0], e.a, names.Length > 1 ? names[1] : "", e.b, e.flag, names.Length > 2 ? names[2] : "");
                break;
            case ReplayEventType.NanoAura: if (g != null) NanoAura.Set(g.go.transform, e.flag); break;
            case ReplayEventType.SleepShow: if (g != null) SleepMarker.Show(g.go.transform, e.f0); break;
            case ReplayEventType.StunShow: if (g != null) StunMarker.Show(g.go.transform, e.f0); break;
            case ReplayEventType.SleepHide: if (g != null) SleepMarker.Hide(g.go.transform); break;
        }
    }

    // ---------------- hledani assetu podle jmena ----------------

    // Generovane zvuky (ProceduralSfx) vzniknou az pri prvnim pouziti - vytvori se vsechny hned po spusteni hry
    // (v menu), ne az pri prvnim killcamu (synteza trvala desitky ms a killcam se pri startu zasekl).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void PrewarmGeneratedSounds() => GeneratedSounds();

    static List<AudioClip> GeneratedSounds()
    {
        var list = new List<AudioClip>();
        foreach (var property in typeof(ProceduralSfx).GetProperties(BindingFlags.Public | BindingFlags.Static))
            if (property.PropertyType == typeof(AudioClip))
            {
                AudioClip clipValue = null;
                try { clipValue = property.GetValue(null) as AudioClip; } catch { }
                if (clipValue != null) list.Add(clipValue);
            }
        return list;
    }

    // Seznam zvuku pro udalosti zaznamu: jednou za zivot prehravace; zvuk, ktery v nem chybi (nacten pozdeji),
    // ho necha jednou projit znovu (FindSound).
    bool lookupsReady;
    int lookupSession = -1;

    void PrepareLookups()
    {
        if (lookupsReady) return;
        lookupsReady = true;
        RefreshSounds();
    }

    // (jmena se ctou jen u zvuku, ktere jeste nejsou v indexu - driv se pri kazdem chybejicim zvuku cetla vsechna)
    void RefreshSounds()
    {
        using (PerfMarkers.ReplayLookups.Auto())
        {
            foreach (var clipValue in GeneratedSounds())
                if (clipValue != null) sounds[clipValue.name] = clipValue;
            foreach (var audio in Resources.FindObjectsOfTypeAll<AudioClip>()) IndexSound(audio);
        }
    }

    void IndexSound(AudioClip audio)
    {
        if (audio == null || !indexedAssets.Add(audio.GetEntityId())) return;
        if (!sounds.ContainsKey(audio.name)) sounds[audio.name] = audio;
    }

    // Materialy a meshe podle jmena: jeden pruchod vsemi nactenymi objekty za prehravani, a jen kdyz je potreba
    // (driv se prochazely vsechny materialy znovu u kazdeho noveho materialu zaznamu - prvni killcam se zasekl).
    // Index se jen doplnuje o objekty, ktere v nem jeste nejsou (cteni jmena je drahe - driv ~0,4 s pri prvnim
    // killcamu v zapase). Zaniknute materialy v nem zustanou jako null (hledani je preskakuje). Vetsinu predpocita
    // Prewarm po kouscich chvili po zacatku zapasu, prehravani pak doplni jen nove.
    readonly Dictionary<string, List<Material>> materialsByName = new Dictionary<string, List<Material>>();
    readonly Dictionary<string, Mesh> meshesByName = new Dictionary<string, Mesh>();
    readonly HashSet<EntityId> indexedAssets = new HashSet<EntityId>();
    int indexSession = -1;
    bool warming;

    void EnsureAssetIndex()
    {
        if (indexSession == session) return;
        indexSession = session;
        using (PerfMarkers.ReplayLookups.Auto())
        {
            foreach (var m in Resources.FindObjectsOfTypeAll<Material>()) IndexMaterial(m);
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>()) IndexMesh(m);
        }
    }

    void IndexMaterial(Material m)
    {
        if (m == null || !indexedAssets.Add(m.GetEntityId())) return;
        string key = m.name;
        if (!materialsByName.TryGetValue(key, out var list))
            materialsByName[key] = list = new List<Material>();
        list.Add(m);
    }

    void IndexMesh(Mesh m)
    {
        if (m == null || !indexedAssets.Add(m.GetEntityId())) return;
        if (!meshesByName.ContainsKey(m.name)) meshesByName[m.name] = m;
    }

    // Predpocitat index materialu a meshi (vola ReplayCapture chvili po zacatku zapasu): po kouscich, nejvys ~1 ms
    // za snimek. Kdyz mezitim zacne prehravani, doplni si zbytek samo (EnsureAssetIndex).
    public static void Prewarm()
    {
        if (instance == null)
            instance = new GameObject("ReplayPlayer").AddComponent<ReplayPlayer>();
        if (instance.warming || instance.clip != null) return;
        instance.StartCoroutine(instance.WarmIndex());
    }

    System.Collections.IEnumerator WarmIndex()
    {
        warming = true;
        const double BudgetMs = 1.0;
        var watch = new System.Diagnostics.Stopwatch();
        var materialList = Resources.FindObjectsOfTypeAll<Material>();
        yield return null;
        watch.Restart();
        for (int i = 0; i < materialList.Length; i++)
        {
            if (clip != null) { warming = false; yield break; }
            IndexMaterial(materialList[i]);
            if (watch.Elapsed.TotalMilliseconds > BudgetMs) { yield return null; watch.Restart(); }
        }
        var meshList = Resources.FindObjectsOfTypeAll<Mesh>();
        yield return null;
        watch.Restart();
        for (int i = 0; i < meshList.Length; i++)
        {
            if (clip != null) { warming = false; yield break; }
            IndexMesh(meshList[i]);
            if (watch.Elapsed.TotalMilliseconds > BudgetMs) { yield return null; watch.Restart(); }
        }
        var soundList = Resources.FindObjectsOfTypeAll<AudioClip>();
        yield return null;
        watch.Restart();
        for (int i = 0; i < soundList.Length; i++)
        {
            if (clip != null) { warming = false; yield break; }
            IndexSound(soundList[i]);
            if (watch.Elapsed.TotalMilliseconds > BudgetMs) { yield return null; watch.Restart(); }
        }
        warming = false;
    }

    AudioClip FindSound(string name)
    {
        if (string.IsNullOrEmpty(name)) return CollectedAudioBank.Find(name);
        if (sounds.TryGetValue(name, out var clipValue)) return clipValue;
        // nahravka nactena az po prvnim prochazeni: projit znovu (nejvys jednou za prehravani)
        if (lookupSession != session)
        {
            lookupSession = session;
            RefreshSounds();
            if (sounds.TryGetValue(name, out clipValue)) return clipValue;
        }
        return CollectedAudioBank.Find(name);
    }

    static WeaponDefinition FindWeapon(string name)
    {
        foreach (var hero in HeroRegistry.All)
            if (hero != null && hero.weapon != null && hero.weapon.name == name)
                return hero.weapon;
        return null;
    }

    Mesh FindMesh(string name)
    {
        if (meshes.TryGetValue(name, out var mesh)) return mesh;

        foreach (PrimitiveType type in System.Enum.GetValues(typeof(PrimitiveType)))
        {
            if (type.ToString() != name) continue;
            var temp = GameObject.CreatePrimitive(type);
            mesh = temp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(temp);
            break;
        }
        if (mesh == null)
        {
            EnsureAssetIndex();
            if (meshesByName.TryGetValue(name, out var found) && found != null) mesh = found;
        }

        meshes[name] = mesh;
        return mesh;
    }

    static bool SameColor(Material m, Color color)
    {
        Color c = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.HasProperty("_Color") ? m.color : Color.white;
        return Mathf.Abs(c.r - color.r) < 0.01f && Mathf.Abs(c.g - color.g) < 0.01f && Mathf.Abs(c.b - color.b) < 0.01f;
    }

    Material FindMaterial(string name, Color color, Material fallback = null)
    {
        string key = name + "|" + ColorUtility.ToHtmlStringRGBA(color);
        // (zniceny material z cache pryc - jinak by se kreslil fialove porad)
        if (materials.TryGetValue(key, out var material) && material != null) return material;
        material = null;

        // Podle jmena jen kdyz sedi i barva (obarvene materialy z Fx.Paint se jmenuji stejne jako jejich zaklad).
        // Vzdy vlastni kopie: nalezeny material muze patrit zivemu efektu (puls Mirkova skenu), ktery ho pri zaniku
        // znici - zaznam by pak kreslil zniceny material = fialove.
        List<Material> named = null;
        if (!string.IsNullOrEmpty(name) && !name.Contains("(Instance)"))
        {
            EnsureAssetIndex();
            materialsByName.TryGetValue(name, out named);
        }
        if (named != null)
            foreach (var m in named)
                if (m != null && SameColor(m, color))
                {
                    material = new Material(m) { name = m.name };
                    if (color.a < 0.99f)
                    {
                        material.color = color;
                        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
                    }
                    break;
                }

        // pruhledny efekt (puls Mirkova skenu, aury...): pruhledny material, ne neprusvitny - jinak by v POTG
        // zakryl obraz bilou/barevnou koulí
        if (material == null && fallback == null && color.a < 0.99f && Fx.ParticleMaterial != null)
        {
            material = new Material(Fx.ParticleMaterial) { mainTexture = null };
            material.color = color;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        }

        if (material == null)
            material = fallback != null ? fallback : Fx.NewLit(color);

        materials[key] = material;
        return material;
    }
}

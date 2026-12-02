using System.Collections.Generic;
using Unity.AI.Navigation;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.AI;

// Bot pro trenink a testovani: normalni postava hrace (stejny prefab), kterou na hostu misto klavesnice a mysi ridi
// tenhle "mozek". Pridava ho host v lobby (MatchManager.ServerAddBot). Komponenta existuje jen na hostu - ostatni
// hraci vidi bota jako kohokoli jineho.
// Chodi po mape (navigacni sit), hleda nepratele, miri (s reakcni dobou a nepresnosti), strili, uhyba do stran,
// pri malo zivotech jde pro lekarnicku a pouziva schopnosti hrdiny (virtualni klavesy pres HeroInput).
public partial class BotBrain : MonoBehaviour
{
    public static readonly List<BotBrain> All = new List<BotBrain>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        All.Clear();
        trails.Clear();
        trailFrame = -1;
        nextTrailSample = 0f;
    }

    public static bool IsBot(GameObject go) => go != null && go.TryGetComponent<BotBrain>(out _);

    // Postava, kterou ovlada hrac na tomhle pocitaci (ne bot, ktery na hostu taky "patri" hostovi).
    public static bool IsLocalHuman(NetworkBehaviour behaviour) => behaviour != null && behaviour.IsOwner && !IsBot(behaviour.gameObject);

    // ---------------- obtiznost ----------------
    // Prepina host v lobby (Lehci / Normalni / Tezsi); plati hned pro vsechny boty.
    public static int Difficulty = 1;
    public static readonly string[] DifficultyNames = { "Lehčí", "Normální", "Těžší" };
    static readonly float[] DiffReaction = { 1.6f, 1f, 0.6f };
    static readonly float[] DiffAim = { 1.9f, 1f, 0.55f };
    static readonly float[] DiffTurn = { 0.7f, 1f, 1.35f };
    static readonly float[] DiffView = { 0.8f, 1f, 1.15f };
    int appliedDifficulty = -1;
    float baseReaction, baseAim, baseTurn, baseView;

    void ApplyDifficulty()
    {
        int d = Mathf.Clamp(Difficulty, 0, 2);
        appliedDifficulty = d;
        reactionTime = baseReaction * DiffReaction[d];
        aimError = baseAim * DiffAim[d];
        turnSpeed = baseTurn * DiffTurn[d];
        viewDistance = baseView * DiffView[d];
    }

    public float reactionTime = 0.6f;     // s od spatreni do prvni strely
    public float turnSpeed = 180f;         // stupnu za sekundu
    public float aimError = 3f;          // stupnu (nahodna odchylka, meni se kazdou pul sekundu)
    public float viewDistance = 55f;
    public float memorySeconds = 11f;      // jak dlouho si pamatuje, kde naposledy videl nepritele
    public float burstSeconds = 0.7f;      // strili v davkach: tak dlouho strili, pak chvili ne
    public float burstPause = 0.6f;

    // ---------------- vystup pro FirstPersonController a WeaponShooting ----------------

    public Vector2 Move { get; private set; }
    public bool Run { get; private set; }
    public bool FireHeld { get; private set; }
    public bool FirePressedThisFrame => FireHeld && Time.frameCount - firePressedFrame <= 1;
    public float Yaw { get; private set; }
    public float Pitch { get; private set; }

    bool jumpRequest;
    public bool ConsumeJump()
    {
        bool j = jumpRequest;
        jumpRequest = false;
        return j;
    }

    int firePressedFrame = -10;

    void SetFire(bool held)
    {
        if (held && !FireHeld) firePressedFrame = Time.frameCount;
        FireHeld = held;
    }

    // ---------------- stav ----------------

    FirstPersonController fpc;
    WeaponShooting shooting;
    PlayerHero hero;
    PlayerTeam team;
    Health health;

    PlayerHero target;
    bool targetVisible;
    float seenSince = -1f;
    Vector3 targetLastPos, targetVelocity;
    float nextThink;

    readonly List<Vector3> path = new List<Vector3>();
    int corner;
    Vector3 pathGoal;
    float nextRepath;

    Vector2 aimOffset;
    float nextAimJitter;
    float strafeSign = 1f, nextStrafeSwitch;
    float chargeRelease = 0.8f;
    float burstUntil, pauseUntil;
    float lastSeenTime = -100f;
    Vector3 lastSeenPos;
    float lastHealth = -1f;

    Vector3 stuckCheckPos;
    float nextStuckCheck;
    int stuckCount;
    Vector3 wanderGoal;
    float nextWander;

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
        shooting = GetComponent<WeaponShooting>();
        hero = GetComponent<PlayerHero>();
        team = GetComponent<PlayerTeam>();
        health = GetComponent<Health>();
        if (fpc != null) fpc.Bot = this;
        if (shooting != null) shooting.Bot = this;
        Yaw = transform.eulerAngles.y;

        // kazdy bot je trochu jiny: agresivita, reakce, presnost
        aggression = Random.Range(0.5f, 1f);
        reactionTime *= Random.Range(0.8f, 1.35f);
        aimError *= Random.Range(0.8f, 1.35f);
        baseReaction = reactionTime; baseAim = aimError; baseTurn = turnSpeed; baseView = viewDistance;
        ApplyDifficulty();
        nextHunch = Time.time + Random.Range(8f, 20f);
    }

    // ---------------- "lidske" chovani ----------------

    // 0 = opatrny (drzi pozici, strili z dalky), 1 = dravec (jde po nepritelich)
    float aggression;
    const int MaxChasers = 3;            // za jednim hracem se aktivne zenou nejvys tri boti
    const float HearDistance = 35f;

    // tusena poloha nepritele (slysel strelbu / tuseni) - jde se tam podivat
    Vector3 investigatePos;
    float investigateUntil = -1f;
    float nextHunch;

    // Strelba slysitelna pro boty (vola server pri kazdem vystrelu).
    public static void HearShot(Vector3 position, GameObject shooter)
    {
        foreach (var bot in All)
        {
            if (bot == null || bot.gameObject == shooter || Combat.SameTeam(bot.gameObject, shooter)) continue;
            if (bot.target != null && bot.targetVisible) continue;
            if (Vector3.Distance(bot.transform.position, position) > HearDistance) continue;
            bot.Investigate(position, 6f);
        }
    }

    void Investigate(Vector3 position, float seconds)
    {
        Vector2 jitter = Random.insideUnitCircle * 4f;
        investigatePos = position + new Vector3(jitter.x, 0f, jitter.y);
        investigateUntil = Time.time + seconds;
    }

    // Kolik jinych botu se ted aktivne zene za timhle hracem.
    static int ChasersOf(PlayerHero victim, BotBrain except)
    {
        int count = 0;
        foreach (var bot in All)
            if (bot != null && bot != except && bot.target == victim && bot.chasing) count++;
        return count;
    }

    bool chasing;

    // Obcas "tuseni", kde je nepritel (jako hrac, ktery ví, odkud prisli): jde do jeho oblasti, ne primo na nej.
    void Hunch()
    {
        if (Time.time < nextHunch) return;
        nextHunch = Time.time + Mathf.Lerp(28f, 12f, aggression) * Random.Range(0.7f, 1.3f);
        if (target != null || Time.time < investigateUntil || Random.value > 0.35f + aggression * 0.5f) return;

        PlayerHero pick = null;
        float best = float.MaxValue;
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsJoining || other.IsUntargetable || Combat.SameTeam(gameObject, other.gameObject)) continue;
            float d = Vector3.Distance(transform.position, other.transform.position) * Random.Range(0.7f, 1.3f);
            if (d < best) { best = d; pick = other; }
        }
        if (pick == null) return;
        Vector2 jitter = Random.insideUnitCircle * 10f;
        investigatePos = pick.transform.position + new Vector3(jitter.x, 0f, jitter.y);
        investigateUntil = Time.time + 12f;
    }

    void OnEnable() { if (!All.Contains(this)) All.Add(this); }
    void OnDisable() => All.Remove(this);

    // ---------------- schopnosti (virtualni klavesy) ----------------

    readonly float[] pressAt = { -10f, -10f, -10f, -10f, -10f, -10f };
    readonly float[] holdUntil = new float[6];
    float nextAbilityThink;

    // Schopnost se pta, jestli bot "zmackl" klavesu (stisk plati chvili, dokud si ho schopnost nevezme).
    public bool ConsumePress(HeroInput.Key key)
    {
        int i = (int)key;
        if (Time.time - pressAt[i] > 0.25f) return false;
        pressAt[i] = -10f;
        return true;
    }

    public bool IsHeld(HeroInput.Key key) => Time.time < holdUntil[(int)key];

    void Press(HeroInput.Key key, float hold = 0.12f)
    {
        pressAt[(int)key] = Time.time;
        holdUntil[(int)key] = Time.time + hold;
    }

    static float Reach(AbilityDefinition ability, float fallback) =>
        ability != null && ability.range > 0.5f && ability.range < 60f ? ability.range : fallback;


    // ---------------- role: healer / strelec na dalku / ostatni ----------------

    enum Role { Fighter, Ranged, Support }

    // Healer: zbran leci spoluhrace (Anna) nebo hrdina s aurou (Bard). Na dalku: odstrel, luk, puska s priblizenim.
    Role CurrentRole(WeaponDefinition weapon)
    {
        var def = hero != null ? hero.Hero : null;
        if (def == null || weapon == null) return Role.Fighter;
        if (weapon.allyHeal > 0f || def.secondaryAbilityKind == AbilityKind.Crossfade) return Role.Support;
        if (!weapon.IsMelee && (weapon.HasScopedShot || weapon.IsCharged || weapon.scopeFov > 0f)) return Role.Ranged;
        return Role.Fighter;
    }

    static void RangedBand(WeaponDefinition weapon, out float min, out float max)
    {
        min = Mathf.Clamp(weapon.falloffStart > 0f ? weapon.falloffStart : 15f, 12f, 25f);
        max = min + 20f;
    }

    // spoluhraci (3x za sekundu): kdo potrebuje leceni nejvic (zraneni + blizkost)
    readonly List<PlayerHero> allies = new List<PlayerHero>();
    PlayerHero healTarget;
    bool healVisible;

    static bool IsSupportHero(PlayerHero p)
    {
        var def = p != null ? p.Hero : null;
        return def != null && ((def.weapon != null && def.weapon.allyHeal > 0f) || def.secondaryAbilityKind == AbilityKind.Crossfade);
    }

    // Je s kym hrat jako healer: nekdo zraneny, nebo spoluhrac, ktery neni healer.
    bool HasSupportAnchor()
    {
        if (healTarget != null) return true;
        foreach (var ally in allies)
            if (!IsSupportHero(ally)) return true;
        return false;
    }

    static float HealthFraction(PlayerHero p)
    {
        var h = p != null ? p.GetComponent<Health>() : null;
        return h != null && h.maxHealth > 0f ? h.currentHealth.Value / h.maxHealth : 1f;
    }

    void ScanAllies(Vector3 eye)
    {
        allies.Clear();
        healTarget = null;
        float best = float.MaxValue;
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsJoining || !Combat.SameTeam(gameObject, other.gameObject)) continue;
            var otherHealth = other.GetComponent<Health>();
            if (otherHealth == null || otherHealth.currentHealth.Value <= 0f) continue;
            allies.Add(other);
            float fraction = HealthFraction(other);
            float distance = Vector3.Distance(transform.position, other.transform.position);
            if (fraction >= 0.92f || distance > 45f) continue;
            float score = fraction + distance / 120f;
            if (score < best)
            {
                best = score;
                healTarget = other;
            }
        }
        healVisible = healTarget != null && CanSee(eye, healTarget);
    }

    // Healer: drzi se kousek za spoluhracem, ktery leceni potrebuje (jinak za tim, kdo je nejbliz boji / bodu).
    Vector3 supportSpot;
    Vector3 supportAnchorPos;
    float nextSupportSpot;

    Vector3 SupportSpot(MatchManager match, bool aura)
    {
        PlayerHero anchor = healTarget;
        if (anchor == null)
        {
            Vector3 front = target != null ? (targetVisible ? target.transform.position : lastSeenPos)
                : match != null && (match.IsAttackMode || match.IsPushMode) ? match.ObjectivePosition : transform.position;
            float best = float.MaxValue;
            foreach (var ally in allies)
            {
                if (ally == null || !ally.IsSpawned || IsSupportHero(ally)) continue;   // cached ally may disconnect before the next scan
                float score = Vector3.Distance(ally.transform.position, front) + Vector3.Distance(ally.transform.position, transform.position) * 0.5f;
                if (score < best) { best = score; anchor = ally; }
            }
        }
        if (anchor == null) return transform.position;

        Vector3 anchorPos = anchor.transform.position;
        if (Time.time >= nextSupportSpot || Vector3.Distance(anchorPos, supportAnchorPos) > 3f)
        {
            nextSupportSpot = Time.time + Random.Range(1f, 2f);
            supportAnchorPos = anchorPos;
            Vector3 threat = target != null ? (targetVisible ? target.transform.position : lastSeenPos) : anchorPos + anchor.transform.forward * 10f;
            Vector3 away = anchorPos - threat;
            away.y = 0f;
            away = away.sqrMagnitude > 0.01f ? away.normalized : -anchor.transform.forward;
            Vector3 side = Vector3.Cross(Vector3.up, away) * Random.Range(-2f, 2f);
            Vector3 candidate = anchorPos + away * (aura ? 2.5f : 5f) + side;
            supportSpot = NavMesh.SamplePosition(candidate, out var hit, 2.5f, BotNavigation.Filter) ? hit.position : anchorPos;
        }
        return supportSpot;
    }

    // Strelec na dalku: misto s vyhledem na cil (nepritel / bod), v pasmu dosahu zbrane, radeji vys,
    // nedaleko od bota a ne na stejnem miste jako jini boti.
    class Spot { public Vector3 position, focus; public float next, arrivedAt = -1f, hold; public bool valid; }
    readonly Spot combatSpot = new Spot();
    readonly Spot watchSpot = new Spot();

    Vector3 FiringSpot(Spot cache, Vector3 focus, float minR, float maxR)
    {
        // na miste chvili vyckat; kdyz odtud nikoho nevidi, jit vykouknout jinam (ne kempit porad na jednom miste)
        bool atSpot = cache.valid && Vector3.Distance(transform.position, cache.position) < 1.8f;
        if (atSpot && cache.arrivedAt < 0f)
        {
            cache.arrivedAt = Time.time;
            cache.hold = Random.Range(3.5f, 7f);
        }
        bool stale = atSpot && !targetVisible && Time.time - cache.arrivedAt > cache.hold;
        lookFocus = focus;
        lookFocusUntil = Time.time + 0.5f;
        if (!stale && cache.valid && Time.time < cache.next && Vector3.Distance(focus, cache.focus) < 6f) return cache.position;
        Vector3 previous = cache.valid ? cache.position : Vector3.one * 1e6f;
        cache.arrivedAt = -1f;
        cache.next = Time.time + Random.Range(4f, 7f);
        cache.focus = focus;

        Vector3 focusEye = focus + Vector3.up * 1.2f;
        Vector3 ourSide = transform.position - focus;
        ourSide.y = 0f;
        float baseAngle = ourSide.sqrMagnitude > 0.01f ? Mathf.Atan2(ourSide.x, ourSide.z) * Mathf.Rad2Deg : Random.Range(0f, 360f);
        float mid = (minR + maxR) * 0.5f;

        bool found = false;
        float bestScore = float.MinValue;
        Vector3 best = transform.position;
        for (int i = 0; i < 14; i++)
        {
            Vector3 candidate;
            if (i == 0)
            {
                if (stale) continue;
                candidate = transform.position;   // zustat, kde je (kdyz je to dobre misto)
            }
            else
            {
                float angle = (baseAngle + Random.Range(-85f, 85f)) * Mathf.Deg2Rad;
                candidate = focus + new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * Random.Range(minR, maxR);
            }
            if (!NavMesh.SamplePosition(candidate, out var hit, 3f, BotNavigation.Filter)) continue;
            Vector3 p = hit.position;
            float d = Vector3.Distance(p, focus);
            if (d < minR * 0.7f || d > maxR * 1.25f) continue;
            if (Physics.Linecast(p + Vector3.up * 1.6f, focusEye, out RaycastHit block, ~0, QueryTriggerInteraction.Ignore)
                && block.collider.GetComponentInParent<PlayerHero>() == null) continue;   // bez vyhledu

            float score = (p.y - focus.y) * 1.5f - Vector3.Distance(p, transform.position) * 0.35f - Mathf.Abs(d - mid) * 0.1f;
            foreach (var bot in All)
                if (bot != this && bot.combatSpot.valid && Vector3.Distance(p, bot.combatSpot.position) < 4f) score -= 5f;
            if (Vector3.Distance(p, previous) < 6f) score -= stale ? 25f : 0f;   // vykouknout odjinud
            if (score > bestScore)
            {
                bestScore = score;
                best = p;
                found = true;
            }
        }
        cache.valid = found;
        cache.position = found ? best : focus;
        if (!found) cache.next = Time.time + 1.5f;   // nic s vyhledem: jit bliz a brzy zkusit znovu
        return cache.position;
    }

    // Kam se divat, kdyz strelec stoji na miste a ceka (oblast nepritele / bod), s pomalym rozhlizenim.
    Vector3 lookFocus;
    float lookFocusUntil;

    // Schopnost mirena na spoluhrace (Annino posileni, granat): chvili na nej mirit, pak zmacknout.
    PlayerHero aimAlly;
    HeroInput.Key aimAllyKey;
    float aimAllyUntil;

    void AimAllyAndPress(PlayerHero ally, HeroInput.Key key)
    {
        aimAlly = ally;
        aimAllyKey = key;
        aimAllyUntil = Time.time + 1f;
    }

    // Healer: leceni a podpora maji prednost pred utokem.
    void SupportAbilities(HeroDefinition def, float hp, bool combat, Vector3 eye)
    {
        if (def.secondaryAbilityKind == AbilityKind.Crossfade)
        {
            var bard = GetComponent<BardAbility>();
            if (bard == null) return;
            float radius = def.secondaryAbility != null && def.secondaryAbility.radius > 0.5f ? def.secondaryAbility.radius : 10f;
            int inAura = 0, hurt = 0;
            float lowest = hp, sum = hp;
            foreach (var ally in allies)
            {
                if (Vector3.Distance(ally.transform.position, transform.position) > radius) continue;
                float f = HealthFraction(ally);
                inAura++;
                sum += f;
                if (f < 0.9f) hurt++;
                lowest = Mathf.Min(lowest, f);
            }
            if (hp < 0.9f) hurt++;

            // rytmus: leceni, kdyz je nekdo zraneny nebo se bojuje; jinak zrychleni (presun)
            bool wantSpeed = hurt == 0 && !combat && healTarget == null;
            if (bard.SpeedMode != wantSpeed) Press(HeroInput.Key.Shift);
            else if (!wantSpeed && (hurt >= 2 || lowest < 0.45f)) Press(HeroInput.Key.E);   // zesileni leceni

            // koncert (stit): vic spoluhracu v boji a zranenych
            if (hero.UltReady && combat && inAura >= 1 && sum / (inAura + 1) < 0.65f)
                Press(HeroInput.Key.Q, 0.15f);

            // basovy uder: nepritel tesne u nej
            if (combat && target != null && def.rmbAbility != null && Vector3.Distance(transform.position, target.transform.position) < Reach(def.rmbAbility, 8f) * 0.8f)
                Press(HeroInput.Key.RightMouse);
            return;
        }

        // Anna
        if (def.abilityKind == AbilityKind.NanoBoost && def.ability != null && hero.UltReady && aimAlly == null)
        {
            // posileni: na spoluhrace, ktery bojuje (nebo je zraneny), s vyhledem a v dosahu
            PlayerHero pick = null;
            foreach (var ally in allies)
            {
                float d = Vector3.Distance(ally.transform.position, transform.position);
                if (d > Mathf.Max(8f, def.ability.range * 0.9f) || !CanSee(eye, ally)) continue;
                if (combat || HealthFraction(ally) < 0.6f) { pick = ally; break; }
            }
            if (pick != null)
            {
                AimAllyAndPress(pick, HeroInput.Key.Q);
                return;
            }
        }

        if (def.altAbilityKind == AbilityKind.BioticGrenade && def.altAbility != null && aimAlly == null)
        {
            float reach = Reach(def.altAbility, 20f);
            // granat na zraneneho spoluhrace (leci i okoli)
            if (healTarget != null && healVisible && HealthFraction(healTarget) < 0.6f
                && Vector3.Distance(healTarget.transform.position, transform.position) < reach)
            {
                AimAllyAndPress(healTarget, HeroInput.Key.E);
                return;
            }
            // jinak na nepritele, kdyz na nej miri
            if (combat && target != null && Vector3.Distance(target.transform.position, transform.position) < reach && Random.value < 0.35f)
            {
                Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
                if (Vector3.Angle(forward, target.transform.position + Vector3.up * 1.2f - eye) < 12f) Press(HeroInput.Key.E);
            }
        }

        // uspavaci sipka: obrana, kdyz je nepritel blizko
        if (def.secondaryAbilityKind == AbilityKind.SleepDart && combat && target != null
            && Vector3.Distance(target.transform.position, transform.position) < 12f)
        {
            Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
            if (Vector3.Angle(forward, target.transform.position + Vector3.up * 1.2f - eye) < 8f) Press(HeroInput.Key.Shift);
        }
    }

    // Anna: strelba do spoluhrace (leci ho).
    bool healing;
    bool healPhase;
    float nextHealSwitch;

    void HealShoot(Vector3 eye)
    {
        Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
        bool aligned = Vector3.Angle(forward, healTarget.transform.position + Vector3.up * 1.2f - eye) < 3f + aimError * 0.5f;
        SetFire(aligned && !FireHeld);   // po jedne rane
    }

    // Kdy co zmacknout: ultimatku na nepritele v dosahu, E a PTM v boji na zamereneho nepritele, Shift pri pribliazeni.
    // (Kdyz je schopnost na cooldownu, stisk prosté nic neudela.)
    void UseAbilities(WeaponDefinition weapon, bool combat, bool chase)
    {
        if (Time.time < nextAbilityThink || hero == null || hero.Hero == null) return;
        nextAbilityThink = Time.time + Random.Range(0.35f, 0.75f);
        var def = hero.Hero;
        float hp = health != null && health.maxHealth > 0f ? health.currentHealth.Value / health.maxHealth : 1f;

        // Sindel kaze ve vzduchu: omraceni (hak, sipka, umlceni) ho prerusi
        if (TryInterrupt(def)) return;

        if (CurrentRole(weapon) == Role.Support)
        {
            Vector3 supportEye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f;
            SupportAbilities(def, hp, combat, supportEye);
            return;
        }

        // leceni (Viktorovo pole) i bez boje, kdyz je zraneny
        if (def.altAbility != null && def.altAbilityKind == AbilityKind.HealField && hp < 0.6f)
            Press(HeroInput.Key.E);

        if (!combat || target == null) return;
        Vector3 eye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f;
        Vector3 toTarget = target.transform.position + Vector3.up * 1.2f - eye;
        float distance = toTarget.magnitude;
        Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
        bool aligned = Vector3.Angle(forward, toTarget) < 15f;
        if (!aligned || Time.time - seenSince < reactionTime) return;

        // ultimatka: nepritel v dosahu, bot neni skoro mrtvy (Sindel: jen kdyz v kruhu stoji aspon dva, nebo je nepritel jediny)
        bool ultWorth = def.abilityKind != AbilityKind.Ezekiel || EzekielWorth(def.ability);
        if (def.ability != null && hero.UltReady && ultWorth && distance < Reach(def.ability, 20f) && hp > 0.25f && Random.value < 0.5f + aggression * 0.3f)
        {
            Press(HeroInput.Key.Q, 0.15f);
            return;
        }

        // E (utocna) - Maxuv stin ridi HeroTactics
        if (def.altAbility != null && def.altAbilityKind != AbilityKind.HealField && def.altAbilityKind != AbilityKind.ShadowStep
            && distance < Reach(def.altAbility, 18f) && Random.value < 0.45f)
            Press(HeroInput.Key.E);

        // PTM
        if (def.rmbAbility != null && distance < Reach(def.rmbAbility, 15f) && Random.value < 0.4f)
            Press(HeroInput.Key.RightMouse, 0.15f);

        // Shift: priblizit se k nepriteli (vypady, skoky). Ne hak (sniper by se pritahl k nepriteli), nalozku
        // a skoky, ktere slouzi k utekum / ocisteni (ty ridi HeroTactics).
        bool shiftEngage = def.secondaryAbilityKind != AbilityKind.Grapple && def.secondaryAbilityKind != AbilityKind.Mine
            && def.secondaryAbilityKind != AbilityKind.RighteousLeap && def.secondaryAbilityKind != AbilityKind.Dash;
        if (def.secondaryAbility != null && shiftEngage && chase && distance > PreferredRange(weapon) + 4f && Random.value < 0.45f)
            Press(HeroInput.Key.Shift);
    }

    // ---------------- takticke pouziti schopnosti podle hrdiny ----------------

    Vector3? abilityLook;          // schopnost potrebuje mirit jinam nez zbran (Povuv dopad)
    float blockUntil, nextBlock;   // Povuv blok (drzi PTM)
    float nextTactic;
    float cleanseAt = -1f;
    float leapAimSince = -1f;

    // Sindel: z omraceni, uspani nebo pasti se vyprosti spravedlivym skokem (po kratke "lidske" reakci).
    void TryCleanse()
    {
        var def = hero != null ? hero.Hero : null;
        if (def == null || def.secondaryAbilityKind != AbilityKind.RighteousLeap || fpc.IsDead) { cleanseAt = -1f; return; }
        var match = MatchManager.Instance;
        if (match == null || match.IsLobby || match.IsOver) return;
        bool stuck = fpc.Stunned || fpc.Rooted;
        if (!stuck) { cleanseAt = -1f; return; }
        if (cleanseAt < 0f) cleanseAt = Time.time + reactionTime * Random.Range(0.6f, 1.2f);
        else if (Time.time >= cleanseAt)
        {
            Press(HeroInput.Key.Shift);
            cleanseAt = Time.time + 1f;   // kdyby skok jeste nesel (cooldown), zkusit znovu
        }
    }

    void HeroTactics(bool combat, bool chase, bool escaping)
    {
        abilityLook = null;
        var def = hero != null ? hero.Hero : null;
        if (def == null) return;
        Vector3 eye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f;
        float hp = health != null && health.maxHealth > 0f ? health.currentHealth.Value / health.maxHealth : 1f;

        // Pova - Ohnivy dopad: ve vzduchu zamirit na cil a dopad potvrdit (bez potvrzeni ultimatka propadne)
        var leap = def.abilityKind == AbilityKind.LeapStrike ? GetComponent<LeapStrikeAbility>() : null;
        if (leap != null && leap.IsActive)
        {
            if (leapAimSince < 0f) leapAimSince = Time.time;
            Vector3 spot = target != null ? (targetVisible ? target.transform.position : lastSeenPos)
                : transform.position + Quaternion.Euler(0f, Yaw, 0f) * Vector3.forward * 8f;
            abilityLook = spot + Vector3.up * 0.3f;
            Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
            // az je nahore (vystup ~0,7 s) a miri: potvrdit; nejpozdeji pred koncem mireni
            if (Time.time - leapAimSince > 1.1f && (Vector3.Angle(forward, abilityLook.Value - eye) < 6f || Time.time - leapAimSince > 2.6f))
                Press(HeroInput.Key.LeftMouse);
            return;
        }
        leapAimSince = -1f;

        // Honza - balvan: odpalit, kdyz se valí u nepritele (nebo uz skoro dojel)
        var boulder = def.abilityKind == AbilityKind.Boulder ? GetComponent<BoulderAbility>() : null;
        if (boulder != null && boulder.IsActive)
        {
            float blast = def.ability != null ? def.ability.radius : 6f;
            if (boulder.IsRolling && (EnemyWithin(boulder.BoulderPosition, blast * 0.55f) || boulder.TimeLeft < 0.4f))
                Press(HeroInput.Key.LeftMouse);
            return;
        }

        if (Time.time < nextTactic) return;
        nextTactic = Time.time + Random.Range(0.15f, 0.3f);
        float distance = target != null ? Vector3.Distance(transform.position, target.transform.position) : 999f;
        Vector3 aimForward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
        bool aimed = target != null && targetVisible && Vector3.Angle(aimForward, target.transform.position + Vector3.up * 1.2f - eye) < 10f;

        // Honza - nalozka: hodit pod nohy nepritele, odpalit, kdyz u nektere stoji nepritel
        if (def.secondaryAbilityKind == AbilityKind.Mine)
        {
            var mines = GetComponent<MineAbility>();
            if (mines != null)
            {
                if (mines.IsActive)
                {
                    minePositions.Clear();
                    mines.MinePositions(minePositions);
                    foreach (var mine in minePositions)
                        if (EnemyWithin(mine, mines.BlastRadius * 0.75f)) { Press(HeroInput.Key.RightMouse); break; }
                }
                if (combat && aimed && distance > 4f && distance < 18f && mines.Charges > 0 && Random.value < 0.3f)
                    Press(HeroInput.Key.Shift);
            }
        }

        // Pova - blok: kdyz dostava zasahy a ma malo zivotu (zablokuje vetsinu, pak zase utoci)
        if (def.blockAbility != null && combat && hp < 0.5f && Time.time >= nextBlock && hero.ServerSecondsSinceHitBy(target.gameObject) < 0.6f)
        {
            blockUntil = Time.time + Random.Range(0.8f, 1.6f);
            nextBlock = blockUntil + Random.Range(2.5f, 5f);
        }

        // Max - stinova forma: utek pri malo zivotech, nebo cesta k nepriteli (projde zdi)
        if (def.altAbilityKind == AbilityKind.ShadowStep && def.altAbility != null && target != null)
        {
            var max = GetComponent<MaxAbility>();
            bool ready = max != null && !max.InShadow && max.StepRemaining <= 0f;
            if (ready && ((combat && hp < 0.35f) || (chase && distance > 10f && distance < 30f && Random.value < 0.25f)))
                Press(HeroInput.Key.E);
        }

        // uskoky / vyskoky (Viktor, Mirek): utek, kdyz ustupuje; Viktor jim i prebiji prazdny zasobnik
        if (def.secondaryAbilityKind == AbilityKind.Dash && def.secondaryAbility != null)
        {
            bool empty = combat && shooting != null && shooting.MaxAmmo > 0 && shooting.CurrentAmmo == 0;
            if (escaping || empty || (combat && hero.ServerSecondsSinceHitBy(target.gameObject) < 0.4f && Random.value < 0.15f))
                Press(HeroInput.Key.Shift);
        }

        // Sindel: spravedlivy skok i jako uhyb pri ustupu (past / omraceni resi TryCleanse)
        if (def.secondaryAbilityKind == AbilityKind.RighteousLeap)
        {
            TryCleanse();
            if (escaping && Random.value < 0.5f) Press(HeroInput.Key.Shift);
        }

        // Kondulic - infravize: hlavne kdyz nikoho nevidi a nevi, kde jsou (odhali vsechny pro cely tym)
        if (def.abilityKind == AbilityKind.Infra && hero.UltReady && !combat && Time.time - lastSeenTime > 4f && Random.value < 0.08f)
            Press(HeroInput.Key.Q, 0.15f);
    }

    bool EnemyWithin(Vector3 point, float radius)
    {
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsUntargetable || Combat.SameTeam(gameObject, other.gameObject)) continue;
            var h = other.GetComponent<Health>();
            if (h == null || h.currentHealth.Value <= 0f) continue;
            if (Vector3.Distance(other.transform.position + Vector3.up * 0.9f, point) <= radius) return true;
        }
        return false;
    }

    // ---------------- rozhodovani ----------------

    void Update()
    {
        using var perfScope = PerfMarkers.BotAi.Auto();
        if (fpc == null || !fpc.IsSpawned || !fpc.IsServer) return;
        if (appliedDifficulty != Difficulty) ApplyDifficulty();

        var match = MatchManager.Instance;
        bool active = match != null && !match.IsLobby && !match.IsOver && !fpc.CannotAct;
        if (!active)
        {
            Move = Vector2.zero;
            Run = false;
            SetFire(false);
            TryCleanse();   // Sindel se z omraceni / uspani vyprosti skokem
            return;
        }

        if (Time.time >= nextThink)
        {
            nextThink = Time.time + 0.2f;
            var thinkWeapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
            viewDistance = thinkWeapon != null && CurrentRole(thinkWeapon) == Role.Ranged ? 95f : 55f;
            PickTarget();
            ScanAllies(fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f);
        }
        TrackTarget();

        var weapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
        Vector3 feet = transform.position;

        // kam jit
        Vector3 goal;
        bool combat = target != null && targetVisible;
        HealthGoal(out bool wantsHealth, out Vector3 healthPos);
        BuffGoal(out bool wantsBuff, out Vector3 buffPos);

        // Utok a obrana: hlavni je bod. Bot strili na kazdeho, koho vidi, ale za nepritelem daleko od bodu
        // nebezi (jen do 'leash' metru od bodu); kdyz je na bodu potreba (zabirani / obrana), drzi se na nem.
        bool hasObjective = Objective(match, out Vector3 objective, out float leash, out bool holdPoint);
        bool chase = target != null;
        if (hasObjective && target != null && Vector3.Distance(target.transform.position, match.ObjectivePosition) > leash)
            chase = false;
        if (holdPoint)
            chase = false;
        // nezenou se vsichni: kdyz uz jdou dva jini, opatrny bot zustane a strili, kdyz vidi
        bool melee = weapon != null && weapon.IsMelee;   // na blizko musi dojit, jinak nic neudela
        if (chase && !melee && !chasing && ChasersOf(target, this) >= MaxChasers && aggression < 0.85f)
            chase = false;
        // opatrny bot za nepritelem, ktereho uz nevidi, nejde (jen dravec ho hleda)
        if (chase && !targetVisible && aggression < 0.6f && !melee)
            chase = false;
        Role role = CurrentRole(weapon);
        bool supporting = role == Role.Support && HasSupportAnchor();
        // healer se za nepratelem nezene - drzi se u svych (strili, kdyz vidi)
        // healer se drzi u svych; za nepritelem jde jen kousek (do 18 m), kdyz ho vidi a nikdo nepotrebuje leceni
        if (supporting)
            chase = chase && healTarget == null && targetVisible && Vector3.Distance(transform.position, target.transform.position) < 18f;
        chasing = chase;
        chaseTarget = chase ? target : null;
        RecordTrails();
        Hunch();
        float minR = 0f, maxR = 0f;
        if (role == Role.Ranged) RangedBand(weapon, out minR, out maxR);

        // malo zivotu, lekarnicka nikde a nepritel na dohled: couvnout od nej (a strilet dal), ne bojovat do posledniho
        bool retreating = !wantsHealth && combat && target != null && health != null
            && health.currentHealth.Value < health.maxHealth * 0.3f && !(weapon != null && weapon.IsMelee && aggression > 0.85f);
        // nebezpeci (Sindeluv kruh, smrst, nalozky, tancici Mosino): uhnout ven
        Vector3 fleeDir = Vector3.zero;
        bool fleeing = team != null && InDanger(transform.position, out fleeDir);
        if (fleeing)
        {
            chase = false;
            chasing = false;
            goal = transform.position + fleeDir * 7f;
        }
        else if (retreating)
        {
            Vector3 away = transform.position - target.transform.position;
            away.y = 0f;
            chase = false;
            chasing = false;
            goal = AroundPoint(transform.position + away.normalized * 9f, 2f);
        }
        else if (wantsHealth)
            goal = healthPos;
        else if (wantsBuff && !combat && !holdPoint)
            goal = buffPos;
        else if (supporting)
            goal = SupportSpot(match, role == Role.Support && weapon.allyHeal <= 0f);
        else if (chase && role == Role.Ranged)
            goal = FiringSpot(combatSpot, targetVisible ? target.transform.position : lastSeenPos, minR, maxR);
        else if (chase)
            goal = targetVisible ? target.transform.position : lastSeenPos;
        else if (hasObjective)
            goal = objective;
        else if (combat)
            goal = transform.position;              // drzi pozici a strili (opatrny / uz jdou jini)
        else if (Time.time < investigateUntil)
        {
            // slysel strelbu / tusi, kde nepritel je (strelec na dalku si najde misto s vyhledem tam)
            goal = role == Role.Ranged ? FiringSpot(watchSpot, investigatePos, minR, maxR) : investigatePos;
            if (Vector3.Distance(transform.position, investigatePos) < 3f) investigateUntil = -1f;
        }
        else
            goal = IdleGoal(match);

        if (Time.time >= nextStrafeSwitch)
        {
            // nepravidelne ADAD: v boji kratke uskoky, mimo boj delsi
            nextStrafeSwitch = Time.time + (combat ? Random.Range(0.3f, 1.1f) : Random.Range(0.8f, 2f));
            strafeSign = combat && Random.value < 0.7f ? -strafeSign : (Random.value < 0.5f ? -1f : 1f);
            // obcas v boji vyskoci (hlavne dravci) - tezsi cil
            if (combat && Random.value < 0.08f + aggression * 0.12f) jumpRequest = true;
        }

        // do nepratelske spawn stodoly se nedostane (dvere) - nejit tam, pockat venku
        if (team != null && SpawnBarn.BlockedFor(team.teamId.Value, goal) && !SpawnBarn.BlockedFor(team.teamId.Value, transform.position))
        {
            goal = transform.position;
            chasing = false;
            chaseTarget = null;
        }

        // zaseknuty: chvili objizdka
        if (Time.time < detourUntil)
            goal = detourGoal;

        Vector3 moveDir = Vector3.zero;
        if (combat && chase && role == Role.Ranged && !wantsHealth && Time.time >= detourUntil)
        {
            // na dalku: dojit na misto s vyhledem a odtud strilet, jen lehce uhybat; kdyz je nepritel moc blizko, couvat
            float distance = Vector3.Distance(feet, target.transform.position);
            Vector3 toTarget = target.transform.position - feet;
            toTarget.y = 0f;
            Vector3 side = Vector3.Cross(Vector3.up, toTarget.normalized);
            Vector3 toSpot = goal - feet;
            toSpot.y = 0f;
            bool atSpot = toSpot.magnitude <= 1.2f;
            Vector3 approach = atSpot ? Vector3.zero : FollowPath(goal);
            if (distance < minR * 0.5f) approach = -toTarget.normalized;
            moveDir = approach + side * strafeSign * (atSpot ? 0.45f : 0.15f);
        }
        else if (combat && chase && !wantsHealth && weapon != null && Time.time >= detourUntil)
        {
            // v boji: drzet vzdalenost podle zbrane a uhybat do stran
            float distance = Vector3.Distance(feet, target.transform.position);
            float preferred = PreferredRange(weapon);
            Vector3 toTarget = target.transform.position - feet;
            toTarget.y = 0f;
            Vector3 side = Vector3.Cross(Vector3.up, toTarget.normalized);
            Vector3 approach = distance > preferred + 2f ? FollowPath(goal) : distance < preferred - 3f ? -toTarget.normalized : Vector3.zero;
            moveDir = approach + side * strafeSign * (weapon.IsMelee ? 0.3f : 0.8f);
        }
        else if (combat && weapon != null)
        {
            // strili, ale jde (nebo stoji) na bodu: k cili cesty a uhyby do stran
            Vector3 toTarget = target.transform.position - feet;
            toTarget.y = 0f;
            Vector3 side = Vector3.Cross(Vector3.up, toTarget.normalized);
            Vector3 toGoal = goal - feet;
            toGoal.y = 0f;
            Vector3 path = toGoal.magnitude > 1.5f ? FollowPath(goal) : Vector3.zero;
            moveDir = path + side * strafeSign * 0.6f;
        }
        else
        {
            moveDir = FollowPath(goal);
        }

        moveDir.y = 0f;
        if (moveDir.sqrMagnitude > 1f) moveDir.Normalize();

        // natoceni: na cil, jinak ve smeru chuze
        Vector3 eye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : feet + Vector3.up * 1.6f;
        if (aimAlly != null && (Time.time > aimAllyUntil || !aimAlly.IsSpawned)) aimAlly = null;
        // Anna leci strelbou: zraneny spoluhrac na dohled ma prednost (pokud ji nepritel neni tesne u tela)
        // Anna: leci i strili. Hodne zraneny spoluhrac (pod 60 %) ma prednost; jinak v boji strida leceni a strelbu
        // (cim je spoluhrac zranenejsi, tim dele leci). Bez boje jen leci. Nepritel tesne u ni = brani se.
        bool canHeal = role == Role.Support && weapon != null && weapon.allyHeal > 0f && healTarget != null && healVisible
            && Vector3.Distance(feet, healTarget.transform.position) < 40f;
        if (canHeal && combat && Time.time >= nextHealSwitch)
        {
            float need = Mathf.InverseLerp(0.92f, 0.6f, HealthFraction(healTarget));   // 0 = skoro zdravy, 1 = hodne zraneny
            healPhase = !healPhase;
            nextHealSwitch = Time.time + (healPhase ? Mathf.Lerp(0.8f, 2.2f, need) : Mathf.Lerp(2f, 0.8f, need));
        }
        healing = canHeal && (!combat || HealthFraction(healTarget) < 0.6f || healPhase)
            && !(combat && Vector3.Distance(feet, target.transform.position) < 6f);
        Vector3 lookAt;
        if (abilityLook.HasValue)
        {
            // schopnost se mirenim (Povuv dopad): divat se na cil, kam ma dopadnout
            lookAt = abilityLook.Value;
            TurnTowards(lookAt - eye, true, true);
        }
        else if (aimAlly != null)
        {
            lookAt = aimAlly.transform.position + Vector3.up * 1.1f;
            TurnTowards(lookAt - eye, true, true);
            Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
            if (Vector3.Angle(forward, lookAt - eye) < 4f)
            {
                Press(aimAllyKey, 0.15f);
                aimAlly = null;
            }
        }
        else if (healing)
        {
            lookAt = healTarget.transform.position + Vector3.up * 1.2f;
            TurnTowards(lookAt - eye, true);
        }
        else
        {
            if (combat)
                lookAt = AimPoint(weapon, eye);
            else if (Time.time < lookFocusUntil && (moveDir.sqrMagnitude < 0.3f || Vector3.Distance(feet, lookFocus) < 45f))
            {
                // hlida oblast: diva se tam a pomalu se rozhlizi do stran
                Vector3 toFocus = lookFocus + Vector3.up * 1.2f - eye;
                lookAt = eye + Quaternion.Euler(0f, Mathf.Sin(Time.time * 0.7f + aggression * 5f) * 28f, 0f) * toFocus;
            }
            else
            {
                lookAt = moveDir.sqrMagnitude > 0.01f ? eye + moveDir * 10f : eye + transform.forward * 10f;
                // obcas se pri chuzi podiva do strany (kontrola rohu, oken)
                if (Time.time >= nextGlance)
                {
                    nextGlance = Time.time + Random.Range(3f, 7f);
                    glanceUntil = Time.time + Random.Range(0.5f, 1f);
                    glanceTarget = Random.Range(35f, 75f) * (Random.value < 0.5f ? -1f : 1f);
                }
            }
            glanceYaw = !combat && Time.time < glanceUntil ? Mathf.MoveTowards(glanceYaw, glanceTarget, 240f * Time.deltaTime)
                : Mathf.MoveTowards(glanceYaw, 0f, 240f * Time.deltaTime);
            TurnTowards(lookAt - eye, combat);
        }

        // pohyb v mistnich osach tela
        Vector3 local = Quaternion.Euler(0f, -Yaw, 0f) * moveDir;
        Move = new Vector2(local.x, local.z);
        Run = !combat && moveDir.sqrMagnitude > 0.25f;

        CheckStuck(moveDir);
        // po boji prebit (jako hrac), kdyz zbyva min nez 60 % naboju
        if (!combat && shooting != null && shooting.MaxAmmo > 0 && !shooting.IsReloading
            && shooting.CurrentAmmo < shooting.MaxAmmo * 0.6f && Time.time - lastSeenTime > 1.5f)
            reloadRequest = true;
        CheckLoiter(combat || holdPoint || wantsHealth || supporting);
        if (aimAlly != null || abilityLook.HasValue) SetFire(false);
        else if (healing) HealShoot(eye);
        else Shoot(weapon, eye, combat);
        HeroTactics(combat, chase, retreating || fleeing);
        UseAbilities(weapon, combat, chase);
        // blok (Pova): drzet prave tlacitko, dokud trva
        if (Time.time < blockUntil) holdUntil[(int)HeroInput.Key.RightMouse] = Time.time + 0.1f;
    }

    void PickTarget()
    {
        // kdyz ho neco zasahne, rozhlizi se i za sebe
        float hp = health != null ? health.currentHealth.Value : 0f;
        bool hurt = lastHealth >= 0f && hp < lastHealth - 0.5f;
        lastHealth = hp;

        PlayerHero best = null;
        bool bestVisible = false;
        float bestScore = float.MaxValue;
        Vector3 eye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f;

        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsJoining || other.IsUntargetable) continue;
            var otherHealth = other.GetComponent<Health>();
            if (otherHealth == null || otherHealth.currentHealth.Value <= 0f) continue;
            if (Combat.SameTeam(gameObject, other.gameObject)) continue;

            float distance = Vector3.Distance(transform.position, other.transform.position);
            // nasazeny prsten: bot ho vidi, jen kdyz stoji skoro u nej
            bool ringHidden = (other.RingInvisible && distance > 2.5f) || other.SmokeVisibility < 0.35f;
            if (ringHidden && other != target) continue;
            bool visible = distance <= viewDistance && CanSee(eye, other) && !ringHidden;
            // bot vidi jen pred sebe (zorne pole ~140 st.) a nevi, kde jsou nepratele, ktere nevidi
            Vector3 toOther = other.transform.position - transform.position;
            toOther.y = 0f;
            if (visible && !hurt && Vector3.Angle(Quaternion.Euler(0f, Yaw, 0f) * Vector3.forward, toOther) > 70f && distance > 6f)
                visible = false;
            if (!visible && other != target) continue;
            // jako hrac: radeji dorazit zraneneho, odpovedet tomu, kdo po mne strili, a nepreskakovat zbytecne
            float score = distance * Mathf.Lerp(0.6f, 1f, otherHealth.currentHealth.Value / Mathf.Max(1f, otherHealth.maxHealth))
                + (visible ? 0f : 1000f);
            if (hero != null && hero.ServerSecondsSinceHitBy(other.gameObject) < 3f) score -= 12f;
            if (other == target) score -= 6f;
            if (score < bestScore)
            {
                bestScore = score;
                best = other;
                bestVisible = visible;
            }
        }

        // prednost: nepratelsky Sindel kaze ve vzduchu a bot ho muze prerusit
        var preacher = InterruptTarget(eye);
        if (preacher != null) { best = preacher; bestVisible = true; }

        if (best != target)
        {
            target = best;
            seenSince = -1f;
            targetVisible = false;   // novy cil: reakcni doba znovu od spatreni
            targetVelocity = Vector3.zero;
            if (target != null) targetLastPos = target.transform.position;
        }
        if (bestVisible && !targetVisible) seenSince = Time.time;
        if (!bestVisible) seenSince = -1f;
        targetVisible = bestVisible;
        if (bestVisible)
        {
            lastSeenTime = Time.time;
            lastSeenPos = target.transform.position;
        }
        else if (target != null && Time.time - lastSeenTime > memorySeconds)
        {
            target = null;   // zapomnel
        }
    }

    bool CanSee(Vector3 eye, PlayerHero other)
    {
        Vector3 chest = other.transform.position + Vector3.up * 1.3f;
        if (!Physics.Linecast(eye, chest, out RaycastHit hit, ~0, QueryTriggerInteraction.Ignore)) return true;
        var owner = hit.collider.GetComponentInParent<PlayerHero>();
        return owner == other;
    }

    void TrackTarget()
    {
        if (target == null) return;
        Vector3 now = target.transform.position;
        if (Time.deltaTime > 0f)
            targetVelocity = Vector3.Lerp(targetVelocity, (now - targetLastPos) / Time.deltaTime, 0.2f);
        targetLastPos = now;
    }

    static float PreferredRange(WeaponDefinition weapon)
    {
        if (weapon.IsMelee) return 1.6f;
        if (weapon.falloffStart > 0f) return Mathf.Clamp(weapon.falloffStart * 0.8f, 6f, 25f);
        return 15f;
    }

    static float EffectiveRange(WeaponDefinition weapon)
    {
        if (weapon.IsMelee) return 2.6f;
        if (weapon.maxDamageRange > 0f) return weapon.maxDamageRange * 0.9f;
        return Mathf.Min(weapon.range, 80f);
    }

    // Kam mirit: hrudnik cile, u projektilu s predstihem podle jeho pohybu, plus nahodna odchylka.
    Vector3 AimPoint(WeaponDefinition weapon, Vector3 eye)
    {
        Vector3 point = target.transform.position + Vector3.up * 1.25f;
        if (weapon != null && weapon.IsProjectile && weapon.projectileSpeed > 1f)
        {
            float flight = Vector3.Distance(eye, point) / weapon.projectileSpeed;
            point += new Vector3(targetVelocity.x, 0f, targetVelocity.z) * flight;
            point += Vector3.up * (0.5f * weapon.projectileGravity * flight * flight);   // padajici strela: mirit vys
        }
        return point;
    }

    void TurnTowards(Vector3 direction, bool combat, bool precise = false)
    {
        if (direction.sqrMagnitude < 0.0001f) return;
        if (combat && Time.time >= nextAimJitter)
        {
            // presnost jako u cloveka: cim dele cil sleduje, tim lip miri; rychle se pohybujici cil a vlastni beh
            // ji zhorsuji
            nextAimJitter = Time.time + Random.Range(0.3f, 0.6f);
            float tracking = seenSince >= 0f ? Time.time - seenSince : 0f;
            float settle = Mathf.Lerp(1.7f, 0.65f, Mathf.Clamp01(tracking / 1.6f));
            float lateral = target != null ? new Vector3(targetVelocity.x, 0f, targetVelocity.z).magnitude : 0f;
            float self = Move.sqrMagnitude > 0.25f ? 1.25f : 1f;
            aimOffset = Random.insideUnitCircle * aimError * settle * (1f + lateral * 0.08f) * self * (scoping ? 0.3f : 1f);
        }
        Vector2 jitter = combat && !precise ? aimOffset : Vector2.zero;
        float wantYaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg + jitter.x + glanceYaw;
        float flat = new Vector2(direction.x, direction.z).magnitude;
        float wantPitch = combat ? -Mathf.Atan2(direction.y, flat) * Mathf.Rad2Deg + jitter.y : 0f;
        // svihnuti mysi: rychle k cili, tesne pred nim zpomali (ne stale stejnou rychlosti jako robot)
        float yawGap = Mathf.Abs(Mathf.DeltaAngle(Yaw, wantYaw));
        float pitchGap = Mathf.Abs(Mathf.DeltaAngle(Pitch, wantPitch));
        float yawSpeed = Mathf.Clamp(yawGap * 7f, turnSpeed * 0.25f, turnSpeed * 2.2f);
        float pitchSpeed = Mathf.Clamp(pitchGap * 7f, turnSpeed * 0.25f, turnSpeed * 2.2f);
        Yaw = Mathf.MoveTowardsAngle(Yaw, wantYaw, yawSpeed * Time.deltaTime);
        Pitch = Mathf.Clamp(Mathf.MoveTowardsAngle(Pitch, wantPitch, pitchSpeed * Time.deltaTime), -80f, 80f);
    }

    bool scoping;

    // rozhlizeni pri chuzi
    float nextGlance, glanceUntil, glanceTarget, glanceYaw;

    // prebijeni (cte WeaponShooting jako klavesu R)
    bool reloadRequest;
    public bool ConsumeReload()
    {
        bool r = reloadRequest;
        reloadRequest = false;
        return r;
    }

    void Shoot(WeaponDefinition weapon, Vector3 eye, bool combat)
    {
        if (!combat || weapon == null || seenSince < 0f || Time.time - seenSince < reactionTime)
        {
            SetFire(false);
            scoping = false;
            return;
        }

        float distance = Vector3.Distance(eye, target.transform.position + Vector3.up * 1.25f);
        Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
        Vector3 toAim = AimPoint(weapon, eye) - eye;
        bool aligned = Vector3.Angle(forward, toAim) < (weapon.IsMelee ? 25f : 5f + aimError);
        bool inRange = distance <= EffectiveRange(weapon);

        // sniper na dalku: drzet pribliseni (PTM), nechat ranu nabit a vystrelit
        scoping = weapon.HasScopedShot && distance > 14f && distance < 95f;
        if (scoping)
        {
            holdUntil[(int)HeroInput.Key.RightMouse] = Time.time + 0.3f;
            if (FireHeld)
            {
                SetFire(false);
                return;
            }
            if (aligned && shooting.ChargeFraction >= chargeRelease)
            {
                SetFire(true);
                chargeRelease = Random.Range(0.7f, 1f);
            }
            return;
        }

        if (weapon.IsCharged)
        {
            // luk: natahovat a pustit pri nahodne mire natazeni
            if (FireHeld && shooting.ChargeFraction >= chargeRelease)
            {
                SetFire(false);
                chargeRelease = Random.Range(0.6f, 1f);
                return;
            }
            SetFire(aligned && inRange);
            return;
        }

        // davky: chvili strili, chvili ne
        bool want = aligned && inRange;
        if (want && Time.time >= pauseUntil && Time.time >= burstUntil && !FireHeld)
            burstUntil = Time.time + burstSeconds * Random.Range(0.6f, 1.4f);
        if (FireHeld && Time.time >= burstUntil)
        {
            pauseUntil = Time.time + burstPause * Random.Range(0.6f, 1.6f);
            SetFire(false);
            return;
        }
        SetFire(want && Time.time >= pauseUntil);
    }

    // ---------------- cile cesty ----------------

    // Buffy (kava, pivo, bila latka, slivovice...): mimo boj, kdyz je nektery do 18 m, dojde si pro nej.
    void BuffGoal(out bool wants, out Vector3 position)
    {
        wants = false;
        position = Vector3.zero;
        var match = MatchManager.Instance;
        if (match == null || target != null) return;
        float best = 18f;
        var spots = PickupSpot.Sorted;
        for (int i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (spot == null || !match.PickupAvailable(i)) continue;
            if (spot.kind != PickupKind.Coffee && spot.kind != PickupKind.Beer && spot.kind != PickupKind.WhitePowder
                && spot.kind != PickupKind.Power && spot.kind != PickupKind.Speed && spot.kind != PickupKind.Shield
                && spot.kind != PickupKind.Invulnerable) continue;
            float d = Vector3.Distance(transform.position, spot.transform.position);
            if (d < best)
            {
                best = d;
                position = spot.transform.position;
                wants = true;
            }
        }
    }

    void HealthGoal(out bool wants, out Vector3 position)
    {
        wants = false;
        position = Vector3.zero;
        if (health == null) return;
        var match = MatchManager.Instance;
        if (match == null) return;

        // ve vlastni spawn stodole (2x rychlejsi regenerace) se doleci, kdyz nikoho nevidi
        var barn = OwnBarn();
        if (barn != null && barn.Contains(transform.position) && health.currentHealth.Value < health.maxHealth * 0.85f && !targetVisible)
        {
            wants = true;
            position = transform.position;
            return;
        }
        if (health.currentHealth.Value > health.maxHealth * 0.4f) return;
        if (PushHoldDespiteLowHealth(match)) return;   // tlacenice v nouzi: u Honzy vydrzet (BotBrainPush)

        float best = 45f;
        var spots = PickupSpot.Sorted;
        for (int i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (spot == null || !match.PickupAvailable(i)) continue;
            if (spot.kind != PickupKind.Health && spot.kind != PickupKind.BigHealth && spot.kind != PickupKind.Tramal
                && spot.kind != PickupKind.Lasagne && spot.kind != PickupKind.KangarooSkin) continue;
            float d = Vector3.Distance(transform.position, spot.transform.position);
            if (d < best)
            {
                best = d;
                position = spot.transform.position;
                wants = true;
            }
        }
            // lekarnicka nikde: dojit se dolecit do vlastni spawn stodoly (do 60 m)
        if (!wants && barn != null && Vector3.Distance(transform.position, barn.Center) < 60f)
        {
            wants = true;
            position = barn.Center;
        }
    }

    SpawnBarn OwnBarn()
    {
        if (team == null || !SpawnZone.TryGetCenter(team.teamId.Value, out Vector3 spawn)) return null;
        return SpawnBarn.AtSpawn(spawn);
    }

    // ---------------- nebezpeci a Sindelova ultimatka ----------------

    static readonly List<EzekielAbility> preachers = new List<EzekielAbility>();
    static readonly List<StormAbility> storms = new List<StormAbility>();
    static readonly List<MineAbility> miners = new List<MineAbility>();
    static readonly List<BardAbility> dancers = new List<BardAbility>();
    static readonly List<Vector3> minePositions = new List<Vector3>();
    static float nextDangerScan;

    static void ScanDangers()
    {
        if (Time.time < nextDangerScan) return;
        nextDangerScan = Time.time + 1f;
        preachers.Clear(); preachers.AddRange(FindObjectsByType<EzekielAbility>());
        storms.Clear(); storms.AddRange(FindObjectsByType<StormAbility>());
        miners.Clear(); miners.AddRange(FindObjectsByType<MineAbility>());
        dancers.Clear(); dancers.AddRange(FindObjectsByType<BardAbility>());
    }

    // Stoji 'position' v nebezpeci od nepratel? 'away' = kam utect (vodorovne).
    bool InDanger(Vector3 position, out Vector3 away)
    {
        away = Vector3.zero;
        ScanDangers();
        foreach (var e in preachers)
        {
            if (e == null || !e.IsCasting || !e.AimValid || Combat.SameTeam(gameObject, e.gameObject)) continue;
            if (Away(position, e.Aim, e.Radius + 1.5f, ref away)) return true;
        }
        foreach (var s in storms)
        {
            if (s == null || !s.IsStormActive || Combat.SameTeam(gameObject, s.gameObject)) continue;
            // smrst leti primo: uhnout do strany, kdyz je v jeji draze pred ni (do 25 m)
            Vector3 dir = s.StormDirection; dir.y = 0f;
            if (dir.sqrMagnitude < 0.01f) continue;
            dir.Normalize();
            Vector3 to = position - s.StormPosition; to.y = 0f;
            float ahead = Vector3.Dot(to, dir);
            Vector3 side = to - dir * ahead;
            if (ahead > -2f && ahead < 25f && side.magnitude < s.StormRadius + 2f)
            {
                away = side.sqrMagnitude > 0.01f ? side.normalized : Vector3.Cross(Vector3.up, dir);
                return true;
            }
        }
        foreach (var m in miners)
        {
            if (m == null || !m.IsActive || Combat.SameTeam(gameObject, m.gameObject)) continue;
            minePositions.Clear();
            m.MinePositions(minePositions);
            foreach (var mine in minePositions)
                if (Away(position, mine, m.BlastRadius + 1f, ref away)) return true;
        }
        foreach (var b in dancers)
        {
            if (b == null || !b.IsDancing || Combat.SameTeam(gameObject, b.gameObject)) continue;
            if (Away(position, b.transform.position, b.DanceRadius * 0.8f, ref away)) return true;
        }
        return false;
    }

    static bool Away(Vector3 position, Vector3 center, float radius, ref Vector3 away)
    {
        Vector3 to = position - center; to.y = 0f;
        if (to.magnitude > radius) return false;
        away = to.sqrMagnitude > 0.04f ? to.normalized : Random.insideUnitSphere;
        away.y = 0f;
        away.Normalize();
        return true;
    }

    // Vyplati se Sindelovi ultimatka: v kruhu kolem cile aspon dva nepratele, nebo je nepritel jediny.
    bool EzekielWorth(AbilityDefinition ult)
    {
        if (target == null || ult == null) return false;
        int near = 0, total = 0;
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || Combat.SameTeam(gameObject, other.gameObject)) continue;
            var h = other.GetComponent<Health>();
            if (h == null || h.currentHealth.Value <= 0f) continue;
            total++;
            Vector3 d = other.transform.position - target.transform.position; d.y = 0f;
            if (d.magnitude <= ult.radius * 1.1f) near++;
        }
        return near >= 2 || total == 1;
    }

    // Omraceni, ktere prerusi Sindelovo kazani: klavesa slotu s takovou schopnosti (nebo None).
    static readonly AbilityKind[] Interrupters = { AbilityKind.Hook, AbilityKind.SleepDart, AbilityKind.SayWhat };

    bool HasInterrupt(HeroDefinition def, out HeroInput.Key key, out AbilityDefinition ability)
    {
        key = HeroInput.Key.Q; ability = null;
        if (def == null) return false;
        if (System.Array.IndexOf(Interrupters, def.rmbAbilityKind) >= 0 && def.rmbAbility != null) { key = HeroInput.Key.RightMouse; ability = def.rmbAbility; return true; }
        if (System.Array.IndexOf(Interrupters, def.altAbilityKind) >= 0 && def.altAbility != null) { key = HeroInput.Key.E; ability = def.altAbility; return true; }
        if (System.Array.IndexOf(Interrupters, def.secondaryAbilityKind) >= 0 && def.secondaryAbility != null) { key = HeroInput.Key.Shift; ability = def.secondaryAbility; return true; }
        return false;
    }

    PlayerHero InterruptTarget(Vector3 eye)
    {
        if (hero == null || !HasInterrupt(hero.Hero, out _, out var ability)) return null;
        ScanDangers();
        foreach (var e in preachers)
        {
            if (e == null || !e.IsCasting || Combat.SameTeam(gameObject, e.gameObject)) continue;
            var other = e.GetComponent<PlayerHero>();
            if (other == null) continue;
            if (Vector3.Distance(transform.position, other.transform.position) > Reach(ability, 25f) + 5f) continue;
            if (!CanSee(eye, other)) continue;
            return other;
        }
        return null;
    }

    bool TryInterrupt(HeroDefinition def)
    {
        if (target == null || !HasInterrupt(def, out var key, out var ability)) return false;
        var e = target.GetComponent<EzekielAbility>();
        if (e == null || !e.IsCasting) return false;
        Vector3 eye = fpc.playerCamera != null ? fpc.playerCamera.transform.position : transform.position + Vector3.up * 1.6f;
        Vector3 to = target.transform.position + Vector3.up * 1.2f - eye;
        if (to.magnitude > Reach(ability, 25f)) return false;
        Vector3 forward = Quaternion.Euler(Pitch, Yaw, 0f) * Vector3.forward;
        if (Vector3.Angle(forward, to) > 10f) return false;
        Press(key, 0.15f);
        return true;
    }

    // ---------------- utok a obrana ----------------

    Vector3 objectiveSpot;
    float nextObjectiveSpot;
    bool objectiveSpotOnPoint;

    // Cil podle role. Utocnik: na bod (zabirat), na nem zustat. Obrance: stat kolem bodu; kdyz jsou utocnici
    // na bodu, vlezt na nej (bez obrance na bodu se zabira). 'leash' = jak daleko od bodu jeste pronasleduje.
    bool Objective(MatchManager match, out Vector3 goal, out float leash, out bool holdPoint)
    {
        goal = Vector3.zero;
        leash = 0f;
        holdPoint = false;
        if (match != null && match.IsPushMode) return PushObjective(match, out goal, out leash, out holdPoint);
        if (match == null || !match.IsAttackMode || team == null) return false;

        bool attacker = team.teamId.Value == match.attackTeam.Value;
        Vector3 point = match.pointPosition.Value;

        // priprava: utocnici cekaji ve spawnu (bod je zamceny), obranci se rozestavuji kolem bodu
        if (attacker && match.roundPhase.Value == MatchManager.RoundSetup && SpawnZone.TryGetCenter(team.teamId.Value, out Vector3 spawn))
        {
            leash = 6f;
            if (Time.time >= nextObjectiveSpot || Vector3.Distance(objectiveSpot, spawn) > SpawnZone.Radius)
            {
                nextObjectiveSpot = Time.time + Random.Range(3f, 6f);
                objectiveSpot = AroundPoint(spawn, SpawnZone.Radius * 0.6f);
            }
            goal = objectiveSpot;
            return true;
        }
        bool contested = attacker || EnemyOnPoint(match);
        bool inside = OnPoint(match, transform.position);

        if (attacker)
        {
            leash = 14f;
            holdPoint = inside;   // na bodu zustat a branit si ho
        }
        else
        {
            leash = contested ? 12f : 22f;
            holdPoint = contested && inside;
        }

        // strelec na dalku: kdyz uz na bodu stoji nekdo z jeho tymu, kryje ho z mista s vyhledem na bod
        var weapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
        if (weapon != null && CurrentRole(weapon) == Role.Ranged && (AlliesOnPoint(match) > 0 || (!attacker && !contested)))
        {
            RangedBand(weapon, out float minR, out float maxR);
            leash = maxR + 5f;
            holdPoint = false;
            goal = FiringSpot(watchSpot, point, Mathf.Min(minR, 12f), Mathf.Min(maxR, 28f));
            return true;
        }

        // misto: utocnik a obrance pri zabirani uvnitr bodu, obrance jinak v okoli (kryti, vyhled na bod)
        bool wantInside = attacker || contested;
        if (Time.time >= nextObjectiveSpot || objectiveSpotOnPoint != wantInside
            || Vector3.Distance(transform.position, objectiveSpot) < 1.5f || Vector3.Distance(objectiveSpot, point) > 20f)
        {
            nextObjectiveSpot = Time.time + Random.Range(4f, 8f);
            objectiveSpotOnPoint = wantInside;
            objectiveSpot = wantInside ? InsidePoint(match) : AroundPoint(point, Mathf.Max(match.pointSize.Value.x, match.pointSize.Value.y) * 0.5f + 6f);
        }
        goal = objectiveSpot;
        return true;
    }

    int AlliesOnPoint(MatchManager match)
    {
        int count = 0;
        foreach (var ally in allies)
            if (OnPoint(match, ally.transform.position)) count++;
        return count;
    }

    // Je misto uvnitr obdelniku bodu (natoceni bodu, vyska do 4 m)?
    // (stejne jako server pri zabirani - i patro nad bodem se nepocita)
    static bool OnPoint(MatchManager match, Vector3 position) => match.InCaptureArea(position);

    // Stoji na bodu nekdo z utocniku (pro obrance: je potreba bod branit primo)? Zjistuje se 3x za sekundu.
    bool enemyOnPoint;
    float nextEnemyOnPointCheck;

    bool EnemyOnPoint(MatchManager match)
    {
        if (Time.time < nextEnemyOnPointCheck) return enemyOnPoint;
        nextEnemyOnPointCheck = Time.time + 0.3f;
        enemyOnPoint = CheckEnemyOnPoint(match);
        return enemyOnPoint;
    }

    bool CheckEnemyOnPoint(MatchManager match)
    {
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsJoining || Combat.SameTeam(gameObject, other.gameObject)) continue;
            var otherHealth = other.GetComponent<Health>();
            if (otherHealth == null || otherHealth.currentHealth.Value <= 0f) continue;
            if (OnPoint(match, other.transform.position)) return true;
        }
        return match.progress.Value > 0.01f;
    }

    // Nahodne misto uvnitr bodu (kousek od okraje), na navigacni siti.
    Vector3 InsidePoint(MatchManager match)
    {
        Vector2 size = match.pointSize.Value;
        var rotation = Quaternion.Euler(0f, match.pointYaw.Value, 0f);
        var customArea = match.CurrentCaptureArea;
        // v urovni bodu (ne v patre nad nim - bod v chate): navigacni sit hledat tesne u podlahy bodu
        for (int tries = 0; tries < 12; tries++)
        {
            float spread = tries < 6 ? 0.35f : 0.45f;
            Vector3 local = new Vector3(Random.Range(-spread, spread) * size.x, 0.3f, Random.Range(-spread, spread) * size.y);
            if (customArea != null)
            {
                Vector2 sample = customArea.Geometry.Sample(Random.value, Random.Range(.05f, .95f), Random.Range(.05f, .95f));
                local = new Vector3(sample.x, .3f, sample.y);
            }
            Vector3 candidate = match.pointPosition.Value + rotation * local;
            if (NavMesh.SamplePosition(candidate, out var hit, 1.5f, BotNavigation.Filter)
                && hit.position.y < match.pointPosition.Value.y + 1.2f && OnPoint(match, hit.position))
                return hit.position;
        }
        return match.pointPosition.Value;
    }

    // Bez nepritele: v utoku a obrane kolem aktivniho bodu (prochazi ho a okoli). V deathmatchi body nehraji roli:
    // bot jde lovit - do oblasti, kde je nektery nepritel (jako hrac, ktery vi, odkud strilelo), jinak po mape.
    Vector3 IdleGoal(MatchManager match)
    {
        bool arrived = Vector3.Distance(transform.position, wanderGoal) < 2.5f;
        if (match.IsAttackMode)
        {
            Vector3 point = match.pointPosition.Value;
            if (Time.time >= nextWander || arrived || Vector3.Distance(wanderGoal, point) > 12f)
            {
                nextWander = Time.time + Random.Range(5f, 9f);
                wanderGoal = AroundPoint(point, 7f);
            }
            return wanderGoal;
        }

        if (Time.time >= nextHotspotSwitch || hotspot == Vector3.zero || Vector3.Distance(transform.position, hotspot) < 6f)
        {
            var huntWeapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
            bool rangedHunter = huntWeapon != null && CurrentRole(huntWeapon) == Role.Ranged;
            nextHotspotSwitch = Time.time + (rangedHunter ? Random.Range(5f, 8f) : Random.Range(4f, 8f));
            hotspot = HuntSpot();
            nextWander = 0f;
        }
        // lovene obeti se drzi: kdyz se presune o kus, jde za ni (tam, kde zrovna je)
        if (huntTarget != null && huntTarget.IsSpawned && Vector3.Distance(huntTarget.transform.position, hotspot) > 6f)
        {
            hotspot = huntTarget.transform.position;
            nextWander = 0f;
        }
        if (Time.time >= nextWander || arrived)
        {
            nextWander = Time.time + Random.Range(4f, 7f);
            // za lovenym hracem primo (ne "nekam do okoli" - to casto skonci pred chatou)
            wanderGoal = huntTarget != null ? hotspot : AroundPoint(hotspot, 6f);
        }
        // strelec na dalku: v blizkosti oblasti nepritele si najde misto s vyhledem na ni
        var weapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
        if (weapon != null && CurrentRole(weapon) == Role.Ranged)
        {
            RangedBand(weapon, out float minR, out float maxR);
            if (Vector3.Distance(transform.position, hotspot) < maxR + 15f)
                return FiringSpot(watchSpot, hotspot, minR, maxR);
        }
        return wanderGoal;
    }

    Vector3 hotspot;
    float nextHotspotSwitch;

    // Po prepnuti mapy (MatchManager.ApplyMap): vsechna mista z predchozi mapy zapomenout.
    public static void ForgetMap()
    {
        trails.Clear();
        foreach (var bot in All)
        {
            if (bot == null) continue;
            bot.path.Clear();
            bot.corner = 0;
            bot.pathIncomplete = true;
            bot.nextRepath = 0f;
            bot.hotspot = Vector3.zero;
            bot.nextHotspotSwitch = 0f;
            bot.wanderGoal = bot.transform.position;
            bot.nextWander = 0f;
            bot.objectiveSpot = Vector3.zero;
            bot.nextObjectiveSpot = 0f;
            bot.supportSpot = Vector3.zero;
            bot.nextSupportSpot = 0f;
            bot.combatSpot.valid = false;
            bot.watchSpot.valid = false;
            bot.detourUntil = 0f;
            bot.huntTarget = null;
            bot.reportedOffMesh = false;
        }
    }
    PlayerHero huntTarget;   // koho prave lovi (deathmatch, kdyz ho nevidi)

    // Deathmatch: oblast nahodneho nepritele (s nepresnosti), kdyz zadny neni, klicove misto mapy.
    Vector3 HuntSpot()
    {
        var enemies = new List<PlayerHero>();
        foreach (var other in PlayerHero.Spawned)
        {
            if (other == hero || !other.IsSpawned || other.IsJoining || other.IsUntargetable || Combat.SameTeam(gameObject, other.gameObject)) continue;
            var otherHealth = other.GetComponent<Health>();
            if (otherHealth != null && otherHealth.currentHealth.Value > 0f) enemies.Add(other);
        }
        // kdyz o nikom nevi nebo obcas (at prochazi i chaty): nahodne misto pod strechou
        huntTarget = null;
        if (enemies.Count == 0 || Random.value < 0.15f)
        {
            var indoor = BotNavigation.RandomIndoorSpot();
            if (indoor.HasValue) return indoor.Value;
        }
        if (enemies.Count == 0) return RandomHotspot();
        // lovi konkretniho hrace (nejradeji nejblizsiho) - jde primo za nim, kdyz cesta nevede, po jeho stope
        enemies.Sort((x, y) => Vector3.Distance(transform.position, x.transform.position).CompareTo(Vector3.Distance(transform.position, y.transform.position)));
        huntTarget = enemies[Random.value < 0.7f ? 0 : Random.Range(0, enemies.Count)];
        var weapon = hero != null && hero.Hero != null ? hero.Hero.weapon : null;
        float spread = weapon != null && CurrentRole(weapon) == Role.Ranged ? 5f : 3f;
        Vector2 jitter = Random.insideUnitCircle * spread;
        return huntTarget.transform.position + new Vector3(jitter.x, 0f, jitter.y);
    }

    // Klicova mista mapy = mista bodu A, B, C (CapturePoint_1..3 ve scene).
    Vector3 RandomHotspot()
    {
        var spots = new List<Vector3>();
        for (int i = 1; i <= MatchManager.MaxCapturePoints; i++)
        {
            var marker = GameObject.Find($"CapturePoint_{i}");
            if (marker != null) spots.Add(marker.transform.position);
        }
        if (spots.Count == 0) return transform.position;
        // nejdriv jine misto nez to, kde prave je
        for (int tries = 0; tries < 4; tries++)
        {
            Vector3 pick = spots[Random.Range(0, spots.Count)];
            if (spots.Count == 1 || Vector3.Distance(pick, hotspot) > 5f) return pick;
        }
        return spots[0];
    }

    // Nahodne misto na navigacni siti v okoli bodu.
    Vector3 AroundPoint(Vector3 center, float radius)
    {
        for (int tries = 0; tries < 6; tries++)
        {
            Vector2 offset = Random.insideUnitCircle * radius;
            Vector3 candidate = center + new Vector3(offset.x, 0f, offset.y);
            if (NavMesh.SamplePosition(candidate, out var hit, 3f, BotNavigation.Filter))
                return hit.position;
        }
        return NavMesh.SamplePosition(center, out var near, 8f, BotNavigation.Filter) ? near.position : center;
    }

    // ---------------- chuze po navigacni siti ----------------

    Vector3 FollowPath(Vector3 goal)
    {
        Vector3 feet = transform.position;
        if (Time.time >= nextRepath || Vector3.Distance(goal, pathGoal) > 3f)
        {
            nextRepath = Time.time + 1f;
            pathGoal = goal;
            Repath(feet, goal);
        }

        while (corner < path.Count)
        {
            Vector3 to = path[corner] - feet;
            to.y = 0f;
            if (to.magnitude > 0.7f) break;
            corner++;
        }

        // navigace k pronasledovanemu nevede (dvere, prah, je v chate): po jeho stope
        var trailOf = chaseTarget != null ? chaseTarget : huntTarget;
        if (pathIncomplete && trailOf != null && (corner >= path.Count || Vector3.Distance(feet, path[path.Count - 1]) < 2.5f)
            && TrailDirection(trailOf, out Vector3 trailDir))
            return trailDir;

        if (corner >= path.Count)
        {
            // bez cesty: primo k cili, jen kdyz je blizko a nic mezi tim neni (jinak by sel do zdi)
            Vector3 direct = goal - feet;
            direct.y = 0f;
            if (direct.magnitude <= 1f) return Vector3.zero;
            // (bot mimo navigacni sit, napr. na spawnu, jde rovne, dokud pred nim nic neni)
            if (Physics.Raycast(feet + Vector3.up * 0.8f, direct.normalized, Mathf.Min(direct.magnitude, 1.5f), ~0, QueryTriggerInteraction.Ignore))
            {
                // cesta nevede a primo to nejde: za chvili jiny cil (ne kazdy snimek - hledani cesty neco stoji)
                if (Time.time >= nextNoPathReset)
                {
                    nextNoPathReset = Time.time + 1f;
                    ForgetGoal();
                    nextRepath = 0f;
                }
                return Vector3.zero;
            }
            return direct.normalized;
        }

        Vector3 next = path[corner];
        Vector3 dir = next - feet;
        // schod nebo vyvyseni kousek pred botem: vyskocit
        if (dir.y > 0.25f && new Vector2(dir.x, dir.z).magnitude < 1.6f)
            jumpRequest = true;
        dir.y = 0f;
        return dir.normalized;
    }

    void Repath(Vector3 from, Vector3 to)
    {
        path.Clear();
        corner = 0;
        pathIncomplete = true;
        if (!BotNavigation.Ready) BotNavigation.EnsureBuilt();
        if (!BotNavigation.Ready) return;
        if (!NavMesh.SamplePosition(from, out var start, 3f, BotNavigation.Filter))
        {
            if (!reportedOffMesh)
            {
                reportedOffMesh = true;
                Debug.LogWarning($"[Boti] {name} ({(hero != null && hero.Hero != null ? hero.Hero.heroName : "?")}) stoji mimo navigacni sit na {from} - jde rovne k cili.");
            }
            return;
        }
        var navPath = new NavMeshPath();
        // nejdriv tesne u cile (jinak by cil v prizemi "pritahlo" patro nad nim), pak az v sirsim okoli
        NavMeshHit end;
        bool found = NavMesh.SamplePosition(to, out end, 1.5f, BotNavigation.Filter)
            || NavMesh.SamplePosition(to, out end, 6f, BotNavigation.Filter);
        if (!found
            || !NavMesh.CalculatePath(start.position, end.position, BotNavigation.Filter, navPath))
        {
            ForgetGoal();
            return;
        }
        path.AddRange(navPath.corners);
        corner = path.Count > 1 ? 1 : 0;
        // cil musi byt opravdu na konci cesty (SamplePosition muze cil "pritahnout" ven z chaty)
        pathIncomplete = navPath.status != NavMeshPathStatus.PathComplete || Vector3.Distance(end.position, to) > 1.5f;
        // cil, kam nevede cela cesta (nedosazitelne misto, napr. strecha): vybrat jiny
        // (za pronasledovanym / lovenym hracem se nevzdava - dojde na konec cesty a pak po jeho stope)
        if (navPath.status != NavMeshPathStatus.PathComplete && chaseTarget == null && huntTarget == null)
            ForgetGoal();
    }

    // Cil je nedosazitelny: pri toulani, hledani i na bodu si vybrat jine misto.
    void ForgetGoal()
    {
        nextWander = 0f;
        nextHotspotSwitch = 0f;
        investigateUntil = -1f;
        nextObjectiveSpot = 0f;
    }

    // Kdyz chce jit, ale skoro se nehne: vyskocit; opakovane - zkusit jinou cestu kousek vedle.
    void CheckStuck(Vector3 moveDir)
    {
        if (Time.time < nextStuckCheck) return;
        nextStuckCheck = Time.time + 1f;
        bool wantsMove = moveDir.sqrMagnitude > 0.25f;
        Vector3 delta = transform.position - stuckCheckPos;
        delta.y = 0f;
        stuckCheckPos = transform.position;
        // postup ve smeru, kam chce jit (a ve smeru z minule kontroly) - kdyz se jen tre o zed, je to malo
        Vector3 wanted = (moveDir.normalized + stuckLastDir).normalized;
        stuckLastDir = moveDir.normalized;
        float progress = wanted.sqrMagnitude > 0.1f ? Vector3.Dot(delta, wanted) : delta.magnitude;
        if (!wantsMove || progress > 0.6f)
        {
            stuckCount = 0;
            return;
        }
        stuckCount++;
        jumpRequest = true;
        if (stuckCount >= 2)
        {
            // objizdka: kousek zpet nebo do strany (na siti), chvili tam, pak znovu k cili jinou cestou
            stuckCount = 0;
            Vector3 back = -transform.forward;
            Vector3 aside = transform.position + Quaternion.Euler(0f, Random.Range(-100f, 100f), 0f) * back * Random.Range(3f, 6f);
            detourGoal = NavMesh.SamplePosition(aside, out var hit, 3f, BotNavigation.Filter) ? hit.position : aside;
            detourUntil = Time.time + 2.5f;
            nextObjectiveSpot = 0f;   // na bodu si vybrat jine misto
            nextWander = 0f;
            nextRepath = 0f;
        }
    }

    // Mimo boj (a mimo drzeni bodu) nema bot stat dlouho na jednom miste: kdyz se 7 s nepohne o 4 m,
    // jde jinam - nejcasteji prozkoumat nejakou chatu.
    Vector3 loiterPos;
    float loiterSince = -1f;

    void CheckLoiter(bool busy)
    {
        if (busy || loiterSince < 0f || Vector3.Distance(transform.position, loiterPos) > 4f)
        {
            loiterPos = transform.position;
            loiterSince = Time.time;
            return;
        }
        if (Time.time - loiterSince < 7f) return;

        loiterPos = transform.position;
        loiterSince = Time.time;
        ForgetGoal();
        var indoor = BotNavigation.RandomIndoorSpot();
        if (indoor.HasValue && Random.value < 0.7f)
        {
            investigatePos = indoor.Value;   // (investigace = jit se tam podivat)
            investigateUntil = Time.time + 15f;
        }
        nextRepath = 0f;
    }

    // ---------------- stopy hracu (bot jde za nepritelem tam, kam navigacni sit nevede - dvere, prahy) ----------------

    const float TrailStep = 0.6f;       // novy bod stopy po tolika metrech
    const int TrailLength = 60;         // ~ poslednich 15-20 s chuze
    static readonly Dictionary<PlayerHero, List<Vector3>> trails = new Dictionary<PlayerHero, List<Vector3>>();
    static int trailFrame = -1;
    static float nextTrailSample;

    static void RecordTrails()
    {
        if (trailFrame == Time.frameCount || Time.time < nextTrailSample) return;
        trailFrame = Time.frameCount;
        nextTrailSample = Time.time + 0.2f;
        foreach (var player in PlayerHero.Spawned)
        {
            if (!player.IsSpawned) continue;
            if (!trails.TryGetValue(player, out var trail)) trails[player] = trail = new List<Vector3>();
            Vector3 feet = player.transform.position;
            var health = player.GetComponent<Health>();
            if (health != null && health.currentHealth.Value <= 0f) { trail.Clear(); continue; }   // (po smrti nova stopa)
            if (trail.Count > 0 && (trail[trail.Count - 1] - feet).sqrMagnitude < TrailStep * TrailStep) continue;
            if (trail.Count > 0 && (trail[trail.Count - 1] - feet).sqrMagnitude > 64f) trail.Clear();   // teleport / oziveni
            trail.Add(feet);
            if (trail.Count > TrailLength) trail.RemoveAt(0);
        }
    }

    // Smer po stope cile: nejnovejsi bod stopy, ktery bot primo vidi (a neni moc daleko).
    bool TrailDirection(PlayerHero who, out Vector3 direction)
    {
        direction = Vector3.zero;
        if (who == null || !trails.TryGetValue(who, out var trail) || trail.Count == 0) return false;
        Vector3 feet = transform.position;
        Vector3 eye = feet + Vector3.up * 1.0f;
        for (int i = trail.Count - 1; i >= 0; i--)
        {
            Vector3 point = trail[i];
            Vector3 flat = point - feet;
            flat.y = 0f;
            if (flat.magnitude > 20f) continue;
            if (flat.magnitude < 0.5f) return false;   // uz stoji na nejnovejsim viditelnem bode
            if (Physics.Linecast(eye, point + Vector3.up * 1.0f, out RaycastHit hit, ~0, QueryTriggerInteraction.Ignore)
                && hit.collider.GetComponentInParent<PlayerHero>() == null) continue;
            // prah / schod: vyskocit
            if (point.y - feet.y > 0.25f && flat.magnitude < 1.6f) jumpRequest = true;
            direction = flat.normalized;
            return true;
        }
        return false;
    }

    PlayerHero chaseTarget;   // koho prave pronasleduje (pro stopu)
    bool pathIncomplete;      // navigace k cili nevede cela

    Vector3 detourGoal;
    float detourUntil;
    Vector3 stuckLastDir;
    float nextNoPathReset;
    bool reportedOffMesh;
}

// Navigacni sit pro boty: postavi se za behu na hostu (z koliznich tvaru mapy), poprve pri pridani bota.
// Mapa se tak muze libovolne upravovat - sit je vzdy aktualni.
public static class BotNavigation
{
    static NavMeshData navData;
    static NavMeshDataInstance navInstance;
    public static bool Ready => navData != null && navInstance.valid;

    // Jen mapa: podstavec lobby a scena uvodu POTG lezi kilometry pod mapou - kdyby se zapocitaly, sit by mela
    // tisice metru na vysku a nepostavila by se (boti pak nemaji kudy chodit).
    static Bounds MapBounds => MatchManager.ActiveMapBounds;

    // Po prepnuti mapy: sit se postavi znovu (pri dalsim pouziti).
    public static void Invalidate()
    {
        staticSources = null;
        dynamicRoots = null;
        // stavet az chvili po prepnuti mapy: objekty nove zapnute mapy se jeste upravuji (dvere spawnu, brany zon,
        // Destroy se provede az na konci snimku) - kolize mapy se do site sbiraji jen jednou
        nextBuildAttempt = Time.realtimeSinceStartup + 0.3f;
        rebuild = null;
        rebuildAgain = false;
        haveBuilt = false;
        if (navInstance.valid) navInstance.Remove();
        navInstance = default;
        navData = null;
        indoorSpots.Clear();
    }

    // Vlastni typ agenta: jako postava hrace (polomer 0,4 m - projde dvermi, vyska 1,85 m, schod jen 0,3 m, svah 42 st.).
    // Vychozi "Humanoid" pocita se schodem 0,75 m - sit pak vedla i pres hrany, ktere postava nevyjde.
    static int agentType = -1;
    public static NavMeshQueryFilter Filter => new NavMeshQueryFilter { agentTypeID = agentType >= 0 ? agentType : 0, areaMask = NavMesh.AllAreas };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        if (navInstance.valid) navInstance.Remove();
        navInstance = default;
        navData = null;
        agentType = -1;
        rebuild = null;
        rebuildAgain = false;
        haveBuilt = false;
        indoorSpots.Clear();
        staticSources = null;
        dynamicRoots = null;
    }

    // Zdroje site: kolize v rozsahu mapy (bez triggeru, postav hracu, tajnych mist, otevrenych bran).
    // Kolize mapy se sbiraji jen pri prvni stavbe (sber pres celou mapu trval na hlavnim vlakne ~100 ms a zasekl hru
    // pri kazdem otevreni brany); pri prestavbe za hry se znovu sbiraji jen brany a sklopne podlahy - jen ty se meni.
    static List<NavMeshBuildSource> staticSources;
    static List<Transform> dynamicRoots;

    static List<NavMeshBuildSource> CollectBuildSources(bool log)
    {
        // postavy hracu do site nepatri (byly by v ni diry)
        var controllers = Object.FindObjectsByType<CharacterController>();
        var states = new bool[controllers.Length];
        for (int i = 0; i < controllers.Length; i++)
        {
            states[i] = controllers[i].enabled;
            controllers[i].enabled = false;
        }

        var markups = new List<NavMeshBuildMarkup>();
        if (staticSources == null)
        {
            // jednou: vsechny kolize v rozsahu mapy krome bran a sklopnych podlah
            dynamicRoots = new List<Transform>();
            foreach (var gate in Object.FindObjectsByType<ZoneGate>(FindObjectsInactive.Include)) dynamicRoots.Add(gate.transform);
            foreach (var floor in Object.FindObjectsByType<FoldingFloor>(FindObjectsInactive.Include)) dynamicRoots.Add(floor.transform);
            var all = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(MapBounds, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, markups, all);
            all.RemoveAll(src => src.component is Collider c && (c.GetComponentInParent<ZoneGate>(true) != null || c.GetComponentInParent<FoldingFloor>(true) != null));
            FilterSources(all, log);
            staticSources = all;
        }

        // brany a sklopne podlahy pokazde znovu (otevreni / zavreni, pad podlahy)
        var dynamic = new List<NavMeshBuildSource>();
        foreach (var root in dynamicRoots)
            if (root != null && root.gameObject.activeInHierarchy && MapBounds.Contains(root.position))
                NavMeshBuilder.CollectSources(root, ~0, NavMeshCollectGeometry.PhysicsColliders, 0, markups, dynamic);
        FilterSources(dynamic, log);
        var sources = new List<NavMeshBuildSource>(staticSources.Count + dynamic.Count);
        sources.AddRange(staticSources);
        sources.AddRange(dynamic);

        for (int i = 0; i < controllers.Length; i++)
            if (controllers[i] != null) controllers[i].enabled = states[i];
        return sources;
    }

    static void FilterSources(List<NavMeshBuildSource> sources, bool log)
    {
        sources.RemoveAll(src => src.component is Collider c && c.isTrigger);
        // mista jen pro hrace (tajny tunel): boti o nich nevi
        sources.RemoveAll(src => src.component is Collider c && c.GetComponentInParent<BotNoNav>() != null);
        sources.RemoveAll(src => src.component is Collider c && c.GetComponentInParent<ZoneGate>() is ZoneGate gate && gate.defendersPass);
        // otevrene brany zon (mimo utok vsechny) - i kdyz jejich kolize jeste nestihla vypnout: po prepnuti mapy
        // (Tlacenice) se sit muze postavit driv, nez brana poprve probehne Update - spawny by pak byly v siti uzavrene
        int openGates = sources.RemoveAll(src => src.component is Collider c && c.GetComponentInParent<ZoneGate>() is ZoneGate gate
            && ZoneGate.ShouldBeOpen(gate.unlockAfter));
        if (log && openGates > 0) Debug.Log($"[Boti] Otevrene brany zon - vynechano kolizi: {openGates}.");
        // Mesh Collider s modelem bez Read/Write (rucne pridane kolize, napr. gauc s Maxem): stavitel site by hlasil
        // chybu (a v buildu by ho vynechal) - misto nej se do site da kvadr jeho obrysu.
        var unreadable = new List<string>();
        for (int i = 0; i < sources.Count; i++)
        {
            var src = sources[i];
            if (src.shape != NavMeshBuildSourceShape.Mesh || !(src.sourceObject is Mesh mesh) || mesh.isReadable) continue;
            if (!(src.component is Collider col)) continue;
            Bounds b = col.bounds;
            src.shape = NavMeshBuildSourceShape.Box;
            src.sourceObject = null;
            src.transform = Matrix4x4.TRS(b.center, Quaternion.identity, Vector3.one);
            src.size = b.size;
            sources[i] = src;
            if (unreadable.Count < 12) unreadable.Add(col.name);
        }
        if (log && unreadable.Count > 0)
            Debug.Log($"[Boti] Kolize s modelem bez Read/Write (v siti jako kvadr): {string.Join(", ", unreadable)}.");
    }

    // Zmena cest za hry (otevrena brana, spadla podlaha): stara sit plati dal a nova se postavi NA POZADI
    // (UpdateNavMeshDataAsync) - drive se stavela znovu na hlavnim vlakne a hra se na ~100 ms zasekla.
    static NavMeshBuildSettings builtSettings;
    static Bounds builtBounds;
    static bool haveBuilt;
    static AsyncOperation rebuild;
    static bool rebuildAgain;

    public static void Refresh()
    {
        if (!Ready || !haveBuilt) { Invalidate(); return; }
        if (rebuild != null && !rebuild.isDone) { rebuildAgain = true; return; }
        var sources = CollectBuildSources(false);
        var op = NavMeshBuilder.UpdateNavMeshDataAsync(navData, builtSettings, sources, builtBounds);
        rebuild = op;
        if (op == null) { Invalidate(); return; }
        op.completed += _ =>
        {
            if (op != rebuild) return;   // mezitim jina mapa
            rebuild = null;
            if (!Ready) return;
            // (mista uvnitr budov zustanou z prvni stavby - nove hledani kopiruje celou sit a zaseklo by hru)
            if (rebuildAgain) { rebuildAgain = false; Refresh(); }
        };
    }

    static float nextBuildAttempt;

    public static void EnsureBuilt()
    {
        if (Ready || Time.realtimeSinceStartup < nextBuildAttempt) return;
        nextBuildAttempt = Time.realtimeSinceStartup + 5f;   // (kdyz se nepovede, nezkouset kazdy snimek)

        float started = Time.realtimeSinceStartup;
        var sources = CollectBuildSources(true);
        Bounds bounds = new Bounds();
        bool any = false;
        foreach (var src in sources)
        {
            if (!(src.component is Collider c)) continue;
            if (!any) { bounds = c.bounds; any = true; }
            else bounds.Encapsulate(c.bounds);
        }
        if (!any) bounds = MapBounds;
        bounds.Expand(2f);

        // Nekolik nastaveni po sobe - vezme se prvni, ve kterem je na siti aspon jeden spawn
        // (vlastni typ agenta pri nekterych hrach nepokryl zem vubec, boti pak stali na spawnu).
        var custom = NavMesh.CreateSettings();
        Tune(ref custom);
        var tuned = NavMesh.GetSettingsByID(0);
        Tune(ref tuned);
        var humanoid = NavMesh.GetSettingsByID(0);
        var attempts = new[] { (tuned, "Humanoid upraveny"), (custom, "vlastni agent"), (humanoid, "Humanoid vychozi") };
        foreach (var (settings, label) in attempts)
        {
            if (settings.agentTypeID < 0) continue;
            if (navInstance.valid) navInstance.Remove();
            navData = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            navInstance = navData != null ? NavMesh.AddNavMeshData(navData) : default;
            agentType = settings.agentTypeID;
            int onSpawn = SpawnsOnMesh();
            var report = settings.ValidationReport(bounds);
            Debug.Log($"[Boti] Pokus '{label}' (agent {settings.agentTypeID}): {(navData == null ? "sit se nepostavila" : $"spawnu na siti {onSpawn}/2")}"
                + $"{(report != null && report.Length > 0 ? ", hlaseni: " + string.Join("; ", report) : "")}.");
            builtSettings = settings;
            if (navData != null && onSpawn > 0) break;
        }
        builtBounds = bounds;
        haveBuilt = navData != null;

        FindIndoorSpots();
        // diagnostika: kolik zdroju, jak velka sit, kde je nejblizsi sit od spawnu
        var tri = NavMesh.CalculateTriangulation();
        float minY = float.MaxValue, maxY = float.MinValue;
        if (tri.vertices != null)
            foreach (var v in tri.vertices) { minY = Mathf.Min(minY, v.y); maxY = Mathf.Max(maxY, v.y); }
        Debug.Log($"[Boti] Zdroju: {sources.Count}, rozsah {bounds.min:0} - {bounds.max:0}, vrcholu site: {(tri.vertices != null ? tri.vertices.Length : 0)}"
            + $"{(minY <= maxY ? $", vyska site {minY:0.0} az {maxY:0.0} m" : "")}.");
        foreach (var spawnName in new[] { "SpawnPoint_Team0", "SpawnPoint_Team1" })
        {
            var spawnMarker = GameObject.Find(spawnName);
            if (spawnMarker == null) continue;
            // co je v prostoru nad spawnem (tam, kde by mel stat bot) - to muze zakryvat zem
            Vector3 sp = spawnMarker.transform.position;
            var blockers = new List<string>();
            foreach (var src in sources)
            {
                if (!(src.component is Collider c)) continue;
                var cb = c.bounds;
                if (sp.x < cb.min.x || sp.x > cb.max.x || sp.z < cb.min.z || sp.z > cb.max.z) continue;
                blockers.Add($"{c.name} ({c.GetType().Name}, y {cb.min.y:0.0}-{cb.max.y:0.0}{(c is MeshCollider mc && mc.convex ? ", konvexni" : "")})");
            }
            Debug.Log($"[Boti] {spawnName} {sp:0.0}: kolize ve sloupci nad nim: {(blockers.Count == 0 ? "ZADNA" : string.Join("; ", blockers))}");
            bool near = NavMesh.SamplePosition(spawnMarker.transform.position, out var nearHit, 60f, Filter);
            // nejblizsi vrchol site bez ohledu na typ agenta (rozlisi "sit tu neni" od "dotaz na sit selhava")
            float nearestVertex = float.MaxValue;
            Vector3 nearestPoint = Vector3.zero;
            if (tri.vertices != null)
                foreach (var v in tri.vertices)
                {
                    float d = (v - sp).sqrMagnitude;
                    if (d < nearestVertex) { nearestVertex = d; nearestPoint = v; }
                }
            Debug.Log($"[Boti] {spawnName}: nejblizsi sit {(near ? $"{Vector3.Distance(nearHit.position, spawnMarker.transform.position):0.0} m ({nearHit.position:0.0})" : "NENI do 60 m")}"
                + $", nejblizsi vrchol {(nearestVertex < float.MaxValue ? $"{Mathf.Sqrt(nearestVertex):0.0} m ({nearestPoint:0.0})" : "zadny")}.");
        }
        for (int i = 1; i <= MatchManager.MaxCapturePoints; i++)
        {
            var marker = GameObject.Find($"CapturePoint_{i}");
            if (marker == null) continue;
            // znacka bodu je nad podlahou: najit podlahu pod ni, na ni sit a cestu z nektereho spawnu
            Vector3 floor = marker.transform.position;
            if (Physics.Raycast(floor + Vector3.up * 0.5f, Vector3.down, out var ground, 15f, ~0, QueryTriggerInteraction.Ignore))
                floor = ground.point;
            bool on = NavMesh.SamplePosition(floor, out var hit, 1.5f, Filter);
            string path = "bez spawnu";
            var spawn = GameObject.Find("SpawnPoint_Team0") ?? GameObject.Find("SpawnPoint_Team1");
            if (on && spawn != null && NavMesh.SamplePosition(spawn.transform.position, out var from, 4f, Filter))
            {
                var navPath = new NavMeshPath();
                NavMesh.CalculatePath(from.position, hit.position, Filter, navPath);
                path = navPath.status == NavMeshPathStatus.PathComplete ? "cesta ze spawnu VEDE" : "cesta ze spawnu NEVEDE";
            }
            Debug.Log($"[Boti] Bod {MatchManager.PointNames[i - 1]}: sit na podlaze {(on ? "ANO" : "NE")}, {path}.");
        }
        Debug.Log($"[Boti] Navigacni sit postavena za {Time.realtimeSinceStartup - started:0.0} s, mist pod strechou: {indoorSpots.Count}.");
        if (navData == null) Debug.LogWarning("[Boti] Navigacni sit se NEPOSTAVILA.");
    }

    static void Tune(ref NavMeshBuildSettings settings)
    {
        settings.agentRadius = 0.4f;    // (0,6 m zavrelo dvere chaty - boti nemeli kudy dovnitr)
        settings.agentHeight = 1.85f;   // (zarubne a prostor pod schody)
        settings.agentClimb = 0.45f;    // prahy a vyssi schody - bot je preskoci
        settings.agentSlope = 42f;
        settings.overrideVoxelSize = true;
        settings.voxelSize = 0.15f;     // jemnejsi mrizka - uzke pruchody (dvere) v siti zustanou
    }

    // Kolik spawnu (0-2) stoji na prave postavene siti.
    static int SpawnsOnMesh()
    {
        int count = 0;
        foreach (var spawnName in new[] { "SpawnPoint_Team0", "SpawnPoint_Team1" })
        {
            var spawnMarker = GameObject.Find(spawnName);
            if (spawnMarker != null && NavMesh.SamplePosition(spawnMarker.transform.position, out _, 2.5f, Filter)) count++;
        }
        return count;
    }

    // Mista uvnitr budov (chaty, kulna...): body navigacni site, nad kterymi je do 6 m strop.
    static readonly List<Vector3> indoorSpots = new List<Vector3>();

    static void FindIndoorSpots()
    {
        indoorSpots.Clear();
        var mesh = NavMesh.CalculateTriangulation();
        if (mesh.indices == null || mesh.indices.Length < 3) return;
        var random = new System.Random(12345);
        int triangles = mesh.indices.Length / 3;
        for (int attempt = 0; attempt < 1500 && indoorSpots.Count < 80; attempt++)
        {
            int t = random.Next(triangles) * 3;
            Vector3 a = mesh.vertices[mesh.indices[t]], b = mesh.vertices[mesh.indices[t + 1]], c = mesh.vertices[mesh.indices[t + 2]];
            float u = (float)random.NextDouble(), v = (float)random.NextDouble();
            if (u + v > 1f) { u = 1f - u; v = 1f - v; }
            Vector3 p = a + (b - a) * u + (c - a) * v;
            if (!Physics.Raycast(p + Vector3.up * 0.3f, Vector3.up, 6f, ~0, QueryTriggerInteraction.Ignore)) continue;
            bool near = false;
            foreach (var s in indoorSpots)
                if ((s - p).sqrMagnitude < 9f) { near = true; break; }
            if (!near) indoorSpots.Add(p);
        }
    }

    public static Vector3? RandomIndoorSpot()
    {
        if (indoorSpots.Count == 0) return null;
        return indoorSpots[Random.Range(0, indoorSpots.Count)];
    }
}

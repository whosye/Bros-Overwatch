using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

public class WeaponShooting : NetworkBehaviour
{
    public WeaponDefinition weapon;
    public Camera playerCamera;
    public NetworkVariable<float> presentationPitch = new NetworkVariable<float>(0f,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);
    float nextPresentationPitch;

    int currentAmmo;
    float nextFireTime;
    bool ammoInitialized;
    bool reloading;
    float reloadEndTime;
    FirstPersonController fpc;

    public int CurrentAmmo => currentAmmo;

    // Velikost zasobniku; schopnost ji muze docasne zvetsit (Viktorova ultimatka: 30 naboju).
    public int MaxAmmo => weapon == null ? 0 : ammoOverride > 0 ? ammoOverride : weapon.maxAmmo;
    int ammoOverride;

    // Zvetsi zasobnik a rovnou ho naplni; 0 vrati normalni velikost (naboje navic propadnou).
    public void SetMagazineOverride(int ammo)
    {
        ammoOverride = ammo;
        if (weapon == null || !weapon.HasAmmo) return;

        if (ammo > 0)
            InstantReload();
        else
            currentAmmo = Mathf.Min(currentAmmo, weapon.maxAmmo);
    }
    public bool IsReloading => reloading;

    // Posileny vystrel (Sindel): kazdy N-ty vystrel ze zasobniku (3., 6., 9.). Zbran pred nim zrudne (HeldWeapons).
    public bool PowerShotReady => weapon != null && weapon.powerShotEvery > 0 && weapon.HasAmmo && !reloading
        && currentAmmo > 0 && (MaxAmmo - currentAmmo + 1) % weapon.powerShotEvery == 0;
    public const float PowerShotKick = 3.5f;   // zvednuti kamery (stupne) - bezny vystrel nehazi

    HeldWeapons held;
    AudioSource reloadAudio;
    AudioSource bowDrawAudio;

    void StopBowDrawAudio()
    {
        if (bowDrawAudio != null)
        {
            bowDrawAudio.Stop();
            Destroy(bowDrawAudio.gameObject);
        }
        bowDrawAudio = null;
    }

    void PlayBowDrawAudio(bool shortDraw = false)
    {
        StopBowDrawAudio();
        var clip = shortDraw ? CollectedAudioBank.Pick("mirek_weapon.draw.short") : null;
        if (clip == null) clip = CollectedAudioBank.Pick("mirek_weapon.draw");
        if (clip == null) return;
        float duration = shortDraw && rapid != null ? rapid.interval : weapon != null ? weapon.chargeTime : clip.length;
        bowDrawAudio = ProceduralSfx.PlayTracked(clip, transform.position, 0.5f, 22f,
            spatial: !ProceduralSfx.IsLocalPlayer(this), pitch: clip.length / Mathf.Max(0.05f, duration), kind: SfxKind.Weapon);
        if (bowDrawAudio != null) bowDrawAudio.transform.SetParent(transform, true);
    }

    void StopReloadAudio()
    {
        if (reloadAudio != null)
        {
            reloadAudio.Stop();
            Destroy(reloadAudio.gameObject);
        }
        reloadAudio = null;
    }

    void PlayReloadAudio(float duration)
    {
        StopReloadAudio();
        var clip = CollectedAudioBank.ForActor(this, CollectedAudioBank.WeaponCue(weapon) + "_reload", ProceduralSfx.Reload);
        reloadAudio = ProceduralSfx.PlayTracked(clip, transform.position, 0.6f, 22f,
            spatial: !ProceduralSfx.IsLocalPlayer(this), pitch: clip != null ? clip.length / Mathf.Max(0.05f, duration) : 1f, kind: SfxKind.Weapon);
        if (reloadAudio != null) reloadAudio.transform.SetParent(transform, true);
    }

    void PlayMeleeSwing(Vector3 position)
    {
        // Preserve a hand-authored weapon recording if one is present.
        var clip = weapon != null && weapon.fireSound != null ? weapon.fireSound
            : CollectedAudioBank.ForActor(this, CollectedAudioBank.WeaponCue(weapon) + "_weapon.swing", ProceduralSfx.Dash);
        ProceduralSfx.PlayForActor(this, clip, position, 0.6f, 25f);
    }

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
        held = GetComponent<HeldWeapons>();
        if (held == null)
            held = gameObject.AddComponent<HeldWeapons>();
    }

    void Start()
    {
        if (!ammoInitialized && weapon != null)
        {
            currentAmmo = MaxAmmo;
            ammoInitialized = true;
        }
    }

    // Uskok (Viktor) zbran rovnou prebije.
    public void InstantReload()
    {
        if (weapon == null || !weapon.HasAmmo) return;

        // Prebijeni, ktere zrovna bezi, se ukonci i vizualne (jinak by zbran zustala sklopena mimo obraz).
        if (reloading)
        {
            StopReloadAudio();
            held.StopReload();
            StopReloadServerRpc();
        }

        reloading = false;
        currentAmmo = MaxAmmo;
    }

    [ServerRpc]
    void StopReloadServerRpc()
    {
        StopReloadClientRpc();
    }

    [ClientRpc]
    void StopReloadClientRpc()
    {
        StopReloadAudio();
        if (!IsOwner)
            held.StopReload();
    }

    VisorAbility visor;

    // Smer strely: normalne stred obrazovky, s aktivnim taktickym zamerovacem primo na zamereny cil.
    Vector3 AimDirection()
    {
        if (visor == null)
            visor = GetComponent<VisorAbility>();

        if (visor != null && visor.TryGetAim(out Vector3 point))
            return (point - playerCamera.transform.position).normalized;

        return playerCamera.transform.forward;
    }

    // Chvili nestrilet (napr. hned po odpaleni balvanu levym tlacitkem).
    public void HoldFire(float seconds)
    {
        nextFireTime = Mathf.Max(nextFireTime, Time.time + seconds);
    }

    public void SetWeapon(WeaponDefinition newWeapon)
    {
        if (newWeapon == null) return;

        charging = false;
        StopBowDrawAudio();
        scopedCharge = 0f;
        StopBoltCycle();
        weapon = newWeapon;
        burstLeft = 0;
        ammoOverride = 0;
        currentAmmo = newWeapon.maxAmmo;
        ammoInitialized = true;
        reloading = false;
        StopReloadAudio();
    }

    // Bot (BotBrain) misto mysi a klavesnice - jen na hostu.
    public BotBrain Bot { get; set; }
    bool FireHeld => Bot != null ? Bot.FireHeld : Mouse.current.leftButton.isPressed;
    bool FirePressed => Bot != null ? Bot.FirePressedThisFrame : Mouse.current.leftButton.wasPressedThisFrame;

    void Update()
    {
        using var perfScope = PerfMarkers.PlayerShooting.Auto();
        if (!IsOwner) return;
        if (weapon == null) return;

        if ((weapon.revolverReload || weapon.HasScopedShot) && IsSpawned && playerCamera != null && Time.time >= nextPresentationPitch)
        {
            nextPresentationPitch = Time.time + 0.05f;
            float pitch = Mathf.DeltaAngle(0f, playerCamera.transform.localEulerAngles.x);
            if (Mathf.Abs(pitch - presentationPitch.Value) > 0.25f) presentationPitch.Value = pitch;
        }

        // Prebijeni dobehne, i kdyz hrac zrovna nemuze strilet (schopnost, blok).
        if (reloading)
        {
            if (fpc != null && fpc.IsDead)
            {
                reloading = false;
                StopReloadAudio();
                held.StopReload();
                StopReloadServerRpc();
                return;
            }
            if (Time.time < reloadEndTime) return;

            reloading = false;
            currentAmmo = MaxAmmo;
        }

        // Prazdny zasobnik se prebije sam.
        if (weapon.HasAmmo && currentAmmo <= 0 && (fpc == null || !fpc.CannotAct))
        {
            Reload();
            return;
        }

        if ((fpc != null && (fpc.ShootBlocked || fpc.RushActive || fpc.BlockActive)) || (Bot == null && !GameSettings.CursorLocked))
        {
            if (charging) DrawServerRpc(false);   // (ostatni: luk zase povolit)
            charging = false;
            StopBowDrawAudio();
            burstLeft = 0;
            return;
        }

        // Trojsek (Pova): utoky ridi TripleSlashAbility
        if (weapon.comboRotation) return;

        // Odveta (Pova): leve tlacitko tesne po bloku vrati ranu (BlockAbility) - obycejny sek se nespusti
        if (counterBlock == null) counterBlock = GetComponent<BlockAbility>();
        if (counterBlock != null && counterBlock.CounterBusy) return;

        // Luk: drzenim se natahuje, pustenim vystreli.
        if (weapon.IsCharged)
        {
            UpdateCharged();
            return;
        }

        // u packy kotle je R "zatopit" (Boiler), ne nabijeni
        if (Bot == null ? Keyboard.current.rKey.wasPressedThisFrame && !Boiler.LocalCanUse && !PelletFeeder.LocalCanUse : Bot.ConsumeReload())
        {
            Reload();
            return;
        }

        // Sniper: s pribliseni se rana nabiji a strili se po jedne; bez nej je to obycejny samopal.
        if (weapon.HasScopedShot)
        {
            if (scope == null)
                scope = GetComponent<ScopeZoom>();
            if (scope != null && scope.Zoomed)
            {
                UpdateScoped();
                return;
            }
            scopedCharge = 0f;
        }

        // zbytek davky dobehne i po pusteni tlacitka
        if (burstLeft > 0)
        {
            if (Time.time >= nextBurstShot)
            {
                burstLeft--;
                nextBurstShot = Time.time + weapon.burstInterval;
                Fire(true);
            }
            return;
        }

        if (FireHeld && Time.time >= nextFireTime)
            Fire();
    }

    // Davka (Bard): po prvni strele dobehnou dalsi; vsechny strely davky jsou (ne)do taktu podle prvni.
    int burstLeft;
    float nextBurstShot;
    bool burstOnBeat;

    // ---------------- odstrel s pribliseni ----------------

    ScopeZoom scope;
    float scopedCharge;

    // Jak hlava vysoko: horni cast kapsle hrace.
    public const float HeadHeight = 0.38f;

    void UpdateScoped()
    {
        // pretahovani zaveru po rane: nestrili se a rana se nenabiji
        if (Time.time < boltUntil)
        {
            scopedCharge = 0f;
            return;
        }

        float previousCharge = scopedCharge;
        scopedCharge = Mathf.Clamp01(scopedCharge + Time.deltaTime / Mathf.Max(0.05f, weapon.scopedChargeTime));
        if (previousCharge < 1f && scopedCharge >= 1f)
            ProceduralSfx.PlayForActor(this, CollectedAudioBank.ForActor(this, "kondulic_scope.ready"), transform.position, 0.35f);

        if (!FirePressed || Time.time < nextFireTime) return;

        int cost = Mathf.Max(1, weapon.scopedAmmoCost);
        if (weapon.HasAmmo && currentAmmo < cost)
        {
            nextFireTime = Time.time + 0.35f;
            ProceduralSfx.PlayForActor(this, CollectedAudioBank.ForActor(this, "combat_empty", ProceduralSfx.Empty), transform.position, 0.6f);
            if (currentAmmo <= 0) Reload();
            return;
        }

        float charge = scopedCharge;
        bool full = charge >= 0.999f;
        scopedCharge = 0f;
        nextFireTime = Time.time + 0.6f;
        if (weapon.HasAmmo)
            currentAmmo -= cost;

        PlayShot(playerCamera.transform.position, true, 1f);
        ShotFxServerRpc(false, true, false);
        held.Swing(1f, scoped: true);

        Vector3 origin = playerCamera.transform.position;
        Vector3 direction = playerCamera.transform.forward;
        Vector3 end = origin + direction * weapon.range;
        var hits = Physics.RaycastAll(origin, direction, weapon.range, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            var owner = hit.collider.GetComponentInParent<NetworkObject>();
            if (owner != null && owner == NetworkObject) continue;

            // i plne nabity odstrel slabne se vzdalenosti
            float damage = Mathf.Lerp(weapon.scopedMinDamage, weapon.scopedMaxDamage, charge)
                * weapon.ScopedRangeFactor(Vector3.Distance(origin, hit.point));
            bool headshot = full && weapon.headshotMultiplier > 1f && hit.collider.GetComponentInParent<Health>() != null
                && hit.point.y >= hit.collider.bounds.max.y - HeadHeight;
            if (headshot)
            {
                damage *= weapon.headshotMultiplier;
                ProceduralSfx.PlayForActor(this, ProceduralSfx.StunConfirm, playerCamera.transform.position, 1f);
            }

            ApplyHit(hit.collider, hit.point, full ? 2f : 1.2f, damage, hit.normal, headshot: headshot);
            end = hit.point;
            break;
        }

        // Stopa vystrelu (vidi ji vsichni, at je jasne, odkud sniper strili).
        Vector3 muzzle = origin + playerCamera.transform.right * 0.15f - playerCamera.transform.up * 0.12f;
        var team = GetComponent<PlayerTeam>();
        if (!ReplayPlayer.Active) Fx.SniperTracer(muzzle, end, team != null ? team.teamId.Value : -1, full);
        TracerServerRpc(muzzle, end, full);

        // zaver (kdyz zbyvaji naboje; prazdny zasobnik se rovnou prebiji)
        if (weapon.boltCycleTime > 0f && (!weapon.HasAmmo || currentAmmo > 0))
        {
            boltUntil = Time.time + weapon.boltCycleTime;
            nextFireTime = Mathf.Max(nextFireTime, boltUntil);
            boltFx = StartCoroutine(BoltFx(weapon.boltCycleTime));
        }
    }

    float boltUntil;
    Coroutine boltFx;

    void StopBoltCycle()
    {
        if (boltFx != null) StopCoroutine(boltFx);
        boltFx = null;
        boltUntil = 0f;
    }

    // Zvuk + animace pretazeni zaveru (chvili po vystrelu, at se neslije s ranou).
    System.Collections.IEnumerator BoltFx(float duration)
    {
        const float delay = 0.12f;
        yield return new WaitForSeconds(delay);
        boltFx = null;
        if (reloading || (fpc != null && fpc.IsDead)) yield break;
        float length = Mathf.Max(0.1f, duration - delay);
        PlayBoltFx(length);
        BoltFxServerRpc(length);
    }

    void PlayBoltFx(float duration)
    {
        held.PlayBoltCycle(duration);
        ProceduralSfx.PlayForActor(this, ProceduralSfx.Reload, transform.position, 0.7f, 22f);
    }

    [ServerRpc]
    void BoltFxServerRpc(float duration) => BoltFxClientRpc(Mathf.Clamp(duration, 0.05f, 3f));

    [ClientRpc]
    void BoltFxClientRpc(float duration)
    {
        if (IsOwner || ReplayPlayer.Active) return;
        PlayBoltFx(duration);
    }

    [ServerRpc]
    void TracerServerRpc(Vector3 from, Vector3 to, bool full)
    {
        var team = GetComponent<PlayerTeam>();
        TracerClientRpc(from, to, full, team != null ? team.teamId.Value : -1);
    }

    [ClientRpc]
    void TracerClientRpc(Vector3 from, Vector3 to, bool full, int shooterTeam)
    {
        // Owners already predicted this effect (including host-owned bots). Color is viewer-relative,
        // not ownership-relative: an enemy bot is still red on its owning host.
        if (IsOwner || ReplayPlayer.Active) return;
        Fx.SniperTracer(from, to, shooterTeam, full);
    }

    // ---------------- luk ----------------

    bool charging;
    public bool IsDrawingBow => isActiveAndEnabled && weapon != null && weapon.IsCharged && charging
        && FireHeld && (fpc == null || !fpc.ShootBlocked)
        && (Bot != null || GameSettings.CursorLocked)
        && !(rapid != null && rapid.enabled && rapid.IsActive);

    void OnDisable()
    {
        charging = false;
        StopBoltCycle();
        StopBowDrawAudio();
        StopReloadAudio();
    }
    float chargeStart;
    RapidFireAbility rapid;
    BlockAbility counterBlock;

    // Jak moc je luk natazeny (0-1), pro HUD a model zbrane.
    public float ChargeFraction => Mathf.Max(Mathf.Max(Mathf.Max(ForcedCharge, scopedCharge), Mathf.Max(RapidDraw, RemoteDraw)), charging && weapon != null && weapon.chargeTime > 0f
        ? Mathf.Clamp01((Time.time - chargeStart) / weapon.chargeTime)
        : 0f);

    // Natahovani luku u ostatnich hracu (posila majitel): postava ve 3. osobe natahuje tetivu.
    float remoteDrawStart = -1f;
    float RemoteDraw => remoteDrawStart >= 0f && weapon != null && weapon.chargeTime > 0f
        ? Mathf.Clamp01((Time.time - remoteDrawStart) / weapon.chargeTime) : 0f;

    [ServerRpc]
    void DrawServerRpc(bool on, bool shortDraw = false) => DrawClientRpc(on, shortDraw);

    [ClientRpc]
    void DrawClientRpc(bool on, bool shortDraw)
    {
        if (IsOwner) return;
        remoteDrawStart = on ? Time.time : -1f;
        if (on) PlayBowDrawAudio(shortDraw);
        else StopBowDrawAudio();
    }

    // Rychlopalba: kazdy sip se rychle natahne (za 'interval') a hned vyleti - jen pro vzhled natahovani.
    float rapidDrawStart = -1f;
    float RapidDraw => rapidDrawStart >= 0f && rapid != null && rapid.interval > 0f
        ? Mathf.Clamp01((Time.time - rapidDrawStart) / rapid.interval) : 0f;
    public bool RapidDrawing => rapidDrawStart >= 0f;

    // Natazeni ridi schopnost (priprava Mirkovy ultimatky), ne hrac.
    public float ForcedCharge { get; set; }

    void UpdateCharged()
    {
        if (rapid == null)
            rapid = GetComponent<RapidFireAbility>();

        bool down = FireHeld;

        // Rychlopalba: sipy leti plnou rychlosti jeden za druhym - kazdy se rychle natahne (za 'interval') a hned vyleti.
        if (rapid != null && rapid.enabled && rapid.IsActive)
        {
            charging = false;
            if (!down)
            {
                StopBowDrawAudio();
                rapidDrawStart = -1f;
                return;
            }
            if (rapidDrawStart < 0f)
            {
                rapidDrawStart = Time.time;
                PlayBowDrawAudio(true);
                DrawServerRpc(true, true);
            }
            if (Time.time - rapidDrawStart >= rapid.interval && Time.time >= nextFireTime)
            {
                nextFireTime = Time.time + rapid.interval * 0.5f;
                FireArrow(1f, true);
                rapid.ConsumeShot();
                rapidDrawStart = rapid.IsActive ? Time.time : -1f;   // hned dalsi sip
                if (rapidDrawStart >= 0f)
                {
                    PlayBowDrawAudio(true);
                    DrawServerRpc(true, true);
                }
            }
            return;
        }
        rapidDrawStart = -1f;

        if (down)
        {
            if (!charging && Time.time >= nextFireTime)
            {
                charging = true;
                chargeStart = Time.time;
                PlayBowDrawAudio();
                DrawServerRpc(true);
            }
        }
        else if (charging)
        {
            float charge = ChargeFraction;
            charging = false;
            nextFireTime = Time.time + 1f / Mathf.Max(0.1f, weapon.fireRate);
            FireArrow(charge, false);
        }
    }

    void FireArrow(float charge, bool rapidShot)
    {
        StopBowDrawAudio();
        ProceduralSfx.PlayForActor(this, ProceduralSfx.BowRelease, playerCamera.transform.position,
            0.45f + 0.3f * charge, 30f);
        ShotFxServerRpc(true, false, false);
        held.Swing();

        Vector3 direction = playerCamera.transform.forward;
        FireProjectileServerRpc(playerCamera.transform.position + direction * 0.6f, direction, charge, rapidShot, false);
    }

    void Fire(bool burstShot = false)
    {
        bool melee = weapon.IsMelee;

        if (weapon.HasAmmo && currentAmmo <= 0)
        {
            burstLeft = 0;
            if (burstShot) return;
            nextFireTime = Time.time + 0.35f;
            ProceduralSfx.PlayForActor(this, CollectedAudioBank.ForActor(this, "combat_empty", ProceduralSfx.Empty), transform.position, 0.6f);
            return;
        }

        if (!burstShot)
        {
            nextFireTime = Time.time + 1f / weapon.fireRate;
            burstLeft = Mathf.Max(0, weapon.burstCount - 1);
            nextBurstShot = Time.time + weapon.burstInterval;
            // Bard: vystrel do taktu (rytmus) - vetsi poskozeni a lecivy puls spoluhracum
            burstOnBeat = BardAbility.ShotOnBeat(gameObject);
            if (burstOnBeat && Bot == null)
                BardAbility.NoteLocalBeatShot(transform.position);
        }
        bool power = !melee && PowerShotReady;
        if (weapon.HasAmmo)
            currentAmmo--;

        if (melee) PlayMeleeSwing(playerCamera.transform.position);
        else PlayShot(playerCamera.transform.position, false, 0.8f);
        if (power)
        {
            PlayPowerShot(playerCamera.transform.position);
            if (fpc != null && Bot == null) fpc.AddRecoil(PowerShotKick);
        }
        ShotFxServerRpc(melee, false, power);
        held.Swing(power ? 2.4f : 1f);

        if (weapon.IsProjectile)
        {
            // Projektil: server ho spusti a simuluje, klienti dostanou vizual.
            Vector3 direction = playerCamera.transform.forward;
            FireProjectileServerRpc(playerCamera.transform.position + direction * 0.6f, direction, 1f, false, burstOnBeat);
            return;
        }

        if (melee)
        {
            SwingMelee();
            return;
        }

        // Vlastni telo strelu nezastavi (kamera je uvnitr kapsle hrace).
        Vector3 shotOrigin = playerCamera.transform.position;
        Vector3 shotDirection = AimDirection();
        var hits = Physics.RaycastAll(shotOrigin, shotDirection, weapon.range, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        RaycastHit? first = null;
        foreach (var hit in hits)
        {
            var owner = hit.collider.GetComponentInParent<NetworkObject>();
            if (owner != null && owner == NetworkObject) continue;
            first = hit;
            break;
        }

        // Tlustsi strela (Sindel): kdyz tenky paprsek tesne mine nepritele, chyti ho - ale jen pred prvni prekazkou.
        bool firstIsPlayer = first.HasValue && first.Value.collider.GetComponentInParent<Health>() != null;
        if (weapon.hitscanRadius > 0.001f && !firstIsPlayer)
        {
            float reach = first.HasValue ? first.Value.distance : weapon.range;
            var thick = Physics.SphereCastAll(shotOrigin, weapon.hitscanRadius, shotDirection, reach, ~0, QueryTriggerInteraction.Ignore);
            System.Array.Sort(thick, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var hit in thick)
            {
                if (hit.distance <= 0f) continue;
                var owner = hit.collider.GetComponentInParent<NetworkObject>();
                if (owner != null && owner == NetworkObject) continue;
                var target = hit.collider.GetComponentInParent<Health>();
                if (target == null || Combat.SameTeam(gameObject, target.gameObject)) continue;
                if (Physics.Linecast(shotOrigin, hit.point, out RaycastHit blocker, ~0, QueryTriggerInteraction.Ignore)
                    && blocker.collider.GetComponentInParent<Health>() == null
                    && blocker.collider.GetComponentInParent<NetworkObject>() != NetworkObject) continue;   // roh / hrana mezi
                first = hit;
                break;
            }
        }

        if (WaterFlow.RaycastSurface(shotOrigin, shotDirection, first.HasValue ? first.Value.distance : weapon.range, out var waterPoint))
        {
            PlaySurfaceImpact(weapon, waterPoint, AudioSurfaceKind.Water, false);
            ImpactFxServerRpc(waterPoint, Vector3.up, 0.5f, true, false, false, 0f, (byte)AudioSurfaceKind.Water);
            // Keep damage to a submerged player; avoid a second ground sound below the water.
            if (!first.HasValue || first.Value.collider.GetComponentInParent<Health>() == null) return;
        }

        // minul (nezasahl nepritele ani terc): hrdina s weaponMissLineChance se obcas ozve (Sindel)
        if (!first.HasValue || !HitsEnemy(first.Value.collider))
            MaybeSayWeaponMiss();

        if (first.HasValue)
        {
            var hit = first.Value;

            // Zasah do hlavy u bezne hitscan zbrane (napr. Sindelova pistole; sniper ma vlastni odstrel s pribliseni).
            if (weapon.headshotMultiplier > 1f && !weapon.HasScopedShot && hit.collider.GetComponentInParent<Health>() != null
                && hit.point.y >= hit.collider.bounds.max.y - HeadHeight)
            {
                float body = DamageFor(hit.collider, hit.point) * (power ? weapon.powerShotDamageScale : 1f);
                ProceduralSfx.PlayForActor(this, ProceduralSfx.StunConfirm, playerCamera.transform.position, 0.8f);
                ApplyHit(hit.collider, hit.point, power ? 2.4f : 1.3f, body * weapon.headshotMultiplier, hit.normal, power, headshot: true);
            }
            else if (power)
                ApplyHit(hit.collider, hit.point, 2.2f, DamageFor(hit.collider, hit.point) * weapon.powerShotDamageScale, hit.normal, true);
            else
                ApplyHit(hit.collider, hit.point, 1f, normal: hit.normal);
        }
    }

    float nextWeaponMissLine;

    bool HitsEnemy(Collider col)
    {
        if (col.GetComponentInParent<Target>() != null) return true;
        var health = col.GetComponentInParent<Health>();
        return health != null && !Combat.SameTeam(gameObject, health.gameObject);
    }

    // Hlaska "minul jsem" po minutem vystrelu: s danou sanci, po hlasce 6-10 s pauza (pistole strili rychle).
    void MaybeSayWeaponMiss()
    {
        var hero = GetComponent<PlayerHero>();
        if (hero == null || hero.Hero == null || hero.Hero.weaponMissLineChance <= 0f || Time.time < nextWeaponMissLine) return;
        if (Random.value >= hero.Hero.weaponMissLineChance) return;
        nextWeaponMissLine = Time.time + Random.Range(6f, 10f);
        hero.Say(VoiceKind.Miss);
    }

    // Uder: siroky oblouk pred hracem (~110 st.) a k tomu 0,5 m tolerance do stran - zasahne vsechny nepratele
    // v dosahu, na ktere je volny vyhled (ne pres zed). Kdyz nikoho, zasah do zdi pred hracem (jiskry).
    const float MeleeSlack = 0.5f;
    const float ComboWindow = 1f;
    int comboStep;
    float lastSwing = -10f;
    int surfaceSwingCount;
    float surfaceSlashAngle;

    void SwingMelee()
    {
        surfaceSlashAngle = weapon.heldModel == HeldModel.Axe
            ? (surfaceSwingCount % 2 == 0 ? -45f : 45f) : 0f;
        surfaceSwingCount++;
        Vector3 origin = playerCamera.transform.position;
        Vector3 forward = playerCamera.transform.forward;

        // kombo (Max): treti uder po sobe je silnejsi, sirsi a odhodi
        bool finisher = false;
        if (weapon.comboFinisherDamage > 0f)
        {
            comboStep = Time.time - lastSwing <= ComboWindow ? comboStep + 1 : 0;
            finisher = comboStep >= 2;
            if (finisher)
            {
                comboStep = -1;
                nextFireTime = Mathf.Max(nextFireTime, Time.time + 0.35f);   // po finisheru kratka pauza
            }
        }
        lastSwing = Time.time;
        float arc = finisher ? weapon.comboFinisherArc : weapon.meleeArc;
        var struck = new System.Collections.Generic.HashSet<Object>();
        bool any = false;
        foreach (var col in Physics.OverlapSphere(origin, weapon.range + MeleeSlack, ~0, QueryTriggerInteraction.Ignore))
        {
            var owner = col.GetComponentInParent<NetworkObject>();
            if (owner != null && owner == NetworkObject) continue;
            Object victim = col.GetComponentInParent<Health>();
            if (victim == null) victim = col.GetComponentInParent<Target>();
            if (victim == null) victim = col.GetComponentInParent<BoulderHitbox>();
            if (victim == null) victim = col.GetComponentInParent<TrapHitbox>();
            if (victim == null) victim = col.GetComponentInParent<GollumHitbox>();
            if (victim == null || struck.Contains(victim)) continue;
            if (victim is Health h && Combat.SameTeam(gameObject, h.gameObject)) continue;

            Vector3 point = Combat.ClosestPoint(col, origin);
            Vector3 to = point - origin;
            float along = Vector3.Dot(to, forward);
            if (along < -0.2f || to.magnitude > weapon.range + MeleeSlack) continue;
            float lateral = (to - forward * along).magnitude;
            if (Vector3.Angle(forward, to) > arc && lateral > MeleeSlack) continue;

            // ne pres zed
            if (Physics.Linecast(origin, point, out RaycastHit block, ~0, QueryTriggerInteraction.Ignore)
                && block.collider != col && block.collider.GetComponentInParent<NetworkObject>() != NetworkObject
                && block.collider.GetComponentInParent<NetworkObject>() != owner)
                continue;

            struck.Add(victim);
            if (finisher)
            {
                ApplyHit(col, point, 2f, weapon.comboFinisherDamage);
                if (weapon.comboFinisherKnockback > 0f && victim is Health pushed && pushed.TryGetComponent<NetworkObject>(out var pushedObject))
                {
                    Vector3 away = new Vector3(to.x, 0f, to.z).normalized;
                    KnockbackServerRpc(pushedObject, away * weapon.comboFinisherKnockback + Vector3.up * 3f);
                }
            }
            else
                ApplyHit(col, point, 1.4f);
            any = true;
        }
        if (any) return;

        var hits = Physics.SphereCastAll(origin, weapon.meleeRadius, playerCamera.transform.forward, weapon.range, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

        foreach (var hit in hits)
        {
            var owner = hit.collider.GetComponentInParent<NetworkObject>();
            if (owner != null && owner == NetworkObject) continue;

            Vector3 point = hit.distance > 0f ? hit.point : Combat.ClosestPoint(hit.collider, origin);
            ApplyHit(hit.collider, point, 1.4f, normal: hit.normal);
            return;
        }
    }

    // Poskozeni podle vzdalenosti.
    float DamageFor(Collider collider, Vector3 point)
    {
        return weapon.DamageAt(Vector3.Distance(playerCamera.transform.position, point));
    }

    // Spolecny zasah pro hitscan i melee: damage, zvuk zasahu a maly vybuch v miste dopadu.
    // damageOverride >= 0: pevne poskozeni (odstrel s pribliseni), jinak podle zbrane a vzdalenosti.
    void ApplyHit(Collider collider, Vector3 point, float fxScale, float damageOverride = -1f, Vector3 normal = default, bool power = false, bool headshot = false)
    {
        impactPower = power;
        // Strelba na dalku je slabsi (jen zbrane s nastavenym poklesem poskozeni).
        float damage = damageOverride >= 0f ? damageOverride : DamageFor(collider, point);

        // Mimo ucinny dosah strela nic nezpusobi (jen dopad na povrchu, bez zvuku zasahu).
        if (damage <= 0f)
        {
            ShowImpact(collider, point, normal, fxScale);
            return;
        }

        Target target = collider.GetComponent<Target>();
        if (target != null)
        {
            target.TakeDamage(damage);
            if (Bot == null) HudUI.NotifyHit(false);
        }

        // Balvan (Honzova ulti) jde rozstrilet.
        var boulder = collider.GetComponentInParent<BoulderHitbox>();
        if (boulder != null && boulder.Owner != null && boulder.Owner.NetworkObject != NetworkObject)
        {
            RequestBoulderDamageServerRpc(boulder.Owner.NetworkObject, damage);
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Hit, transform.position, 0.8f);
        }

        // Glum (honi nositele prstenu): poskozeni ho zahani
        if (collider.GetComponentInParent<GollumHitbox>() != null)
        {
            RequestGollumDamageServerRpc(damage);
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Hit, transform.position, 0.8f);
            if (Bot == null) HudUI.NotifyHit(false);
        }

        // Nepratelska past na medvedy jde rozstrilet.
        var trap = collider.GetComponentInParent<TrapHitbox>();
        if (trap != null && trap.Owner != null && !trap.IsFriendly(gameObject))
        {
            RequestTrapDamageServerRpc(trap.Owner.NetworkObject, damage);
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Hit, transform.position, 0.8f);
            if (Bot == null) HudUI.NotifyHit(false);
        }

        NetworkObject hitNetworkObject = collider.GetComponentInParent<NetworkObject>();
        if (hitNetworkObject != null && hitNetworkObject != NetworkObject)
        {
            RequestDamageServerRpc(hitNetworkObject, damage, headshot);
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Hit, transform.position, 0.8f);
        }

        ShowImpact(collider, point, normal, fxScale);
    }

    bool impactPower;   // zasah posileneho vystrelu (cervena jiskra)

    // Posileny vystrel: k bezne rane hlubsi tresk navic, slysi ho i ostatni.
    void PlayPowerShot(Vector3 position)
    {
        var clip = ShotClip(false);
        ProceduralSfx.PlayForActor(this, clip != null ? clip : ProceduralSfx.Gunshot,
            position, 1f, WeaponDefinition.FireSoundRange * 1.5f);
        ProceduralSfx.PlayForActor(this, CollectedAudioBank.SmallExplosion(), position, 0.35f, 50f);
    }

    void ShowImpact(Collider collider, Vector3 point, Vector3 normal, float fxScale)
    {
        bool bullet = weapon.fireMode == FireMode.Hitscan && normal.sqrMagnitude > 0.5f;
        bool slash = weapon.IsMelee
            && (weapon.heldModel == HeldModel.Scythe || weapon.heldModel == HeldModel.Axe);
        bool hole = normal.sqrMagnitude > 0.5f && ((bullet && weapon.bulletHoles) || slash) && BulletHoleDecals.CanMark(collider);
        Fx.BulletImpact(point, impactPower ? weapon.powerShotColor : weapon.projectileColor, fxScale);
        var surfaceKind = AudioSurface.Of(collider, point);
        if (bullet || slash) PlaySurfaceImpact(weapon, point, surfaceKind, slash);
        if (hole) BulletHoleDecals.Place(collider, point, normal,
            slash ? SurfaceMarkKind.Slash : SurfaceMarkKind.Bullet, surfaceSlashAngle);
        ImpactFxServerRpc(point, normal, fxScale, bullet, hole, slash, surfaceSlashAngle, (byte)surfaceKind);
    }

    static void PlaySurfaceImpact(WeaponDefinition definition, Vector3 point, AudioSurfaceKind surface, bool slash)
    {
        var custom = definition != null ? definition.bulletImpactSound : null;
        AudioClip clip = custom;
        if (clip == null && slash && surface == AudioSurfaceKind.Body)
            clip = CollectedAudioBank.Pick("combat_melee_body") ?? CollectedAudioBank.Pick("pova_weapon.impact.body")
                ?? CollectedAudioBank.Pick("state_body_hit");
        if (clip == null && slash && surface != AudioSurfaceKind.Body)
            clip = CollectedAudioBank.Pick(CollectedAudioBank.WeaponCue(definition) + "_weapon.impact.surface");
        if (clip == null && surface == AudioSurfaceKind.Water)
            clip = CollectedAudioBank.Pick("combat_bullet_water") ?? CollectedAudioBank.Pick("world_splash");
        if (clip == null) clip = CollectedAudioBank.Pick(AudioSurface.Impact(surface, slash),
            slash ? ProceduralSfx.SurfaceSlash : ProceduralSfx.BulletImpact);
        float volume = definition != null ? definition.bulletImpactVolume : 0.5f;
        // Always spatial, including for the shooter: this sound comes from the hit, not the gun.
        ProceduralSfx.Play(clip, point, volume, 24f, spatial: true);
    }

    [ServerRpc]
    void ImpactFxServerRpc(Vector3 point, Vector3 normal, float fxScale, bool bullet, bool hole, bool slash, float angle, byte surfaceKind)
    {
        ImpactFxClientRpc(point, normal, fxScale, bullet, hole, slash, angle, surfaceKind);
    }

    [ClientRpc]
    void ImpactFxClientRpc(Vector3 point, Vector3 normal, float fxScale, bool bullet, bool hole, bool slash, float angle, byte surfaceKind)
    {
        if (IsOwner) return;

        var playerHero = GetComponent<PlayerHero>();
        Color tint = playerHero != null && playerHero.Hero != null && playerHero.Hero.weapon != null
            ? playerHero.Hero.weapon.projectileColor
            : Color.white;
        Fx.BulletImpact(point, tint, Mathf.Clamp(fxScale, 0.5f, 3f));
        if (bullet || slash)
            PlaySurfaceImpact(playerHero != null && playerHero.Hero != null ? playerHero.Hero.weapon : null, point,
                (AudioSurfaceKind)surfaceKind, slash);
        // Resolve only the surface at the transmitted point; never attach marks to a nearby player.
        if (hole && BulletHoleDecals.TryResolveSurface(point, normal, out var surface))
            BulletHoleDecals.Place(surface.collider, surface.point, surface.normal,
                slash ? SurfaceMarkKind.Slash : SurfaceMarkKind.Bullet, angle);
    }

    // Normal and empowered shots share the same recording/custom-sound priority.
    AudioClip ShotClip(bool scoped)
    {
        var clip = weapon != null ? weapon.ShotSound(scoped) : null;
        string heroCue = CollectedAudioBank.WeaponCue(weapon);
        string alias = heroCue == "kondulic" ? "sniper" : heroCue;
        bool chosenReplacement = CollectedAudioBank.Has("existing_gun_" + alias)
            || heroCue == "mosino" && CollectedAudioBank.Has("mosino_fire");
        if (chosenReplacement || clip == null || clip.name == "gun_viktor" || clip.name == "gun_anna" || clip.name == "gun_sindel"
            || clip.name == "gun_sniper_smg" || clip.name == "gun_sniper_scoped")
            clip = CollectedAudioBank.ForActor(this, CollectedAudioBank.WeaponCue(weapon)
                + (scoped ? "_fire_scoped" : "_fire"), clip);
        return clip;
    }

    // Zvuk vystrelu: vlastni nahravka zbrane (WeaponDefinition.fireSound), jinak generovany zastupny.
    void PlayShot(Vector3 position, bool scoped, float volume)
    {
        if (CollectedAudioBank.WeaponCue(weapon) == "david")
            ProceduralSfx.PlayForActor(this, CollectedAudioBank.Pick("david_impact.fire"), position, 0.4f, WeaponDefinition.FireSoundRange);
        var clip = ShotClip(scoped);
        if (clip != null)
        {
            if (CollectedAudioBank.WeaponCue(weapon) == "david" && CollectedAudioBank.Find(clip.name) == clip)
                volume *= 0.6f;
            ProceduralSfx.PlayForActor(this, clip, position, volume, WeaponDefinition.FireSoundRange);
        }
        else
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Gunshot, position, volume * 0.85f);
    }

    [ServerRpc]
    void ShotFxServerRpc(bool melee, bool scoped, bool power)
    {
        if (!melee) BotBrain.HearShot(transform.position, gameObject);   // boti v okoli strelbu slysi
        ShotFxClientRpc(melee, scoped, power);
    }

    [ClientRpc]
    void ShotFxClientRpc(bool melee, bool scoped, bool power)
    {
        if (IsOwner) return;
        StopBowDrawAudio();
        remoteDrawStart = -1f;   // (sip vyletel - tetiva povolena)
        held.Swing(power ? 2.4f : 1f, scoped);
        if (power)
        {
            PlayPowerShot(transform.position);
            held.FlashPower();
        }
        if (melee && weapon != null && weapon.IsCharged)
            ProceduralSfx.PlayForActor(this, ProceduralSfx.BowRelease, transform.position, 0.6f);
        else if (melee) PlayMeleeSwing(transform.position);
        else PlayShot(transform.position, scoped, 0.9f);
    }

    [ServerRpc]
    void KnockbackServerRpc(NetworkObjectReference targetRef, Vector3 impulse)
    {
        if (!targetRef.TryGet(out NetworkObject targetObject) || Combat.SameTeam(gameObject, targetObject.gameObject)) return;
        if ((targetObject.transform.position - transform.position).sqrMagnitude > 49f) return;
        var movement = targetObject.GetComponent<FirstPersonController>();
        if (movement != null) movement.ServerKnockback(Vector3.ClampMagnitude(impulse, 12f));
    }

    [ServerRpc]
    void RequestDamageServerRpc(NetworkObjectReference targetRef, float amount, bool headshot)
    {
        if (MatchManager.Instance != null && MatchManager.Instance.IsOver) return;
        if (!targetRef.TryGet(out NetworkObject targetObject)) return;

        Health targetHealth = targetObject.GetComponent<Health>();
        if (targetHealth == null) return;

        Combat.HeadshotHit = headshot && weapon != null && !weapon.IsMelee;
        Combat.DamagePlayer(gameObject, targetHealth, amount, weapon != null && weapon.IsMelee ? "weapon:melee" : "weapon:gun");
    }

    [ServerRpc]
    void RequestBoulderDamageServerRpc(NetworkObjectReference ownerRef, float amount)
    {
        if (!ownerRef.TryGet(out NetworkObject ownerObject)) return;

        var boulder = ownerObject.GetComponent<BoulderAbility>();
        if (boulder != null)
            boulder.ServerDamage(gameObject, amount);
    }

    [ServerRpc]
    void RequestGollumDamageServerRpc(float amount)
    {
        GollumHitbox.Damage(gameObject, Mathf.Clamp(amount, 0f, 300f));
    }

    [ServerRpc]
    void RequestTrapDamageServerRpc(NetworkObjectReference ownerRef, float amount)
    {
        if (!ownerRef.TryGet(out NetworkObject ownerObject)) return;

        var trap = ownerObject.GetComponent<TrapAbility>();
        if (trap != null)
            trap.ServerDamage(gameObject, amount);
    }

    static int projectileCounter;

    [ServerRpc]
    void FireProjectileServerRpc(Vector3 origin, Vector3 direction, float charge, bool rapidShot, bool onBeat)
    {
        var match = MatchManager.Instance;
        if (match != null && (match.IsOver || match.IsLobby)) return;

        var playerHero = GetComponent<PlayerHero>();
        var serverWeapon = playerHero != null && playerHero.Hero != null ? playerHero.Hero.weapon : weapon;
        if (serverWeapon == null || !serverWeapon.IsProjectile) return;
        if (direction.sqrMagnitude < 0.01f) return;

        direction.Normalize();
        int id = ++projectileCounter;
        int heroId = playerHero != null ? playerHero.heroId.Value : -1;
        // Luk: rychlost i poskozeni podle natazeni; sip z rychlopalby leti naplno a dava poskozeni schopnosti.
        float speed = serverWeapon.projectileSpeed;
        float damage = serverWeapon.damage;
        if (serverWeapon.IsCharged)
        {
            charge = Mathf.Clamp01(charge);
            var hero = playerHero != null ? playerHero.Hero : null;
            bool rapidOk = rapidShot && hero != null && hero.rmbAbilityKind == AbilityKind.RapidFire && hero.rmbAbility != null;

            speed = rapidOk ? serverWeapon.projectileSpeed : Mathf.Lerp(serverWeapon.minChargeSpeed, serverWeapon.projectileSpeed, charge);
            damage = rapidOk ? hero.rmbAbility.power : Mathf.Lerp(serverWeapon.minChargeDamage, serverWeapon.damage, charge);
        }

        if (onBeat)
        {
            var bard = GetComponent<BardAbility>();
            if (bard != null && bard.isActiveAndEnabled)
            {
                damage *= BardAbility.BeatDamageScale;
                bard.ServerBeatShot();
            }
        }

        Vector3 velocity = direction * speed;

        ProjectileSim.Spawn(this, serverWeapon, heroId, id, origin, velocity, damage);
        SpawnProjectileVisualClientRpc(id, origin, velocity, heroId);
    }

    [ClientRpc]
    void SpawnProjectileVisualClientRpc(int id, Vector3 origin, Vector3 velocity, int heroId)
    {
        var projectileWeapon = WeaponOfHero(heroId);
        if (projectileWeapon == null) return;

        // Strelec vidi svuj sip vyletet od luku (vpravo dole), ne primo ze stredu obrazovky.
        Vector3 offset = Vector3.zero;
        if (IsOwner && Bot == null && projectileWeapon.IsCharged && playerCamera != null && (fpc == null || !fpc.ThirdPerson))
            offset = playerCamera.transform.right * 0.28f - playerCamera.transform.up * 0.22f;

        ProjectileVisual.Spawn(id, origin, velocity, projectileWeapon, offset);
    }

    // Vola serverova simulace projektilu, kdyz projektil skoncil (zasah / vybuch / vyprsel dostrel).
    public void NotifyProjectileEnd(int id, Vector3 position, int kind, int heroId,
        Vector3 normal = default, Vector3 direction = default, bool embedArrow = false)
    {
        if (!IsServer) return;
        ProjectileEndClientRpc(id, position, kind, heroId, normal, direction, embedArrow);
    }

    [ClientRpc]
    void ProjectileEndClientRpc(int id, Vector3 position, int kind, int heroId, Vector3 normal, Vector3 direction, bool embedArrow)
    {
        ProjectileVisual.End(id, position, kind, WeaponOfHero(heroId), normal, direction, embedArrow);
    }

    WeaponDefinition WeaponOfHero(int heroId)
    {
        var hero = HeroRegistry.Get(heroId);
        return hero != null && hero.weapon != null ? hero.weapon : weapon;
    }

    // Prebiti trva weapon.reloadTime; naboje pribydou az na konci.
    void Reload()
    {
        if (!weapon.HasAmmo || reloading || currentAmmo == MaxAmmo) return;

        float duration = Mathf.Max(0.05f, weapon.reloadTime);
        reloading = true;
        reloadEndTime = Time.time + duration;

        PlayReloadAudio(duration);
        held.PlayReload(duration);
        ReloadFxServerRpc(duration);
    }

    [ServerRpc]
    void ReloadFxServerRpc(float duration)
    {
        ReloadFxClientRpc(duration);
    }

    [ClientRpc]
    void ReloadFxClientRpc(float duration)
    {
        if (IsOwner) return;

        held.PlayReload(Mathf.Clamp(duration, 0.05f, 10f));
        PlayReloadAudio(Mathf.Clamp(duration, 0.05f, 10f));
    }
}

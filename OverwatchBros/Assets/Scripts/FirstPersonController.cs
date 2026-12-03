using UnityEngine;
using UnityEngine.InputSystem;
using Unity.Netcode;

[RequireComponent(typeof(CharacterController))]
public class FirstPersonController : NetworkBehaviour
{
    public Camera playerCamera;

    // Bot (BotBrain) misto klavesnice a mysi - jen na hostu.
    public BotBrain Bot { get; set; }

    public float walkSpeed = 5f;
    public float runSpeed = 9.5f;
    public float jumpHeight = 1.2f;
    public float gravity = -9.81f;
    [Tooltip("Stronger gravity for regular jumps and falls; jump height stays the same.")]
    [Min(1f)] public float movementGravityScale = 2.5f;
    [Tooltip("Extra gravity after the apex of a regular jump.")]
    [Min(1f)] public float fallingGravityScale = 1.2f;
    [Tooltip("Stronger gravity and launch speed on the way up after a knock-up. Reaches roughly the same height sooner; does not change falling gravity or hover ascent.")]
    [Min(1f)] public float abilityRisingGravityScale = 1.5f;
    [Tooltip("Extra gravity while falling after a mine launch or other knock-up; ascent stays the same. Active hover keeps its slow fall.")]
    [Min(1f)] public float abilityFallingGravityScale = 1.8f;
    public float mouseSensitivity = 2f;
    [Tooltip("Horizontal acceleration time scale; lower values accelerate faster. Friction also applies during counter-strafing.")]
    [Min(.01f)] public float directionChangeSeconds = .12f;
    Vector3 movementVelocity;
    readonly MouseLookInput lookInput = new MouseLookInput();
    float nextLookDiagnostic;
    public float standHeight = 2f;
    public float crouchHeight = 1f;
    // Vyska oci nad chodidly (model postavy meri ~1.8 m).
    public float eyeHeight = 1.62f;
    public float crouchEyeHeight = 1.0f;
    public float footstepDistance = 2.2f;

    CharacterController controller;
    WeaponShooting shooting;
    Health health;
    PlayerHero hero;
    float verticalVelocity;
    bool abilityFlight;
    float abilityRiseScale = 1f;
    float JumpGravity => gravity * Mathf.Max(1f, movementGravityScale);
    float cameraPitch;

    // Zpetny raz (Sindeluv posileny vystrel): kamera poskoci nahoru o dany pocet stupnu.
    public void AddRecoil(float degrees) => cameraPitch = Mathf.Clamp(cameraPitch - degrees, -80f, 80f);
    float stepAccumulator;
    float gaitSpeed;
    bool audioWasGrounded = true, audioInWater, audioInitialized;
    float audioAirTime, audioFallSpeed, ladderAudioDistance, wallAudioReady;
    float baseEyeHeight;
    float headBobOffset;
    bool crouching;

    public CharacterController Controller => controller;
    public bool AbilityActive { get; set; }

    // Schopnost, u ktere se dá normalne ovladat pohyb (Modry plamen): kamera ve 3. osobe, zrychleni, Shift neni sprint.
    public bool RushActive { get; set; }

    // Kamera ve 3. osobe jen na ukazku animace schopnosti (Maxova otocka): pohyb i rozhlizeni zustavaji normalni.
    public bool ThirdPersonView { get; set; }

    // Blok (zkrizene sekery): pomalejsi pohyb, nejde utocit.
    public bool BlockActive { get; set; }
    public float SpeedMultiplier { get; set; } = 1f;
    // Rychlost hrdiny (HeroDefinition.moveSpeed, napr. Pova rychlejsi nez strelci).
    public float HeroSpeedScale { get; set; } = 1f;
    // Zpomaleni pri pribliseni (sniper) a docasne zpomaleni od schopnosti (odkopnuti).
    public float ScopeSpeedScale { get; set; } = 1f;
    // Zpomaleni od vlastni schopnosti (napr. Maxova otocka kosou).
    public float AbilitySpeedScale { get; set; } = 1f;
    float slowUntil;
    float slowFactor = 1f;
    float SlowScale => Time.time < slowUntil ? slowFactor : 1f;

    // Docasne zrychleni (balicek "Pivo" na mape).
    float boostUntil;
    float boostFactor = 1f;
    float BoostScale => Time.time < boostUntil ? boostFactor : 1f;

    // V tunelu (jediny prostor pod zemi: podlaha 4 m pod terenem) se bezi dvojnasobnou rychlosti - rychla bocni cesta.
    public const float TunnelSpeed = 2f;
    const float TunnelDepth = -1.5f;
    public bool InTunnel => controller != null && controller.bounds.min.y < TunnelDepth;
    float TunnelScale => InTunnel ? TunnelSpeed : 1f;

    bool waterRide;   // hrac sjel z toboganu do vody (WaterCurrent)
    float waterArmedUntil;   // hrac byl na plosine toboganu (start jizdy)

    // Mireni dalekohledem (prave tlacitko, ScopeZoom) - ostatni vidi postavu s namirenou zbrani. Zapisuje vlastnik.
    public NetworkVariable<bool> scoped = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Vytahovani na hranu (Mirek) - ostatni vidi animaci splhani (CharacterVisual). Zapisuje vlastnik.
    public NetworkVariable<bool> climbing = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Drep - ostatni vidi postavu v drepu (CharacterVisual: chuze v drepu). Zapisuje vlastnik.
    public NetworkVariable<bool> crouched = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Jede z toboganu po vode - vidi vsichni (splouchani, WaterSplashFx). Zapisuje vlastnik.
    public NetworkVariable<bool> waterSurfing = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Jizda z toboganu (od skluzu az do konce vody) - podle toho hraje hudba jizdy (WaterSplashFx). Zapisuje vlastnik.
    public NetworkVariable<bool> waterRiding = new NetworkVariable<bool>(false,
        NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    // Imunita vuci omraceni, uspani, haku... (drive Sindel behem Ezechiele; ted ji nema nikdo - omraceni ultimatku prerusi).
    public bool Unstoppable => false;

    public void ServerSpeedBoost(float seconds, float factor)
    {
        if (IsServer)
            SpeedBoostClientRpc(seconds, factor);
    }

    [ClientRpc]
    void SpeedBoostClientRpc(float seconds, float factor)
    {
        if (!IsOwner) return;
        boostUntil = Time.time + seconds;
        boostFactor = Mathf.Clamp(factor, 1f, 2f);
    }

    // Vlastnik sam sobe (Maxuv Stinovy krok / napraah rezu).
    public void OwnerSpeedBoost(float seconds, float factor)
    {
        if (!IsOwner) return;
        boostUntil = Time.time + seconds;
        boostFactor = Mathf.Clamp(factor, 1f, 2f);
    }

    public void OwnerHold(float seconds)
    {
        if (!IsOwner) return;
        rootedUntil = Mathf.Max(rootedUntil, Time.time + seconds);
    }

    // Omezeni od nepratel nepusobi: nezastavitelny (ultimatky), nebo na vlastnim spawnu.
    bool CcImmune => Unstoppable || Combat.SpawnProtected(gameObject)
        || (MatchManager.Instance != null && MatchManager.Instance.CaptureCombatPaused);

    public void ServerSlow(float seconds, float factor)
    {
        if (IsServer && !CcImmune)
            SlowClientRpc(seconds, factor);
    }

    [ClientRpc]
    void SlowClientRpc(float seconds, float factor)
    {
        if (!IsOwner) return;
        slowUntil = Time.time + seconds;
        slowFactor = Mathf.Clamp(factor, 0.1f, 1f);
    }

    public bool Grappling => pulling && grappleAutoMantle;
    Vector3 grappleVelocity;
    int grappleStartFrame;

    public void OwnerGrapplePull(Vector3 destination, float speed, Vector3 anchor, Vector3 normal)
    {
        if (!IsOwner || IsDead) return;
        pulling = true;
        mantling = false;
        grappleAutoMantle = true;
        grappleAnchor = anchor;
        grappleInward = Vector3.ProjectOnPlane(-normal, Vector3.up).normalized;
        if (Mathf.Abs(normal.y) > 0.3f || grappleInward.sqrMagnitude < 0.01f)
            grappleInward = Vector3.ProjectOnPlane(anchor - transform.position, Vector3.up).normalized;
        pullTarget = destination;
        pullSpeed = speed;
        pullTimeLeft = GrappleAbility.PullTimeout(Vector3.Distance(transform.position, destination), speed);
        grappleStartFrame = Time.frameCount;
        grappleVelocity = movementVelocity + externalVelocity + Vector3.up * verticalVelocity;
        if (controller.isGrounded && Bot == null && Keyboard.current != null && Keyboard.current.spaceKey.wasPressedThisFrame)
            grappleVelocity.y = Mathf.Sqrt(jumpHeight * -2f * JumpGravity);
        externalVelocity = Vector3.zero;
    }

    bool TickGrapple()
    {
        if (ShootBlocked || Rooted)
        {
            pulling = grappleAutoMantle = false;
            verticalVelocity = 0f;
            return false;
        }

        bool release = Time.frameCount != grappleStartFrame && Bot == null && Keyboard.current != null
            && Keyboard.current.spaceKey.wasPressedThisFrame;
        float dt = Time.deltaTime;
        Vector3 toAnchor = pullTarget - transform.position;
        pullTimeLeft -= dt;
        if (!release && TryStartGrappleMantle()) return false;
        if (release || pullTimeLeft <= 0f || toAnchor.magnitude <= Mathf.Max(0.55f, grappleVelocity.magnitude * dt))
        {
            pulling = grappleAutoMantle = false;
            movementVelocity = Vector3.ProjectOnPlane(grappleVelocity, Vector3.up);
            verticalVelocity = grappleVelocity.y;
            abilityFlight = false;
            return true;
        }

        // Radial acceleration bends the existing jump/strafe velocity towards the anchor.
        Vector3 acceleration = toAnchor.normalized * (pullSpeed * 2.8f) + Vector3.up * gravity;
        Vector2 input = MoveInput();
        Vector3 wish = Vector3.ClampMagnitude(transform.right * input.x + transform.forward * input.y, 1f);
        acceleration += wish * 26f;
        Vector3 next = Vector3.ClampMagnitude(grappleVelocity + acceleration * dt, pullSpeed);
        Vector3 before = transform.position;
        var flags = controller.Move((grappleVelocity + next) * (0.5f * dt));
        grappleVelocity = flags == CollisionFlags.None || dt <= 0f ? next : (transform.position - before) / dt;
        return true;
    }

    public bool GrappleAirControl { get; set; }
    public bool ShiftReserved { get; set; }

    // Pasivni schopnosti hrdiny (nastavuje PlayerHero).
    public bool DoubleJump { get; set; }
    public bool LedgeClimb { get; set; }
    internal bool IsLedgeClimbing => mantling && grappleMantlePath == null;
    public bool WallRide { get; set; }   // Bard: jizda po zdech (jako Lucio)
    bool airJumpUsed;
    bool mantling;
    Vector3 mantleTarget;
    float mantleTimeLeft;
    Vector3[] grappleMantlePath;
    int grappleMantleWaypoint;
    public bool ThirdPerson => AbilityActive || RushActive || ThirdPersonView;
    public bool IsDead => health != null && health.currentHealth.Value <= 0f;
    public bool MatchOver => MatchManager.Instance != null && MatchManager.Instance.IsOver;
    public bool InLobby => MatchManager.Instance != null && MatchManager.Instance.IsLobby;
    // Hrac se pripojil do rozehraneho zapasu a jeste si vybira tym / hrdinu.
    public bool Joining => hero != null && hero.IsJoining;
    public bool CannotAct => IsDead || MatchOver || InLobby || Joining || Stunned
        || (MatchManager.Instance != null && MatchManager.Instance.CaptureCombatPaused);
    public bool InputBlocked => ShootBlocked || Silenced || riding;
    // Strelba (a pribliseni): jako InputBlocked, ale vystraseny hrac strilet muze.
    bool ChatInputBlocked => IsOwner && Bot == null && TextChatUI.BlocksGameplayInput;
    public bool ShootBlocked => CannotAct || AbilityActive || UltCasting || ChatInputBlocked;

    // Vystraseni (Sindeluv "Say what again?!"): chvili nejde pouzivat schopnosti. Hlida vlastnik.
    float silencedUntil;
    public bool Silenced => Time.time < silencedUntil;

    public void ServerSilence(float seconds)
    {
        if (IsServer && !CcImmune)
            SilenceClientRpc(seconds);
    }

    [ClientRpc]
    void SilenceClientRpc(float seconds)
    {
        FearMarker.Show(transform, seconds);
        if (!IsOwner || IsDead) return;
        silencedUntil = Time.time + seconds;
        if (Bot == null) HudUI.NotifyTint(new Color(0.55f, 0.1f, 0.65f, 0.35f), seconds);
    }

    // Kapsle vysoka jako v drepu (Mosinuv tanec): vola se u vsech hracu (ClientRpc), aby byl zasahovy objem
    // stejny u kazdeho strelce. Vlastnikovi ji behem schopnosti (AbilityActive) pohyb neprepise.
    public void SetCrouchedHitbox(bool on)
    {
        if (controller == null) return;
        float height = on ? crouchHeight : standHeight;
        controller.height = height;
        controller.center = new Vector3(0f, height * 0.5f, 0f);
    }

    // Priprava ultimatky (viz UltWindup): hrac chodi, ale nestrili a nepouziva schopnosti; UltWindup = postup 0-1.
    public bool UltCasting { get; set; }
    public float UltWindup { get; set; }

    // Odhozeni vybuchem (naloz, balvan) a znehybneni (past). Server je posila vlastnikovi hrace.
    Vector3 externalVelocity;
    float rootedUntil;
    bool wasOnLadder;

    // Je nad prikrcenym hracem misto na postaveni? (kapsle od vysky drepu po plnou vysku, bez vlastnich kolizi)
    static readonly Collider[] standOverlap = new Collider[8];
    bool CanStandUp()
    {
        float r = controller.radius * 0.9f;
        Vector3 bottom = transform.position + Vector3.up * Mathf.Max(r, crouchHeight - r);
        Vector3 top = transform.position + Vector3.up * (standHeight - r);
        int n = Physics.OverlapCapsuleNonAlloc(bottom, top, r, standOverlap, ~0, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++)
        {
            var c = standOverlap[i];
            if (c == null || c == controller || c.transform.IsChildOf(transform)) continue;
            return false;
        }
        return true;
    }
    public bool Rooted => Time.time < rootedUntil;

    public void AddImpulse(Vector3 impulse)
    {
        // Vic vybuchu naraz se scita, ale jen po strop (dve naloze = vyssi skok, ne let do nebe).
        externalVelocity = Vector3.ClampMagnitude(externalVelocity + new Vector3(impulse.x, 0f, impulse.z), 20f);
        if (impulse.y > 0f)
        {
            // Add stacked impulses in the original speed units, then scale speed and
            // ascent gravity together to keep the launch height while reaching it sooner.
            float previousSpeedScale = abilityFlight ? Mathf.Sqrt(abilityRiseScale) : 1f;
            float launchSpeed = Mathf.Max(verticalVelocity, 0f) / previousSpeedScale;
            abilityRiseScale = Mathf.Max(1f, abilityRisingGravityScale);
            abilityFlight = true;
            verticalVelocity = Mathf.Min(launchSpeed + impulse.y, 13f) * Mathf.Sqrt(abilityRiseScale);
        }
    }

    // Prudky pad dolu (Mosinova ultimatka: dlouho ve vzduchu - musi dopadnout). Vola vlastnik.
    public void ForceFall(float speed)
    {
        abilityFlight = false;
        verticalVelocity = Mathf.Min(verticalVelocity, -Mathf.Abs(speed));
    }

    // Vyskok se vznasenim (Sindeluv Shift): hned nahoru, po vrcholu pomaly pad, dokud nevyprsi 'seconds'.
    float hoverUntil;

    public void OwnerHover(float upSpeed, float seconds)
    {
        if (!IsOwner || IsDead) return;
        verticalVelocity = Mathf.Max(verticalVelocity, upSpeed);
        abilityFlight = true;
        abilityRiseScale = 1f;
        hoverUntil = Time.time + seconds;
    }

    // Behem vznaseni se ve vzduchu da pohybovat rychleji (jinak by visel skoro na miste).
    public const float HoverAirSpeed = 1.6f;
    float HoverScale => Time.time < hoverUntil && !controller.isGrounded ? HoverAirSpeed : 1f;

    // enemy = false: vlastni nalozka / spoluhrac (na spawnu se odhazuje dal - napr. skok naloží).
    public void ServerKnockback(Vector3 impulse, bool enemy = true)
    {
        if (IsServer && !Unstoppable && !(enemy && Combat.SpawnProtected(gameObject)))
            KnockbackClientRpc(impulse);
    }

    [ClientRpc]
    void KnockbackClientRpc(Vector3 impulse)
    {
        if (!IsOwner || IsDead || AbilityActive) return;
        AddImpulse(impulse);
    }

    public void ServerRoot(float seconds)
    {
        if (!IsServer || CcImmune) return;

        RootClientRpc(seconds);

        // Hlaska "chytili me" (i pro budouci zpomaleni staci zavolat hero.Say(VoiceKind.Snare)).
        if (hero != null)
            hero.Say(VoiceKind.Snare);
    }

    // Podrzeni na miste bez hlasky (utocnici behem pripravy v rezimu utok a obrana). Rozhlizet se a strilet jde.
    public void ServerHold(float seconds)
    {
        if (IsServer)
            RootClientRpc(seconds);
    }

    [ClientRpc]
    void RootClientRpc(float seconds)
    {
        if (!IsOwner) return;

        rootedUntil = Time.time + seconds;
        externalVelocity = Vector3.zero;
    }

    // Nasobek citlivosti mysi (pribliseni dalekohledem ji snizi, aby se dalo presne mirit).
    public float LookScale { get; set; } = 1f;

    // Uspani (Davidova sipka): jako omraceni bez oslepeni; zasah ho neprobudi (predcasne konci jen Sindelovou ocistou - ServerWake).
    float serverSleepUntil;
    public bool ServerSleeping => IsServer && Time.time < serverSleepUntil;

    public void ServerSleep(float seconds, GameObject attacker)
    {
        if (!IsServer || CcImmune) return;
        PotgRecorder.ServerNoteCrowdControl(attacker, gameObject);   // (pred prerusenim ultimatky)

        serverSleepUntil = Time.time + seconds;
        var attackerObject = attacker != null ? attacker.GetComponent<NetworkObject>() : null;
        SleepClientRpc(seconds, attackerObject != null ? attackerObject.OwnerClientId : ulong.MaxValue);
        if (hero != null)
            hero.Say(VoiceKind.Snare);
    }

    public void ServerWake()
    {
        if (!ServerSleeping) return;

        serverSleepUntil = 0f;
        WakeClientRpc();
    }

    [ClientRpc]
    void SleepClientRpc(float seconds, ulong attackerClientId)
    {
        SleepMarker.Show(transform, seconds);
        var sleepVisual = GetComponent<CharacterVisual>();
        if (sleepVisual != null) sleepVisual.SleepUntil = Time.time + seconds;
        if (NetworkManager.LocalClientId == attackerClientId && Camera.main != null)
            ProceduralSfx.Play(ProceduralSfx.StunConfirm, Camera.main.transform.position, 0.9f, 30f, spatial: false);

        if (!IsOwner || IsDead) return;

        stunnedUntil = Time.time + seconds;
        StunTotal = seconds;
        StunIsSleep = true;
        externalVelocity = Vector3.zero;
        if (Bot == null) HudUI.NotifySleep(seconds);
    }

    [ClientRpc]
    void WakeClientRpc()
    {
        SleepMarker.Hide(transform);
        var sleepVisual = GetComponent<CharacterVisual>();
        if (sleepVisual != null) sleepVisual.SleepUntil = 0f;
        if (!IsOwner) return;

        stunnedUntil = 0f;
        if (Bot == null) HudUI.EndOverlay();
    }

    // Omraceni (oslepujici granat): hrac se chvili nemuze hybat, utocit ani pouzivat schopnosti; rozbehle schopnosti se prerusi.
    float stunnedUntil;
    public bool Stunned => Time.time < stunnedUntil;
    // pro HUD (jen u vlastnika): kolik omraceni zbyva, jak dlouhe bylo a jestli jde o uspani
    public float StunRemaining => Mathf.Max(0f, stunnedUntil - Time.time);
    public float StunTotal { get; private set; } = 1f;
    public bool StunIsSleep { get; private set; }

    // blind = oslepujici granat (bila obrazovka a piskani); hak omracuje bez oslepeni.
    public void ServerStun(float seconds, GameObject attacker = null, bool blind = true)
    {
        if (!IsServer || CcImmune) return;
        PotgRecorder.ServerNoteCrowdControl(attacker, gameObject);   // (pred prerusenim ultimatky)

        var attackerObject = attacker != null ? attacker.GetComponent<NetworkObject>() : null;
        StunClientRpc(seconds, attackerObject != null ? attackerObject.OwnerClientId : ulong.MaxValue, blind);
        if (hero != null)
            hero.Say(VoiceKind.Snare);
    }

    [ClientRpc]
    void StunClientRpc(float seconds, ulong attackerClientId, bool blind)
    {
        // Hvezdicky kolem hlavy vidi vsichni (jako "Zzz" u uspani).
        if (!IsDead) StunMarker.Show(transform, seconds);

        // Zvuk omraceni slysi vsichni v okoli; ten, kdo trefil, dostane navic potvrzeni (i kdyz je daleko).
        if (blind)
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Stun, transform.position + Vector3.up * 1.5f, 1f);
        if (NetworkManager.LocalClientId == attackerClientId && Camera.main != null)
            ProceduralSfx.Play(ProceduralSfx.StunConfirm, Camera.main.transform.position, 0.9f, 30f, spatial: false);

        if (!IsOwner || IsDead) return;

        stunnedUntil = Time.time + seconds;
        StunTotal = seconds;
        StunIsSleep = false;
        externalVelocity = Vector3.zero;
        if (blind && Bot == null)
            HudUI.NotifyFlash(seconds);
    }

    // Pritazeni hakem: hrace to plynule dotahne na dane misto (zdi ho zastavi).
    bool pulling;
    Vector3 pullTarget;
    float pullSpeed;
    float pullTimeLeft;
    bool grappleAutoMantle;
    Vector3 grappleAnchor;
    Vector3 grappleInward;

    public void ServerPull(Vector3 destination, float seconds)
    {
        if (IsServer && !CcImmune)
            PullClientRpc(destination, seconds);
    }

    [ClientRpc]
    void PullClientRpc(Vector3 destination, float seconds)
    {
        if (!IsOwner || IsDead) return;

        pulling = true;
        grappleAutoMantle = false;
        mantling = false;
        pullTarget = destination;
        pullTimeLeft = Mathf.Max(0.05f, seconds) + 0.15f;
        pullSpeed = Vector3.Distance(transform.position, destination) / Mathf.Max(0.05f, seconds);
        externalVelocity = Vector3.zero;
        verticalVelocity = 0f;
    }

    // Vraci true, dokud pritahovani bezi (bezny pohyb se v tu chvili neprovadi).
    bool TickPull()
    {
        if (!pulling) return false;

        if (grappleAutoMantle) return TickGrapple();

        pullTimeLeft -= Time.deltaTime;
        Vector3 toTarget = pullTarget - transform.position;
        float step = pullSpeed * Time.deltaTime;

        if (IsDead || pullTimeLeft <= 0f || toTarget.magnitude <= Mathf.Max(0.25f, step))
        {
            pulling = false;
            grappleAutoMantle = false;
            verticalVelocity = 0f;
            return false;
        }

        controller.Move(toTarget.normalized * step);
        return true;
    }

    // Ocista (Sindeluv Shift): pryc omraceni, past, zpomaleni, umlceni, pritahovani; konec prekryvu obrazovky.
    public void OwnerCleanse()
    {
        if (!IsOwner) return;
        stunnedUntil = 0f;
        rootedUntil = 0f;
        slowUntil = 0f;
        silencedUntil = 0f;
        pulling = false;
        externalVelocity = Vector3.zero;
        if (Bot == null) HudUI.EndOverlay();
    }

    public void ClearForces()
    {
        movementVelocity = Vector3.zero;
        abilityFlight = false;
        pulling = false;
        grappleAutoMantle = false;
        mantling = false;
        externalVelocity = Vector3.zero;
        rootedUntil = 0f;
        stunnedUntil = 0f;
    }

    public void ResetVertical()
    {
        abilityFlight = false;
        verticalVelocity = 0f;
    }

    // ---------------- pojistka proti propadnuti podlahou ----------------
    // Postava (vlastnik, i bot na serveru), ktera projde pevnou podlahou, na ktere prave stala (zaseknuti v kolizi,
    // teleport kousek do podlahy...), se vrati na posledni misto, kde pevne stala. Pozna se to tak, ze je kousek pod
    // tou podlahou a paprsek nahoru narazi na jeji spodek - legalne (seskokem z kraje) se tam kapsle nevejde.
    // Pohyblive veci (Rigidbody - sklopna podlaha, NetworkObject - rolba, traktor) se nepocitaji.
    Vector3 safeFeet;
    Collider safeGround;
    float nextSafeProbe;

    public void ForgetSafeGround() => safeGround = null;

    static bool StaticGround(Collider collider) =>
        collider != null && !(collider is CharacterController) && collider.attachedRigidbody == null
        && collider.GetComponentInParent<NetworkObject>() == null;

    void FallRescueTick(bool grounded)
    {
        Vector3 feet = transform.position;
        if (grounded)
        {
            if (Time.time < nextSafeProbe) return;
            nextSafeProbe = Time.time + 0.1f;
            if (Physics.Raycast(feet + Vector3.up * 0.3f, Vector3.down, out var below, 0.7f, ~0, QueryTriggerInteraction.Ignore)
                && below.normal.y > 0.7f && StaticGround(below.collider))
            {
                safeFeet = feet;
                safeGround = below.collider;
            }
            return;
        }

        if (safeGround == null || verticalVelocity > -0.5f) return;
        if (!safeGround.enabled || !safeGround.gameObject.activeInHierarchy) { safeGround = null; return; }
        float drop = safeFeet.y - feet.y;
        if (drop < 0.25f) return;
        Vector3 flat = feet - safeFeet;
        flat.y = 0f;
        if (drop > 1.0f || flat.sqrMagnitude > 0.8f * 0.8f) { safeGround = null; return; }   // normalni pad / seskok

        foreach (var hit in Physics.RaycastAll(feet + Vector3.up * 0.05f, Vector3.up, 1.2f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider != safeGround) continue;
            Debug.LogWarning($"[Pojistka] {name} propadl podlahou '{safeGround.name}' - vracim ho zpet nahoru.", safeGround);
            controller.enabled = false;
            transform.position = safeFeet + Vector3.up * 0.05f;
            controller.enabled = true;
            verticalVelocity = 0f;
            abilityFlight = false;
            return;
        }
    }

    void Awake()
    {
        baseEyeHeight = eyeHeight;
        controller = GetComponent<CharacterController>();
        health = GetComponent<Health>();
        hero = GetComponent<PlayerHero>();
    }

    public override void OnNetworkSpawn()
    {
        if (GetComponent<WaterSplashFx>() == null)
            gameObject.AddComponent<WaterSplashFx>();
        if (IsOwner && Bot == null && GetComponent<JokerTvBuff>() == null)
            gameObject.AddComponent<JokerTvBuff>();

        // cizi hrac i bot (na hostu) - kamera se nepouziva (jen jako "oci" bota)
        if (!IsOwner || Bot != null)
        {
            playerCamera.transform.localPosition = new Vector3(0f, eyeHeight, 0f);
            playerCamera.gameObject.SetActive(false);
            return;
        }

        Cursor.lockState = CursorLockMode.Locked;
        playerCamera.transform.localPosition = new Vector3(0f, eyeHeight, 0f);
        // ruce a zbran jsou tesne u kamery - pri 0,3 m by je kamera pri chuzi orezavala (kousky paze mizi a objevuji se)
        playerCamera.nearClipPlane = 0.03f;
    }

    // Vsechny postavy na tomto pocitaci - kvuli kolizim mrtvych tel.
    static readonly System.Collections.Generic.List<FirstPersonController> allControllers = new System.Collections.Generic.List<FirstPersonController>();
    bool corpseState;
    bool corpseInit;

    public static System.Collections.Generic.IReadOnlyList<FirstPersonController> All => allControllers;

    void OnEnable() { if (!allControllers.Contains(this)) allControllers.Add(this); corpseInit = false; }
    void OnDisable() => allControllers.Remove(this);

    // Mrtve telo nema zadnou kolizi (kapsle postavy je jediny jeji collider): projde jim hrac, strely i projektily
    // (driv je telo "chytalo" a nedalo se pres nej strilet). Po oziveni se kapsle zase zapne.
    void UpdateCorpseCollisions()
    {
        if (controller == null) return;
        bool dead = IsSpawned && IsDead;
        if (dead)
        {
            if (controller.enabled) controller.enabled = false;   // (i kdyz ji neco mezitim zapnulo - teleport...)
            corpseState = true;
            corpseInit = true;
            return;
        }
        if (corpseInit && !corpseState) return;
        corpseInit = true;
        corpseState = false;
        if (!riding && !controller.enabled) controller.enabled = true;
    }

    // Mrtvy (jen vlastnik): telo bez kolize spadne na zem - padani podle paprsku dolu.
    void CorpseFall()
    {
        float dt = Time.deltaTime;
        verticalVelocity = Mathf.Max(verticalVelocity + gravity * 2f * dt, -40f);
        if (verticalVelocity > 0f) verticalVelocity = 0f;
        float drop = -verticalVelocity * dt;
        Vector3 feet = transform.position + Vector3.up * (controller.center.y - controller.height * 0.5f);
        Vector3 from = feet + Vector3.up * 0.4f;
        float best = float.MaxValue;
        foreach (var hit in Physics.RaycastAll(from, Vector3.down, 0.4f + drop + 0.02f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider is CharacterController || hit.collider.transform.IsChildOf(transform)) continue;
            best = Mathf.Min(best, hit.distance);
        }
        if (best < float.MaxValue)
        {
            transform.position += Vector3.down * (best - 0.4f);   // (i kousek nahoru, kdyz zapadl)
            verticalVelocity = 0f;
        }
        else
            transform.position += Vector3.down * drop;
    }

    void Update()
    {
        using var perfScope = PerfMarkers.PlayerMovement.Auto();
        // mrtve telo nebrani zivym v ceste (kolize mezi kapslemi se vypne, dokud je jeden z dvojice mrtvy)
        UpdateCorpseCollisions();

        if (!IsOwner) return;
        // vytahovani na hranu (ne hak Kondulice) - vidi ostatni
        bool climbNow = IsLedgeClimbing;
        if (IsSpawned && climbing.Value != climbNow) climbing.Value = climbNow;

        if (MatchManager.Instance != null && MatchManager.Instance.CaptureCombatPaused)
        {
            movementVelocity = Vector3.zero;
            externalVelocity = Vector3.zero;
            verticalVelocity = 0f;
            gaitSpeed = 0f;
            lookInput.Reset(Time.frameCount);
            return;
        }

        gaitSpeed = 0f;
        crouching = false;

        if (Bot != null)
        {
            // bot: natoceni a pohled urcuje mozek
            transform.rotation = Quaternion.Euler(0f, Bot.Yaw, 0f);
            cameraPitch = Bot.Pitch;
            playerCamera.transform.localEulerAngles = new Vector3(cameraPitch, 0f, 0f);
            HandleMovement();
            UpdateEyePosition();
            return;
        }

        if (Keyboard.current.escapeKey.wasPressedThisFrame && !SettingsMenuUI.EscapeHandledThisFrame && !TextChatUI.BlocksGameplayInput)
            Cursor.lockState = CursorLockMode.None;

        UpdateDriving();
        HandleLook();
        HandleMovement();
        if (driving)
            ThirdPersonCamera.PlaceOrbit(transform, NetworkObject, playerCamera, new Vector3(0f, 2.4f, 0f), 8f, 2.5f);
        UpdateEyePosition();
    }

    // ---------------- rizeni traktoru (Honzuv karburator, viz Tractor) ----------------

    bool driving;
    bool riding;   // spolujezdec na vleku: jede s traktorem, rozhlizi se a strili, schopnosti ne
    float driveSpeed;

    public bool DrivingTractor => driving;
    public bool RidingTractor => riding;

    void UpdateDriving()
    {
        var match = MatchManager.Instance;
        bool nowRiding = match != null && match.IsSpawned && IsSpawned && match.IsRiding(NetworkObjectId);
        if (nowRiding != riding)
        {
            riding = nowRiding;
            verticalVelocity = 0f;
            externalVelocity = Vector3.zero;
            var trailer = Tractor.Instance;
            if (riding)
                controller.enabled = false;   // poloha podle vleku (HandleMovement)
            // (seskoceni vedle vleku jen kdyz na nem opravdu stal - ne po oziveni na zacatku kola)
            else if (trailer != null && !IsDead && Vector3.Distance(transform.position, trailer.SeatPosition) < 3f)
                Teleport(trailer.SeatPosition + trailer.transform.forward * Tractor.ExitSide + Vector3.down * 0.5f, transform.eulerAngles.y);
            else
                controller.enabled = true;
        }

        bool now = match != null && match.IsSpawned && IsSpawned && match.IsDriving(NetworkObjectId);
        if (now == driving) return;
        driving = now;
        driveSpeed = 0f;
        verticalVelocity = 0f;
        externalVelocity = Vector3.zero;
        // behem jizdy se nestrili a nepouzivaji schopnosti; kamera za traktorem
        AbilityActive = driving;
        var tractor = Tractor.Instance;
        if (driving && tractor != null)
        {
            // nasednout: do kabiny, pohled ve smeru jizdy
            Teleport(tractor.CabPosition + Vector3.up * 0.05f, tractor.transform.eulerAngles.y + 90f);
        }
        else if (!driving)
        {
            playerCamera.transform.localPosition = new Vector3(0f, eyeHeight, 0f);
            // vystoupit: vedle kabiny (kde je misto)
            if (tractor != null && !IsDead && Vector3.Distance(transform.position, tractor.CabPosition) < 3f)
                foreach (float side in new[] { 1f, -1f })
                {
                    Vector3 spot = tractor.CabPosition + tractor.transform.forward * side * Tractor.ExitSide + Vector3.up * 0.1f;
                    if (Physics.CheckCapsule(spot + Vector3.up * 0.6f, spot + Vector3.up * 1.6f, 0.45f, ~0, QueryTriggerInteraction.Ignore)) continue;
                    Teleport(spot, transform.eulerAngles.y);
                    break;
                }
        }
    }

    // spolujezdec: dorovnat na vlek az po pohybu traktoru (at se netrese o snimek pozadu)
    void LateUpdate()
    {
        using var perfScope = PerfMarkers.PlayerMovement.Auto();
        if (IsOwner && riding && Tractor.Instance != null)
            transform.position = Tractor.Instance.SeatPosition;
    }

    // Presun vlastniho hrace (tajny vstup bazenem...): bez setrvacnosti padu a odhozeni.
    public void OwnerTeleport(Vector3 feet, float yaw)
    {
        verticalVelocity = 0f;
        externalVelocity = Vector3.zero;
        Teleport(feet, yaw);
    }

    void Teleport(Vector3 feet, float yaw)
    {
        movementVelocity = Vector3.zero;
        lookInput.Reset(Time.frameCount);
        controller.enabled = false;
        transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, yaw, 0f));
        controller.enabled = true;
    }

    void DriveTick()
    {
        float throttle = 0f, steer = 0f;
        if (!CannotAct && GameSettings.CursorLocked)
        {
            if (Keyboard.current.wKey.isPressed) throttle += 1f;
            if (Keyboard.current.sKey.isPressed) throttle -= 1f;
            if (Keyboard.current.dKey.isPressed) steer += 1f;
            if (Keyboard.current.aKey.isPressed) steer -= 1f;
        }

        float target = throttle > 0f ? Tractor.MaxSpeed : throttle < 0f ? -Tractor.ReverseSpeed : 0f;
        bool braking = Mathf.Abs(driveSpeed) > 0.2f && target != 0f && Mathf.Sign(target) != Mathf.Sign(driveSpeed);
        float acceleration = throttle == 0f ? 6f : braking ? 10f : 3.5f;
        driveSpeed = Mathf.MoveTowards(driveSpeed, target, acceleration * Time.deltaTime);

        // zataci jen za jizdy (pri couvani obracene, jako auto)
        transform.Rotate(0f, steer * 60f * Mathf.Clamp(driveSpeed / 3f, -1f, 1f) * Time.deltaTime, 0f);

        // kolize resi kapsle ridice jako pri chuzi: schody (do 0,3 m) a rampy vyjede, dvermi projede
        Vector3 step = transform.forward * driveSpeed * Time.deltaTime;
        if (controller.isGrounded && verticalVelocity < 0f) verticalVelocity = -2f;
        verticalVelocity += gravity * Time.deltaTime;
        var flags = controller.Move(step);
        controller.Move(Vector3.up * verticalVelocity * Time.deltaTime);

        // naraz do zdi: rana a zpomaleni
        if ((flags & CollisionFlags.Sides) != 0 && Mathf.Abs(driveSpeed) > 1.5f)
        {
            if (Mathf.Abs(driveSpeed) > 4f)
                ProceduralSfx.Play(ProceduralSfx.Hit, transform.position + transform.forward, 0.9f);
            driveSpeed *= 0.35f;
        }
    }


    void UpdateEyePosition()
    {
        // Ability cameras own their position in third person.
        if (ThirdPerson || Joining)
        {
            headBobOffset = 0f;
            return;
        }

        baseEyeHeight = Mathf.MoveTowards(baseEyeHeight, crouching ? crouchEyeHeight : eyeHeight, 5f * Time.deltaTime);
        bool enabled = Bot == null && !CannotAct && GameSettings.CursorLocked && GameSettings.HeadBobEnabled;
        float targetBob = 0f;
        if (enabled && gaitSpeed > 0.1f)
        {
            // One vertical cycle per footstep, with its low point at foot contact.
            float phase = stepAccumulator / Mathf.Max(0.1f, footstepDistance);
            float amplitude = 0.025f * Mathf.Clamp(gaitSpeed / Mathf.Max(0.1f, walkSpeed), 0f, 1.5f);
            targetBob = -Mathf.Cos(phase * Mathf.PI * 2f) * amplitude * GameSettings.HeadBobIntensity;
        }
        headBobOffset = enabled && GameSettings.HeadBobIntensity > 0f
            ? Mathf.Lerp(headBobOffset, targetBob, 1f - Mathf.Exp(-25f * Time.deltaTime)) : 0f;
        // Keep stance height separate so the oscillation cannot accumulate or fight crouching.
        playerCamera.transform.localPosition = new Vector3(0f, baseEyeHeight + headBobOffset, 0f);
    }

    void HandleLook()
    {
        Vector2 raw = Mouse.current != null ? Mouse.current.delta.ReadValue() : Vector2.zero;
        if (!lookInput.TryRead(raw, GameSettings.CursorLocked, Application.isFocused || GameSettings.ForceCursorLocked,
            Time.frameCount, Time.unscaledDeltaTime, out var mouseDelta)) return;
        Vector2 degrees = MouseLookInput.Degrees(mouseDelta,mouseSensitivity * GameSettings.Sensitivity * LookScale);
        // Diagnostics preserve genuine fast flicks; no arbitrary angular cap or aim smoothing.
        if (degrees.sqrMagnitude > 45f*45f && Time.unscaledTime >= nextLookDiagnostic)
        {
            nextLookDiagnostic = Time.unscaledTime + 5f;
            Debug.LogWarning($"[MouseLook] large delta={mouseDelta} degrees={degrees} frameMs={Time.unscaledDeltaTime*1000f:0.0} focus={Application.isFocused} lock={Cursor.lockState}");
        }

        // v traktoru se zataci klavesami; mysi jen kamera nahoru / dolu
        if (driving)
        {
            cameraPitch = Mathf.Clamp(cameraPitch - degrees.y, -15f, 40f);
            playerCamera.transform.localEulerAngles = new Vector3(cameraPitch, 0f, 0f);
            return;
        }

        transform.Rotate(Vector3.up * degrees.x);

        cameraPitch -= degrees.y;
        cameraPitch = Mathf.Clamp(cameraPitch, -80f, 80f);
        playerCamera.transform.localEulerAngles = new Vector3(cameraPitch, 0f, 0f);
    }

    void OnApplicationFocus(bool focused) => lookInput.Reset(Time.frameCount);
    void OnApplicationPause(bool paused) => lookInput.Reset(Time.frameCount);

    // Vytazeni na hranu: pred hracem je zed, nad ni volno a kousek nad hlavou rovna plocha.
    bool TryStartMantle()
    {
        Vector3 feet = transform.position;
        Vector3 forward = transform.forward;

        // Zed ve vysce hrudi.
        if (!Physics.Raycast(feet + Vector3.up * 1.0f, forward, out RaycastHit wall, 0.75f, ~0, QueryTriggerInteraction.Ignore)) return false;
        if (wall.collider.GetComponentInParent<NetworkObject>() != null) return false;

        // Horni plocha prekazky: nejvys 2,3 m nad chodidly a aspon 0,9 m (nizsi schod se prejde sam).
        Vector3 above = feet + forward * (wall.distance + 0.35f) + Vector3.up * 2.6f;
        if (!Physics.Raycast(above, Vector3.down, out RaycastHit top, 1.8f, ~0, QueryTriggerInteraction.Ignore)) return false;
        if (top.normal.y < 0.7f || top.point.y - feet.y < 0.9f) return false;

        // Nahore musi byt misto na stani.
        if (Physics.CheckCapsule(top.point + Vector3.up * 0.45f, top.point + Vector3.up * 1.6f, 0.3f, ~0, QueryTriggerInteraction.Ignore)) return false;

        mantling = true;
        EmitMovementAudio("move_ledge", 0.35f);
        grappleMantlePath = null;
        mantleTarget = top.point + Vector3.up * 0.05f;
        mantleTimeLeft = 0.6f;
        verticalVelocity = 0f;
        externalVelocity = Vector3.zero;
        return true;
    }

    // Only the sniper's own grapple can initiate this automatic climb.
    bool TryStartGrappleMantle()
    {
        Vector3 feet = transform.position;
        Vector3 toAnchor = grappleAnchor - feet;
        if (Vector3.ProjectOnPlane(toAnchor, Vector3.up).magnitude > 1.6f ||
            toAnchor.y > 2.4f || toAnchor.y < -0.3f) return false;

        float radius = controller.radius * Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));
        Vector3 sideways = Vector3.Cross(Vector3.up, grappleInward);
        // A ridge or narrow fascia can block the exact hit line; try either side
        // before giving up, while retaining all capsule/path clearance checks.
        for (int lateral = 0; lateral < 5; lateral++)
        for (int i = 0; i < 5; i++)
        {
            // Prefer a deep landing on roofs, then check narrow wall tops too.
            // A 0.6 m wall is missed entirely by the original 0.7 m first probe.
            // The capsule may overhang an edge; clearance, not wall width, decides safety.
            float inset = i < 3 ? radius + 0.2f + i * 0.35f : radius * (i == 3 ? 0.6f : 0.3f);
            float sideOffset = lateral == 0 ? 0f : ((lateral + 1) / 2) * radius * 0.75f * (lateral % 2 == 1 ? 1f : -1f);
            Vector3 probe = grappleAnchor + grappleInward * inset + sideways * sideOffset;
            probe.y = Mathf.Min(feet.y + 2.5f, grappleAnchor.y + 1.3f);
            if (!Physics.Raycast(probe, Vector3.down, out RaycastHit top, probe.y - feet.y + 0.1f,
                    ~0, QueryTriggerInteraction.Ignore)) continue;
            if (top.collider.GetComponentInParent<NetworkObject>() != null ||
                top.normal.y < Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad) ||
                top.point.y < feet.y + 0.05f) continue;

            // Extra clearance on slopes keeps the bottom sphere above the roof.
            Vector3 landing = top.point + Vector3.up * (0.1f + radius * (1f / top.normal.y - 1f));
            if (!GrappleCapsuleClear(landing, Vector3.zero)) continue;
            if (!TryGrappleMantlePath(feet, landing, out Vector3[] path, out float length)) continue;

            pulling = false;
            grappleAutoMantle = false;
            mantling = true;
            EmitMovementAudio("move_ledge", 0.35f);
            mantleTarget = landing;
            grappleMantlePath = path;
            grappleMantleWaypoint = 0;
            mantleTimeLeft = length / 5f + 0.35f;
            abilityFlight = false;
            verticalVelocity = 0f;
            externalVelocity = Vector3.zero;
            return true;
        }
        return false;
    }

    bool TryGrappleMantlePath(Vector3 feet, Vector3 landing, out Vector3[] path, out float length)
    {
        // If we are underneath an eave, first move out from under it, then rise
        // and cross the edge. Every segment must fit the full character capsule.
        Vector3 outward = Vector3.ProjectOnPlane(feet - grappleAnchor, Vector3.up).normalized;
        if (outward.sqrMagnitude < 0.01f) outward = -grappleInward;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            Vector3 outside = feet + outward * (attempt * 0.5f);
            Vector3 raised = new Vector3(outside.x, landing.y, outside.z);
            if ((attempt > 0 && !GrappleCapsuleClear(feet, outside - feet)) ||
                !GrappleCapsuleClear(outside, raised - outside) ||
                !GrappleCapsuleClear(raised, landing - raised)) continue;
            path = new[] { outside, raised, landing };
            length = Vector3.Distance(feet, outside) + Vector3.Distance(outside, raised) + Vector3.Distance(raised, landing);
            return true;
        }
        path = null;
        length = 0f;
        return false;
    }

    bool GrappleCapsuleClear(Vector3 position, Vector3 travel)
    {
        Vector3 scale = transform.lossyScale;
        float radius = controller.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float height = Mathf.Max(controller.height * Mathf.Abs(scale.y), radius * 2f);
        Vector3 center = position + transform.TransformVector(controller.center);
        Vector3 bottom = center - Vector3.up * (height * 0.5f - radius);
        Vector3 top = center + Vector3.up * (height * 0.5f - radius);
        radius = Mathf.Max(0.01f, radius - 0.02f);
        // Ignore our controller and character colliders, but respect all solid obstacles.
        foreach (var overlap in Physics.OverlapCapsule(bottom + travel, top + travel, radius, ~0, QueryTriggerInteraction.Ignore))
            if (!overlap.transform.IsChildOf(transform)) return false;
        if (travel.sqrMagnitude > 0.0001f)
            foreach (var hit in Physics.CapsuleCastAll(bottom, top, radius, travel.normalized,
                         travel.magnitude, ~0, QueryTriggerInteraction.Ignore))
                if (!hit.transform.IsChildOf(transform)) return false;
        return true;
    }

    bool TickMantle()
    {
        if (!mantling) return false;
        if (CannotAct)
        {
            mantling = false;
            verticalVelocity = 0f;
            return false;
        }

        mantleTimeLeft -= Time.deltaTime;
        if (grappleMantlePath != null)
        {
            while (grappleMantleWaypoint < grappleMantlePath.Length &&
                   Vector3.Distance(transform.position, grappleMantlePath[grappleMantleWaypoint]) < 0.025f)
                grappleMantleWaypoint++;
            if (mantleTimeLeft <= 0f || grappleMantleWaypoint == grappleMantlePath.Length)
            {
                mantling = false;
                grappleMantlePath = null;
                verticalVelocity = 0f;
                return false;
            }
            Vector3 travel = Vector3.ClampMagnitude(grappleMantlePath[grappleMantleWaypoint] - transform.position, 5f * Time.deltaTime);
            controller.Move(travel);
            return true;
        }
        Vector3 toTarget = mantleTarget - transform.position;

        // Nejdriv nahoru, pak dopredu na plochu.
        Vector3 step = toTarget.y > 0.05f
            ? Vector3.up * Mathf.Min(toTarget.y, 7f * Time.deltaTime)
            : Vector3.ClampMagnitude(new Vector3(toTarget.x, 0f, toTarget.z), 5f * Time.deltaTime);

        controller.Move(step);

        if (CannotAct || mantleTimeLeft <= 0f || (mantleTarget - transform.position).magnitude < 0.12f)
        {
            mantling = false;
            verticalVelocity = 0f;
            return false;
        }

        return true;
    }

    // ---------------- jizda po zdi (Bard) ----------------
    // Ve vzduchu u zdi s drzenym mezernikem a pohybem dopredu jede podel zdi (max. 2 s); pusteni mezerniku = odraz od zdi.
    const float WallRideMaxSeconds = 2f;
    const float WallRideSpeedScale = 1.3f;
    bool wallRiding;
    float wallRideStart, wallRideReadyAt;
    Vector3 wallNormal;
    public bool WallRiding => wallRiding;

    bool UpdateWallRide(bool grounded, bool frozen, Vector2 input, ref Vector3 move)
    {
        bool hold = WallRide && Bot == null && !frozen && !Rooted && !IsDead && Keyboard.current != null && Keyboard.current.spaceKey.isPressed;
        if (grounded || !hold)
        {
            if (wallRiding) EndWallRide(!grounded && WallRide && !frozen);
            return false;
        }

        // zed vedle (vlevo / vpravo, i sikmo dopredu)
        Vector3 center = transform.position + Vector3.up * (controller.height * 0.5f);
        float reach = controller.radius + 0.45f;
        bool found = false;
        RaycastHit wall = default;
        foreach (var dir in new[] { transform.right, -transform.right, (transform.right + transform.forward).normalized, (-transform.right + transform.forward).normalized })
        {
            if (!Physics.Raycast(center, dir, out var hit, reach, ~0, QueryTriggerInteraction.Ignore)) continue;
            if (Mathf.Abs(hit.normal.y) > 0.3f || hit.collider.GetComponentInParent<PlayerHero>() != null) continue;
            wall = hit;
            found = true;
            break;
        }

        if (!wallRiding)
        {
            if (!found || input.y <= 0f || Time.time < wallRideReadyAt) return false;
            wallRiding = true;
            wallRideStart = Time.time;
            externalVelocity = Vector3.zero;
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Dash, transform.position, 0.4f);
        }
        else if (!found || Time.time - wallRideStart > WallRideMaxSeconds)
        {
            EndWallRide(false);   // zed skoncila / dojel cas: jen spadne
            return false;
        }

        wallNormal = wall.normal;
        Vector3 along = Vector3.ProjectOnPlane(transform.forward, wallNormal);
        along.y = 0f;
        if (along.sqrMagnitude < 0.01f) along = Vector3.Cross(Vector3.up, wallNormal);
        move = along.normalized * Mathf.Max(0.7f, input.y) - wallNormal * 0.25f;   // jede podel zdi a drzi se ji
        airJumpUsed = false;
        return true;
    }

    void EndWallRide(bool kick)
    {
        wallRiding = false;
        wallRideReadyAt = Time.time + 0.35f;
        if (!kick) return;
        // odraz od zdi: sikmo od ni a nahoru
        externalVelocity = Vector3.ClampMagnitude(externalVelocity + wallNormal * 7f + Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized * 2f, 20f);
        abilityFlight = false;
        verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * JumpGravity);
        ProceduralSfx.PlayForActor(this, ProceduralSfx.Dash, transform.position, 0.5f);
    }

    Vector2 MoveInput()
    {
        if (Bot != null) return Bot.Move;
        var keys = Keyboard.current;
        if (keys == null) return Vector2.zero;
        return new Vector2((keys.dKey.isPressed ? 1f : 0f) - (keys.aKey.isPressed ? 1f : 0f),
            (keys.wKey.isPressed ? 1f : 0f) - (keys.sKey.isPressed ? 1f : 0f));
    }

    void HandleMovement()
    {
        if (driving || riding || pulling || IsDead || AbilityActive || Joining || mantling)
            movementVelocity = Vector3.zero;
        if (driving)
        {
            DriveTick();
            return;
        }
        if (riding)
        {
            // na vleku: stoji na nem, jede s traktorem
            var trailer = Tractor.Instance;
            if (trailer != null) transform.position = trailer.SeatPosition;
            return;
        }
        if (TickPull()) return;
        if (IsDead)
        {
            CorpseFall();
            return;
        }
        if (AbilityActive || Joining) return;
        if (TickMantle()) return;

        bool frozen = CannotAct || ChatInputBlocked;

        bool isGrounded = controller.isGrounded;
        if (isGrounded && verticalVelocity < 0)
        {
            verticalVelocity = -2f;
            abilityFlight = false;
        }

        Vector2 input = Vector2.zero;
        bool running = false;
        bool jump = false;
        bool crouch = false;

        if (!frozen)
        {
            input = MoveInput();
            if (Bot != null)
            {
                running = Bot.Run;
                jump = Bot.ConsumeJump();
            }
            else
            {
                running = Keyboard.current.leftShiftKey.isPressed && !ShiftReserved;
                jump = Keyboard.current.spaceKey.wasPressedThisFrame;
                crouch = Keyboard.current.leftCtrlKey.isPressed;
            }

            // V pasti: neda se chodit ani skakat (strilet ano).
            if (Rooted)
            {
                input = Vector2.zero;
                jump = false;
            }
        }

        // Pod nizkym stropem (zaval v jeskyni) se nejde postavit - zustane v drepu, dokud nad nim neni misto.
        if (!crouch && controller.height < standHeight - 0.01f && !CanStandUp())
        {
            crouch = true;
            jump = false;
        }

        Vector3 move = transform.right * input.x + transform.forward * input.y;
        crouching = crouch;
        if (IsOwner && IsSpawned && crouched.Value != crouch) crouched.Value = crouch;
        move = Vector3.ClampMagnitude(move, 1f);

        // Na zebriku (Ladder) se leze: W nahoru, S dolu; vodorovne jen pomalu, at se z nej hned nesejde.
        // (zebrik s grabFacing chyti jen hrace, ktery se k nemu diva a jde dopredu - wasOnLadder drzi, kdo uz leze)
        bool onLadder = !jump && Ladder.At(transform.position, transform.forward, input.y > 0.1f, wasOnLadder);
        wasOnLadder = onLadder;
        if (onLadder && !isGrounded)
            move *= Ladder.SideSpeedScale;

        if (shooting == null) shooting = GetComponent<WeaponShooting>();
        float drawScale = shooting != null && shooting.IsDrawingBow ? 0.5f : 1f;
        float speed = (running ? runSpeed : walkSpeed) * SpeedMultiplier * HeroSpeedScale * ScopeSpeedScale * AbilitySpeedScale * SlowScale * BoostScale * TunnelScale * HoverScale * BardAbility.SpeedScaleFor(gameObject) * drawScale;
        bool ridingWall = UpdateWallRide(isGrounded || onLadder, frozen, input, ref move);
        if (ridingWall) speed *= WallRideSpeedScale;
        Vector3 beforeMove = transform.position;
        if (frozen || Rooted) movementVelocity = Vector3.zero;
        else if (onLadder || ridingWall) movementVelocity = move * speed;
        else if (GrappleAirControl && !isGrounded)
            movementVelocity = PlayerMotion.AirStrafe(movementVelocity, move, speed, Time.deltaTime);
        else movementVelocity = PlayerMotion.Step(movementVelocity,move * speed,speed,directionChangeSeconds,Time.deltaTime);
        var flags = controller.Move((movementVelocity + externalVelocity) * Time.deltaTime);
        Vector3 travelled = transform.position - beforeMove;
        float groundDistance = new Vector2(travelled.x, travelled.z).magnitude;
        if ((flags & CollisionFlags.Sides) != 0 && externalVelocity.sqrMagnitude < .0001f)
            movementVelocity = PlayerMotion.AfterCollision(movementVelocity,travelled,Time.deltaTime);

        // Odhozeni postupne odezni: na zemi rychle (treni), ve vzduchu pomalu; naraz do zdi ho zastavi.
        if (externalVelocity.sqrMagnitude > 0f)
        {
            if ((flags & CollisionFlags.Sides) != 0)
            {
                if (externalVelocity.sqrMagnitude > 36f && Time.time >= wallAudioReady)
                {
                    EmitMovementAudio("move_body_wall", 0.45f);
                    wallAudioReady = Time.time + 0.45f;
                }
                externalVelocity *= 0.5f;
            }
            externalVelocity = Vector3.MoveTowards(externalVelocity, Vector3.zero, (isGrounded && verticalVelocity <= 0f ? 28f : 5f) * Time.deltaTime);
        }

        if (isGrounded)
            airJumpUsed = false;

        if (jump && isGrounded)
        {
            abilityFlight = false;
            verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * JumpGravity);
            EmitMovementAudio("move_jump", 0.35f);
        }
        else if (jump && DoubleJump && !airJumpUsed)
        {
            // Druhy skok ve vzduchu.
            airJumpUsed = true;
            abilityFlight = false;
            verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * JumpGravity);
            EmitMovementAudio("move_jump", 0.35f, ProceduralSfx.Dash);
        }

        // Ve vzduchu a s pohybem dopredu se hrdina chyti hrany a vytahne se na ni.
        if (LedgeClimb && !isGrounded && !frozen && input.y > 0f && TryStartMantle())
            return;

        if (onLadder)
            verticalVelocity = input.y > 0f ? Ladder.ClimbSpeed : input.y < 0f ? -Ladder.ClimbSpeed : 0f;
        else if (ridingWall && wallRiding)
            // na zdi drzi vysku, ke konci jizdy pomalu klesa
            verticalVelocity = Time.time - wallRideStart < WallRideMaxSeconds * 0.7f ? 0.2f : -1.8f;
        else if (Time.time < hoverUntil && verticalVelocity <= 0f && !isGrounded)
            verticalVelocity = Mathf.Max(verticalVelocity + gravity * 0.1f * Time.deltaTime, -1.2f);
        else
        {
            // Knock-up ascent and descent can be tuned independently.
            float acceleration = abilityFlight ? gravity : JumpGravity;
            if (verticalVelocity < 0f)
                acceleration *= Mathf.Max(1f, abilityFlight ? abilityFallingGravityScale : fallingGravityScale);
            else if (abilityFlight)
                acceleration *= abilityRiseScale;
            verticalVelocity += acceleration * Time.deltaTime;
        }
        controller.Move(Vector3.up * verticalVelocity * Time.deltaTime);

        bool groundedNow = controller.isGrounded;
        FallRescueTick(groundedNow && !onLadder);
        if (!groundedNow && !onLadder)
        {
            audioAirTime += Time.deltaTime;
            audioFallSpeed = Mathf.Max(audioFallSpeed, -verticalVelocity);
        }
        if (groundedNow && !audioWasGrounded && audioAirTime > 0.12f && audioFallSpeed > 2f && !IsDead)
        {
            string surface = AudioSurface.Steps(AudioSurface.AtFeet(this));
            EmitMovementAudio(surface + ".land", Mathf.Clamp(0.25f + audioFallSpeed * 0.025f, 0.3f, 0.65f),
                CollectedAudioBank.ForActor(this, surface + ".step"));
            stepAccumulator = 0f;
        }
        if (groundedNow || onLadder) { audioAirTime = 0f; audioFallSpeed = 0f; }
        audioWasGrounded = groundedNow;
        if (onLadder && !frozen)
        {
            ladderAudioDistance += Vector3.Distance(beforeMove, transform.position);
            if (ladderAudioDistance >= 0.9f)
            {
                ladderAudioDistance %= 0.9f;
                EmitMovementAudio("move_ladder", 0.3f);
            }
        }
        else ladderAudioDistance = 0f;

        // Skluzavka a proud v potoce hrace unasi (WaterCurrent); z toboganu se po vode jede rychleji.
        Vector3 current = WaterCurrent.PushAt(transform.position, ref waterRide, ref waterArmedUntil, out bool surfing);
        if (waterSurfing.Value != surfing) waterSurfing.Value = surfing;
        if (waterRiding.Value != waterRide) waterRiding.Value = waterRide;
        if (current.sqrMagnitude > 0.01f)
            controller.Move(current * Time.deltaTime);

        bool inWaterNow = WaterCurrent.IsWater(transform.position);
        if (audioInitialized && inWaterNow != audioInWater && !waterRide && !IsDead)
            EmitMovementAudio(inWaterNow ? "steps_water.enter" : "steps_water.exit", 0.4f);
        audioInWater = inWaterNow;
        audioInitialized = true;

        // Kapsle se pri drepu zkracuje shora: spodek zustava u chodidel, jinak by se postava zaborila do zeme.
        float height = crouch ? crouchHeight : standHeight;
        if (!Mathf.Approximately(controller.height, height))
        {
            controller.height = height;
            controller.center = new Vector3(0f, height * 0.5f, 0f);
        }

        // Sound and camera share distance-based timing, including collision-limited movement.
        if (isGrounded && controller.isGrounded && !jump && !onLadder && !waterRide
            && move.sqrMagnitude > 0.01f && groundDistance > 0.001f)
        {
            gaitSpeed = groundDistance / Mathf.Max(Time.deltaTime, 0.0001f);
            float stride = Mathf.Max(0.1f, footstepDistance);
            stepAccumulator += groundDistance;
            if (stepAccumulator >= stride)
            {
                stepAccumulator %= stride;
                float stepScale = hero != null ? hero.FootstepScale(crouch) : 1f;
                if (stepScale > 0f) EmitMovementAudio(AudioSurface.Steps(AudioSurface.AtFeet(this)) + ".step", (crouch ? 0.16f : 0.3f) * stepScale, ProceduralSfx.Footstep);
            }
        }
    }

    void EmitMovementAudio(string cue, float volume, AudioClip fallback = null)
    {
        var clip = CollectedAudioBank.ForActor(this, cue, fallback);
        if (clip == null) return;
        ProceduralSfx.PlayForActor(this, clip, transform.position, volume, 18f);
        if (IsSpawned && IsOwner && CollectedAudioBank.Find(clip.name) != null)
            MovementSoundServerRpc(clip.name, volume);
    }

    float nextMovementRelay;
    [ServerRpc]
    void MovementSoundServerRpc(string clipName, float volume)
    {
        // Validate against the bank; no paths or arbitrary audio supplied by a client.
        if (Time.time < nextMovementRelay || CollectedAudioBank.Find(clipName) == null) return;
        nextMovementRelay = Time.time + 0.04f;
        MovementSoundClientRpc(clipName, Mathf.Clamp(volume, 0f, 0.7f));
    }

    [ClientRpc]
    void MovementSoundClientRpc(string clipName, float volume)
    {
        if (IsOwner) return;
        ProceduralSfx.PlayForActor(this, CollectedAudioBank.Find(clipName), transform.position, volume, 18f);
    }
}

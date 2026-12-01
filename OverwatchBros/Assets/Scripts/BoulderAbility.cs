using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// Honzova ultimatni schopnost (Q): pusti pred sebe balvan, ktery se sam vali dopredu a ridi se mysi (mezernik = skok).
// Kamera jede za balvanem, Honza zatim stoji bezbranny. Levym tlacitkem (nebo znovu Q, nebo po 'duration' s) balvan
// vybuchne: 'power' poskozeni v okruhu 'radius' + odhozeni. Nepratele ho muzou rozstrilet (boulderHealth).
public class BoulderAbility : NetworkBehaviour
{
    public AbilityDefinition ability;
    public float boulderHealth = 100f;
    public float boulderRadius = 0.6f;
    const float EdgeDamage = 0.5f;   // na okraji vybuchu polovina poskozeni (drive 0,3)
    public float jumpSpeed = 7f;
    public float gravity = 20f;
    public float cameraDistance = 5f;
    public float cameraHeight = 1.9f;

    static readonly Color Rock = new Color(0.42f, 0.38f, 0.34f);

    FirstPersonController fpc;
    Camera playerCamera;

    // vlastnik
    bool active;
    float elapsed;
    float nextUseTime;
    float verticalSpeed;
    bool airJumpUsed, wasGrounded;
    float airborneSeconds, fallSpeed, wallClimbDistance, nextLandingSound;
    AudioSource rollAudio;
    Vector3 savedCameraLocalPosition;
    CharacterController roller;

    // server
    float hp;

    // vsichni
    GameObject boulder;
    Transform rock;
    Vector3 lastPosition;

    readonly NetworkVariable<bool> rolling = new NetworkVariable<bool>(
        false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    readonly NetworkVariable<Vector3> position = new NetworkVariable<Vector3>(
        Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

    public bool IsActive => active;
    public bool IsRolling => rolling.Value;
    public Vector3 BoulderPosition => boulder != null ? boulder.transform.position : position.Value;
    public float CooldownRemaining => UsesCharge ? 0f : Mathf.Max(0f, nextUseTime - Time.time);

    // Ultimatka: s nastavenou cenou (ultCost) se nabiji hrou, jinak plati cooldown.
    PlayerHero hero;
    bool UsesCharge => hero != null && hero.UsesUltCharge;
    bool CanUse => UsesCharge ? hero.UltReady : Time.time >= nextUseTime;
    public float TimeLeft => ability != null ? Mathf.Max(0f, ability.duration - elapsed) : 0f;

    public void Configure(AbilityDefinition definition)
    {
        ability = definition;
    }

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
        hero = GetComponent<PlayerHero>();
    }

    public override void OnNetworkSpawn()
    {
        playerCamera = fpc.playerCamera;
        rolling.OnValueChanged += OnRollingChanged;
        if (rolling.Value && !IsOwner)
            ShowBoulder(position.Value);
    }

    public override void OnNetworkDespawn()
    {
        rolling.OnValueChanged -= OnRollingChanged;
        if (boulder != null)
            Destroy(boulder);
    }

    void OnDisable()
    {
        if (active)
            End();
    }

    void OnRollingChanged(bool previous, bool current)
    {
        if (current && IsServer)
            hp = boulderHealth;

        if (IsOwner) return;

        if (current)
        {
            ShowBoulder(position.Value);
            ProceduralSfx.Play(CollectedAudioBank.Pick("honza_ult.start", ProceduralSfx.LeapStart), position.Value, 0.6f);
        }
        else if (boulder != null)
        {
            Destroy(boulder);
            boulder = null;
        }
    }

    void Update()
    {
        using var perfScope = PerfMarkers.Abilities.Auto();
        if (IsOwner)
            OwnerUpdate();
        else if (boulder != null)
            FollowRemote();
    }

    void OwnerUpdate()
    {
        if (ability == null) return;

        if (!active)
        {
            if (windup.Active)
            {
                if (windup.Tick(fpc))
                    Begin();
                return;
            }

            if (HeroInput.Pressed(this, HeroInput.Key.Q) && CanUse && HeroInput.Locked(this)
                && !fpc.InputBlocked && !fpc.RushActive && !fpc.BlockActive)
            {
                // Priprava: Honza zvedne zbran, ozve se zvuk ultimatky a pak teprve vyrazi balvan.
                windup.Begin(fpc, WindupSeconds);
                PlayWindupSound(0.8f);
                WindupServerRpc();
            }
            return;
        }

        if (fpc.CannotAct)
        {
            End();
            return;
        }

        Tick();
    }

    const float WindupSeconds = 1f;
    readonly UltWindup windup = new UltWindup();

    // Zvuk pripravy: vlastni nahravka ze schopnosti (pole Sound u Boulder_Data), jinak zastupny generovany.
    void PlayWindupSound(float volume)
    {
        // Ultimatku slysi vsichni po cele mape.
        if (ability != null && ability.sound != null)
            Fx.PlayGlobal(ability.sound, volume);
        else
            Fx.PlayGlobal(ProceduralSfx.UltCharge, volume * 0.7f);
    }

    [ServerRpc]
    void WindupServerRpc()
    {
        WindupClientRpc();
    }

    [ClientRpc]
    void WindupClientRpc()
    {
        if (!IsOwner)
            PlayWindupSound(0.8f);
    }

    void Begin()
    {
        active = true;
        hero.SpendUlt();
        elapsed = 0f;
        verticalSpeed = 0f;
        airJumpUsed = false;
        wasGrounded = true;
        airborneSeconds = fallSpeed = wallClimbDistance = 0f;
        savedCameraLocalPosition = playerCamera.transform.localPosition;

        fpc.AbilityActive = true;
        fpc.ResetVertical();

        // Balvan se objevi kousek pred hracem (ne za zdi).
        Vector3 chest = transform.position + Vector3.up * 1f;
        float reach = 1.7f;
        foreach (var hit in Physics.SphereCastAll(chest, boulderRadius * 0.9f, transform.forward, reach, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider.GetComponentInParent<NetworkObject>() == NetworkObject) continue;
            reach = Mathf.Min(reach, Mathf.Max(0f, hit.distance - 0.05f));
        }

        Vector3 start = transform.position + transform.forward * reach + Vector3.up * 0.1f;
        ShowBoulder(start);

        roller = boulder.AddComponent<CharacterController>();
        roller.radius = boulderRadius;
        roller.height = boulderRadius * 2f;
        roller.center = new Vector3(0f, boulderRadius, 0f);
        roller.slopeLimit = 60f;
        roller.stepOffset = 0.45f;
        Physics.IgnoreCollision(roller, fpc.Controller);

        position.Value = start;
        rolling.Value = true;
        ProceduralSfx.PlayForActor(this, CollectedAudioBank.Pick("honza_ult.start", ProceduralSfx.LeapStart), start, 0.6f);
        GetComponent<PlayerHero>().SayAbility(ability);
    }

    void Tick()
    {
        elapsed += Time.deltaTime;

        bool grounded = roller.isGrounded;
        if (grounded)
        {
            if (verticalSpeed < 0f) verticalSpeed = -2f;
            airJumpUsed = false;
            wallClimbDistance = 0f;
        }
        if (HeroInput.Pressed(this, HeroInput.Key.Space) && (grounded || !airJumpUsed))
        {
            if (!grounded) airJumpUsed = true;
            verticalSpeed = jumpSpeed;
        }
        verticalSpeed -= gravity * Time.deltaTime;

        // Vali se porad dopredu smerem, kam se hrac diva.
        Vector3 forward = transform.forward;
        Vector3 velocity = forward * ability.speed + Vector3.up * verticalSpeed;
        if (HeroInput.Held(this, HeroInput.Key.Space) && wallClimbDistance < 2.5f && AgainstWall(forward))
        {
            verticalSpeed = 0f;
            velocity = forward * (ability.speed * 0.3f) + Vector3.up * 6f;
            wallClimbDistance += 6f * Time.deltaTime;
        }
        roller.Move(velocity * Time.deltaTime);
        bool groundedAfter = roller.isGrounded;
        if (!groundedAfter) { airborneSeconds += Time.deltaTime; fallSpeed = Mathf.Max(fallSpeed, -verticalSpeed); }
        if (groundedAfter && !wasGrounded && airborneSeconds > 0.1f && fallSpeed > 2f && Time.time >= nextLandingSound)
        {
            LandingSoundServerRpc(boulder.transform.position, Mathf.Clamp01(0.6f + fallSpeed * 0.03f));
            nextLandingSound = Time.time + 0.2f;
        }
        if (groundedAfter) { airborneSeconds = fallSpeed = 0f; }
        wasGrounded = groundedAfter;
        Spin();
        position.Value = boulder.transform.position;

        // Honza sam stoji; kdyby byl ve vzduchu, spadne na zem.
        fpc.Controller.Move(Vector3.down * 9f * Time.deltaTime);

        PlaceCamera();

        bool trigger = elapsed > 0.3f && (HeroInput.Pressed(this, HeroInput.Key.LeftMouse) || HeroInput.Pressed(this, HeroInput.Key.Q));
        if (trigger || elapsed >= ability.duration)
        {
            ExplodeServerRpc(boulder.transform.position);
            End();
            return;
        }

        if (boulder.transform.position.y < -40f)
            End();
    }

    bool AgainstWall(Vector3 forward)
    {
        foreach (var hit in Physics.SphereCastAll(boulder.transform.position + Vector3.up * boulderRadius,
            boulderRadius * 0.8f, forward, boulderRadius * 0.6f + 0.2f, ~0, QueryTriggerInteraction.Ignore))
            if (Mathf.Abs(hit.normal.y) < 0.3f && !hit.collider.transform.IsChildOf(boulder.transform)
                && hit.collider.GetComponentInParent<NetworkObject>() != NetworkObject
                && hit.collider.GetComponentInParent<PlayerHero>() == null) return true;
        return false;
    }

    [ServerRpc]
    void LandingSoundServerRpc(Vector3 point, float volume)
    {
        if ((point - position.Value).sqrMagnitude < 25f)
            LandingSoundClientRpc(point, Mathf.Clamp(volume, 0.6f, 1f));
    }

    [ClientRpc]
    void LandingSoundClientRpc(Vector3 point, float volume)
    {
        ProceduralSfx.Play(CollectedAudioBank.Pick("honza_ult.land"), point, volume, 35f);
    }

    // Kamera za balvanem, ale ne za zdi.
    void PlaceCamera()
    {
        Vector3 target = boulder.transform.position + Vector3.up * (boulderRadius + 0.4f);
        Vector3 desired = target + Vector3.up * (cameraHeight - 1f) - transform.forward * cameraDistance;
        Vector3 direction = desired - target;
        float distance = direction.magnitude;
        direction /= distance;

        float allowed = distance;
        foreach (var hit in Physics.SphereCastAll(target, 0.25f, direction, distance, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.distance <= 0f) continue;
            if (hit.collider.GetComponentInParent<BoulderHitbox>() != null) continue;
            if (hit.collider.GetComponentInParent<NetworkObject>() == NetworkObject) continue;

            allowed = Mathf.Min(allowed, hit.distance);
        }

        playerCamera.transform.position = target + direction * Mathf.Max(0.3f, allowed - 0.05f);
    }

    // Ukonci schopnost (vybuch, cas, smrt, rozstrileni). Cooldown bezi od konce.
    void End()
    {
        if (!active) return;

        active = false;
        nextUseTime = Time.time + (ability != null ? ability.Cooldown : 0f);

        if (boulder != null)
            Destroy(boulder);
        boulder = null;
        roller = null;

        if (playerCamera != null)
            playerCamera.transform.localPosition = savedCameraLocalPosition;

        fpc.AbilityActive = false;
        fpc.ResetVertical();

        var shooting = GetComponent<WeaponShooting>();
        if (shooting != null)
            shooting.HoldFire(0.4f);

        if (IsSpawned && IsOwner)
            rolling.Value = false;
    }

    // Vola PlayerRespawn / reset kola: balvan zmizi bez vybuchu a bez cooldownu.
    public void Cancel()
    {
        if (windup.Active)
            windup.Cancel(fpc);
        if (!active) return;

        End();
        nextUseTime = 0f;
    }

    // ---------------- server ----------------

    [ServerRpc]
    void ExplodeServerRpc(Vector3 point)
    {
        if (ability == null) return;

        var recorder = GetComponent<PotgRecorder>();
        if (recorder != null)
            recorder.ServerNoteUltimate();

        Vector3 center = point + Vector3.up * boulderRadius;
        Transform casing = boulder != null ? boulder.transform : null;
        Combat.Explode(gameObject, center, ability.radius, ability.power, EdgeDamage, null, Combat.AbilitySource(ability), casing);
        Combat.Knockback(gameObject, center, ability.radius, ability.knockback, 1f, casing);
        ExplodeFxClientRpc(center);
    }

    [ClientRpc]
    void ExplodeFxClientRpc(Vector3 center)
    {
        Fx.Explosion(center, ability != null ? ability.radius : 6f);
        ProceduralSfx.Play(CollectedAudioBank.Pick("honza_ult.explode") ?? CollectedAudioBank.SmallExplosion(), center, 1f, 60f);
    }

    // Balvan dostal zasah (jen server). Vlastni tym ho neposkodi.
    public void ServerDamage(GameObject attacker, float amount)
    {
        if (!IsServer || !rolling.Value || hp <= 0f || amount <= 0f) return;
        if (attacker == gameObject || Combat.SameTeam(attacker, gameObject)) return;

        hp -= amount;
        if (hp <= 0f)
            DestroyedClientRpc(BoulderPosition);
    }

    [ClientRpc]
    void DestroyedClientRpc(Vector3 point)
    {
        Fx.Sparks(point + Vector3.up * boulderRadius, Rock);
        Fx.BulletImpact(point + Vector3.up * boulderRadius, Rock, 2.5f);
        ProceduralSfx.Play(CollectedAudioBank.Pick("honza_ult.land", ProceduralSfx.Hit), point, 0.8f);

        if (IsOwner)
            End();
    }

    // ---------------- vizual ----------------

    void FollowRemote()
    {
        boulder.transform.position = Vector3.Lerp(boulder.transform.position, position.Value, 1f - Mathf.Exp(-18f * Time.deltaTime));
        Spin();
    }

    // Otaceni podle ujete vzdalenosti.
    void Spin()
    {
        Vector3 moved = boulder.transform.position - lastPosition;
        lastPosition = boulder.transform.position;
        moved.y = 0f;
        if (rollAudio != null)
        {
            bool onGround = Physics.Raycast(boulder.transform.position + Vector3.up * 0.15f, Vector3.down, 0.35f, ~0, QueryTriggerInteraction.Ignore);
            float speed = moved.magnitude / Mathf.Max(Time.deltaTime, 0.001f);
            float load = Mathf.Clamp01(speed / Mathf.Max(1f, ability != null ? ability.speed : 10f));
            rollAudio.volume = Mathf.MoveTowards(rollAudio.volume, onGround ? load * 0.3f * GameSettings.EffectsVolume : 0f, Time.deltaTime * 2f);
            rollAudio.pitch = Mathf.Lerp(0.75f, 1.25f, load);
        }
        if (moved.sqrMagnitude < 1e-8f) return;

        Vector3 axis = Vector3.Cross(Vector3.up, moved.normalized);
        rock.Rotate(axis, moved.magnitude / boulderRadius * Mathf.Rad2Deg, Space.World);
    }

    void ShowBoulder(Vector3 at)
    {
        if (boulder != null)
            Destroy(boulder);

        boulder = new GameObject("Boulder");
        boulder.AddComponent<ReplayTrack>();   // balvan musi byt v POTG vzdy (kamera ho sleduje)
        boulder.transform.position = at;
        rollAudio = CollectedWorldAudio.AddLoop(boulder.transform, "honza_ult.roll", 0f, 28f);
        lastPosition = at;
        boulder.AddComponent<BoulderHitbox>().Owner = this;

        rock = new GameObject("Rock").transform;
        rock.SetParent(boulder.transform, false);
        rock.localPosition = new Vector3(0f, boulderRadius, 0f);

        AddLump(Vector3.zero, boulderRadius * 2f, Rock);

        // Hrboly, aby bylo videt, ze se vali.
        var random = new System.Random(7);
        for (int i = 0; i < 9; i++)
        {
            var direction = new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f).normalized;
            float shade = 0.75f + (float)random.NextDouble() * 0.4f;
            AddLump(direction * boulderRadius * 0.72f, boulderRadius * (0.55f + (float)random.NextDouble() * 0.35f),
                new Color(Rock.r * shade, Rock.g * shade, Rock.b * shade));
        }

        // U vlastnika je kolizi CharacterController (viz Begin), u ostatnich koule, do ktere jde strilet.
        if (!IsOwner)
        {
            var sphere = boulder.AddComponent<SphereCollider>();
            sphere.center = new Vector3(0f, boulderRadius, 0f);
            sphere.radius = boulderRadius;
        }
    }

    void AddLump(Vector3 localPosition, float diameter, Color color)
    {
        var lump = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        DestroyImmediate(lump.GetComponent<Collider>());
        lump.transform.SetParent(rock, false);
        lump.transform.localPosition = localPosition;
        lump.transform.localScale = Vector3.one * diameter;
        Fx.Paint(lump, color);
    }
}

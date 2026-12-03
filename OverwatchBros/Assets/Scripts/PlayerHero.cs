using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// Drzi, ktereho hrdinu tenhle hrac hraje (HeroDefinition z Resources/Heroes) a aplikuje ho:
// zbran, zdravi, aktivni schopnost. Vyber hrdiny (a jmeno) posila vlastnik hrace serveru; menit hrdinu jde jen v lobby.
public class PlayerHero : NetworkBehaviour
{
    public static int PreferredHero = 0;
    public static string PreferredName = "Hráč";

    public NetworkVariable<int> heroId = new NetworkVariable<int>(-1);
    public NetworkVariable<FixedString32Bytes> playerName = new NetworkVariable<FixedString32Bytes>();
    // Bot (BotBrain na hostu) - vidi vsichni hraci (oznaceni v lobby).
    public NetworkVariable<bool> isBot = new NetworkVariable<bool>(false);
    // Neviditelny (Max uvnitr obeti pri ultimatce): skryty model, zbran, jmenovka a bez kolize.
    public NetworkVariable<bool> isHidden = new NetworkVariable<bool>(false);
    public bool IsHidden => isHidden.Value;
    // Necilitelny: neviditelny, nebo Max ve stinove forme (viditelny stin, ale bez jmenovky, kolize a zraneni).
    public bool IsUntargetable => isHidden.Value || (max != null && max.ShadowFormActive);

    public float SmokeVisibility => smokeCapsule != null && smokeCapsule.isActiveAndEnabled ? smokeCapsule.Visibility : 1f;
    public float FootstepScale(bool crouch) =>
        smokeCapsule != null && smokeCapsule.isActiveAndEnabled ? (crouch ? 0f : 0.2f * smokeCapsule.FootstepVolume) : 1f;

    // Nasazeny prsten (MatchManagerRing): nepratele ho nevidi - model, zbran ani jmenovku (spoluhraci ano).
    // Da se trefit naslepo a jsou slyset kroky; prsten sklouzne, jakmile nekoho zrani.
    public bool RingInvisible => IsSpawned && MatchManager.Instance != null && MatchManager.Instance.WearsRing(NetworkObjectId);

    // Neviditelny pro hrace na tomhle pocitaci (nepritel s nasazenym prstenem).
    public bool HiddenFromLocal
    {
        get
        {
            if (!RingInvisible || (IsOwner && !BotBrain.IsBot(gameObject))) return false;
            var network = NetworkManager.Singleton;
            var local = network != null && network.LocalClient != null ? network.LocalClient.PlayerObject : null;
            return local == null || !Combat.SameTeam(local.gameObject, gameObject);
        }
    }

    void OnHiddenChanged(bool previous, bool current)
    {
        var body = GetComponent<CharacterController>();
        if (body != null && !(IsOwner && current)) body.enabled = !current;
    }

    // Hrac se pripojil do rozehraneho zapasu a jeste si vybira tym a hrdinu (vidi lobby, do hry vstoupi tlacitkem).
    // Do te doby stoji mimo mapu, nejde zranit a nemuze nic delat.
    public NetworkVariable<bool> joining = new NetworkVariable<bool>(false);
    public bool IsJoining => joining.Value;
    bool parked;

    // Statistiky do tabulky hracu (Tab). Pocita server, nuluji se s kazdym novym zapasem.
    public NetworkVariable<int> kills = new NetworkVariable<int>();
    public NetworkVariable<int> deaths = new NetworkVariable<int>();
    public NetworkVariable<float> healing = new NetworkVariable<float>();   // vylecene HP spoluhracum (bez sebe)

    public void ServerAddHealingStat(float amount)
    {
        if (IsServer && amount > 0f) healing.Value += amount;
    }

    public void ServerResetStats()
    {
        if (!IsServer) return;
        kills.Value = 0;
        deaths.Value = 0;
        healing.Value = 0f;
        ultCharge.Value = 0f;
    }

    // ---------------- pad mimo mapu ----------------

    // Kdo hrace naposledy zranil nebo odhodil (kdyz pak spadne z mapy, zabiti se pripise jemu).
    GameObject lastAttacker;
    float lastAttackTime = -100f;
    float nextFallCheck;

    // Kdo hrace v posledni dobe zranil (asistence pri zabiti).
    readonly System.Collections.Generic.Dictionary<GameObject, float> recentAttackers = new System.Collections.Generic.Dictionary<GameObject, float>();
    public const float AssistSeconds = 8f;

    public System.Collections.Generic.List<GameObject> ServerRecentAttackers()
    {
        var list = new System.Collections.Generic.List<GameObject>();
        foreach (var pair in recentAttackers)
            if (pair.Key != null && Time.time - pair.Value <= AssistSeconds)
                list.Add(pair.Key);
        return list;
    }

    public void ServerClearAttackers() => recentAttackers.Clear();

    // Pred kolika sekundami tohoto hrace zranil 'attacker' (velke cislo = nikdy / davno).
    public float ServerSecondsSinceHitBy(GameObject attacker)
    {
        return attacker != null && recentAttackers.TryGetValue(attacker, out float at) ? Time.time - at : 999f;
    }

    // Zabiti nebo asistence: zkratit zbyvajici cooldowny (Pova). Cooldowny drzi vlastnik hrace.
    public void ServerTakedownRefund(bool assist = false)
    {
        if (!IsServer || Hero == null || Hero.takedownCooldownCut <= 0f) return;
        if (assist && Hero.takedownKillsOnly) return;
        TakedownRefundClientRpc(Hero.takedownCooldownCut);
    }

    [ClientRpc]
    void TakedownRefundClientRpc(float cut)
    {
        if (!IsOwner) return;
        foreach (var behaviour in GetComponents<ICooldownCut>())
            behaviour.CutCooldown(cut);
    }

    public void ServerNoteAttacker(GameObject attacker)
    {
        if (!IsServer || attacker == null || attacker == gameObject) return;
        recentAttackers[attacker] = Time.time;

        lastAttacker = attacker;
        lastAttackTime = Time.time;
    }

    void ServerCheckFall()
    {
        if (joining.Value || Time.time < nextFallCheck) return;
        if (transform.position.y > MatchManager.KillHeight) return;

        nextFallCheck = Time.time + 1f;

        var match = MatchManager.Instance;
        bool playing = match != null && !match.IsLobby && !match.IsOver;

        // V lobby a po konci zapasu se neumira: hrac se jen vrati na zakladnu.
        if (!playing)
        {
            ReturnToSpawnClientRpc();
            return;
        }

        if (health.currentHealth.Value <= 0f) return;

        if (lastAttacker != null && Time.time - lastAttackTime < 6f)
            Combat.DamagePlayer(lastAttacker, health, 100000f, "env:fall");

        if (health.currentHealth.Value > 0f)
        {
            ServerDeathCause = "env:fall";
            health.Kill();
        }
    }

    [ClientRpc]
    void ReturnToSpawnClientRpc()
    {
        if (!IsOwner) return;

        var respawn = GetComponent<PlayerRespawn>();
        if (respawn != null)
            respawn.ResetToSpawn();
    }

    // ---------------- nabijeni ultimatky (Q) ----------------

    // Ultimatka se nenabiji casem (cooldownem), ale hrou: 1 bod za kazdy bod zpusobeneho poskozeni, 1 bod za kazdy
    // zivot vyleceny spoluhraci a k tomu pomalu sama (UltPassivePerSecond). Cena je u schopnosti (AbilityDefinition.ultCost).
    // Po smrti nabiti zustava, nuluje se pouzitim a s novym zapasem.
    public const float UltPassivePerSecond = 3f;   // (testeri: ultimatky moc dlouho - bylo 2)
    // Globalni rychlost nabijeni ultimatek (poskozeni, leceni i pasivni nabijeni). 0.3 = o 70 % pomaleji.
    public const float UltChargeRate = 0.3f;

    public NetworkVariable<float> ultCharge = new NetworkVariable<float>();
    bool ultSpentLocally;

    public float UltCost => Hero != null && Hero.ability != null && !AbilityDefinition.TestCooldowns ? Hero.ability.ultCost : 0f;
    public bool UsesUltCharge => UltCost > 0f;
    public float UltFraction => UsesUltCharge ? Mathf.Clamp01(ultCharge.Value / UltCost) : 1f;
    public bool UltReady => !UsesUltCharge || (ultCharge.Value >= UltCost - 0.01f && !ultSpentLocally);

    // Vola ultimatni schopnost na vlastnikovi, kdyz se pouzije.
    public void SpendUlt()
    {
        if (!UsesUltCharge) return;

        ultSpentLocally = true;
        SpendUltServerRpc();
    }

    [ServerRpc]
    void SpendUltServerRpc()
    {
        ultCharge.Value = 0f;
    }

    void OnUltChargeChanged(float previous, float current)
    {
        if (current < previous)
            ultSpentLocally = false;
    }

    // Dokud ultimatka bezi, dalsi nabiti se nepocita (ani za poskozeni, ktere sama zpusobi).
    bool ServerUltActive()
    {
        return (leap != null && leap.enabled && leap.IsAirborne)
            || (boulder != null && boulder.enabled && boulder.IsRolling)
            || (visor != null && visor.enabled && visor.IsScanning)
            || (storm != null && storm.enabled && storm.IsStormActive)
            || (ezekiel != null && ezekiel.enabled && ezekiel.IsCasting)
            || (trespass != null && trespass.enabled && trespass.ServerActive);
    }

    // ---------------- odhaleni pruzkumnym sipem ----------------

    // Odhaleny hrac je videt souperum i pres zdi (jmenovka se zivoty).
    public NetworkVariable<bool> revealed = new NetworkVariable<bool>(false);

    // Posileni od Anny (ultimatka): vetsi poskozeni, mensi prijimane poskozeni, viditelna aura.
    public NetworkVariable<bool> boosted = new NetworkVariable<bool>(false);
    public bool IsBoosted => boosted.Value;
    float boostUntil;

    // Docasne vetsi poskozeni (pivo z vycepu) - jen server, nasobi se v Combat.DamagePlayer.
    float damageBuffUntil, damageBuffScale = 1f;
    public float ServerDamageScale => Time.time < damageBuffUntil ? damageBuffScale : 1f;

    public void ServerDamageBuff(float scale, float seconds)
    {
        if (!IsServer) return;
        // (pivo a bila latka se neprebiji: plati silnejsi, do konce delsiho)
        damageBuffScale = Time.time < damageBuffUntil ? Mathf.Max(damageBuffScale, scale) : scale;
        damageBuffUntil = Mathf.Max(damageBuffUntil, Time.time + seconds);
    }

    public void ServerBoost(float seconds)
    {
        if (!IsServer) return;
        boostUntil = Time.time + seconds;
        boosted.Value = true;
    }
    float revealUntil;

    public void ServerReveal(float seconds)
    {
        if (!IsServer) return;

        revealUntil = Mathf.Max(revealUntil, Time.time + seconds);
        if (!revealed.Value)
            revealed.Value = true;
    }

    // Smrt behem rampage (MatchManagerRampage): +50 % poskozeni konci, po oziveni uz neplati.
    public void ServerClearDamageBuff()
    {
        if (!IsServer) return;
        damageBuffUntil = 0f;
        damageBuffScale = 1f;
    }

    // Odmena (RAMPAGE COMPLETE): ultimatka hned nabita. Behem pouzivani ultimatky se nic nemeni.
    public void ServerFillUltCharge()
    {
        if (!IsServer || !UsesUltCharge || ServerUltActive()) return;
        var match = MatchManager.Instance;
        if (match != null && (match.IsLobby || match.IsOver)) return;
        ultCharge.Value = UltCost;
    }

    public void ServerAddUltCharge(float points)
    {
        if (!IsServer || points <= 0f || !UsesUltCharge || ServerUltActive()) return;

        var match = MatchManager.Instance;
        if (match != null && (match.IsLobby || match.IsOver)) return;

        ultCharge.Value = Mathf.Min(UltCost, ultCharge.Value + points * UltChargeRate);
    }

    public HeroDefinition Hero { get; private set; }
    public string DisplayName => playerName.Value.Length > 0 ? playerName.Value.ToString() : $"Hráč {OwnerClientId}";

    Health health;
    WeaponShooting shooting;
    DashAbility dash;
    LeapStrikeAbility leap;
    RushAbility rush;
    TripleSlashAbility tripleSlash;
    BlockAbility block;
    MineAbility mine;
    TrapAbility trap;
    BoulderAbility boulder;
    HealFieldAbility healField;
    FlashAbility flash;
    VisorAbility visor;
    HookAbility hook;
    ScoutArrowAbility scout;
    RapidFireAbility rapidFire;
    StormAbility storm;
    SleepDartAbility sleepDart;
    BioticGrenadeAbility bioGrenade;
    NanoBoostAbility nano;
    GrappleAbility grapple;
    SmokeCapsuleAbility smokeCapsule;
    InfraAbility infra;
    BlinkAbility blink;
    RecallAbility recall;
    PulseBombAbility pulseBomb;
    BardAbility bard;
    SindelAbility sindel;
    EzekielAbility ezekiel;
    MaxAbility max;
    TrespassAbility trespass;
    HeroVoice voice;

    void Awake()
    {
        health = GetComponent<Health>();
        shooting = GetComponent<WeaponShooting>();
        dash = GetComponent<DashAbility>();
        leap = GetComponent<LeapStrikeAbility>();
        rush = GetComponent<RushAbility>();
        tripleSlash = GetComponent<TripleSlashAbility>();
        block = GetComponent<BlockAbility>();
        mine = GetComponent<MineAbility>();
        trap = GetComponent<TrapAbility>();
        boulder = GetComponent<BoulderAbility>();
        healField = GetComponent<HealFieldAbility>();
        flash = GetComponent<FlashAbility>();
        visor = GetComponent<VisorAbility>();
        hook = GetComponent<HookAbility>();
        scout = GetComponent<ScoutArrowAbility>();
        rapidFire = GetComponent<RapidFireAbility>();
        storm = GetComponent<StormAbility>();
        sleepDart = GetComponent<SleepDartAbility>();
        bioGrenade = GetComponent<BioticGrenadeAbility>();
        nano = GetComponent<NanoBoostAbility>();
        grapple = GetComponent<GrappleAbility>();
        smokeCapsule = GetComponent<SmokeCapsuleAbility>();
        infra = GetComponent<InfraAbility>();
        blink = GetComponent<BlinkAbility>();
        recall = GetComponent<RecallAbility>();
        pulseBomb = GetComponent<PulseBombAbility>();
        bard = GetComponent<BardAbility>();
        sindel = GetComponent<SindelAbility>();
        ezekiel = GetComponent<EzekielAbility>();
        max = GetComponent<MaxAbility>();
        trespass = GetComponent<TrespassAbility>();
        voice = GetComponent<HeroVoice>();
    }

    // Dedova slivovice (nesmrtelnost z balicku): konec v case serveru - vidi ji vsichni (zlata aura), HUD,
    // killcam i POTG (i u botu). Nastavuje server pri sebrani.
    public NetworkVariable<double> slivoviceEnd = new NetworkVariable<double>(0);

    public float SlivoviceRemaining
    {
        get
        {
            var network = NetworkManager;
            if (network == null || !IsSpawned) return 0f;
            return Mathf.Max(0f, (float)(slivoviceEnd.Value - network.ServerTime.Time));
        }
    }

    public void ServerSlivovice(float seconds)
    {
        if (!IsServer) return;
        slivoviceEnd.Value = NetworkManager.ServerTime.Time + seconds;
    }

    bool slivoviceShown;

    void UpdateSlivoviceAura()
    {
        bool on = SlivoviceRemaining > 0f && health != null && health.currentHealth.Value > 0f;
        if (on == slivoviceShown) return;
        slivoviceShown = on;
        SlivoviceAura.Set(transform, on);
    }

    // Vsechny postavy ve hre (hraci i boti, spawnute v siti) - MatchManager.PlayerSlots je prochazi misto
    // FindObjectsByType (ten prohledaval celou scenu, ~200 tisic objektu, nekolikrat za snimek).
    static readonly System.Collections.Generic.List<PlayerHero> spawnedHeroes = new System.Collections.Generic.List<PlayerHero>();
    public static System.Collections.Generic.IReadOnlyList<PlayerHero> Spawned => spawnedHeroes;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetSpawnedHeroes() => spawnedHeroes.Clear();

    public override void OnDestroy()
    {
        spawnedHeroes.Remove(this);   // (pojistka, kdyby objekt zanikl bez OnNetworkDespawn)
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        if (!spawnedHeroes.Contains(this)) spawnedHeroes.Add(this);
        heroId.OnValueChanged += OnHeroChanged;
        ultCharge.OnValueChanged += OnUltChargeChanged;
        isHidden.OnValueChanged += OnHiddenChanged;
        boosted.OnValueChanged += OnBoostedChanged;
        if (boosted.Value)
            OnBoostedChanged(false, true);
        health.OnDeath += OnDeath;
        health.currentHealth.OnValueChanged += OnHealthChanged;

        if (IsServer && MatchManager.Instance != null && !MatchManager.Instance.IsLobby)
            joining.Value = true;

        if (heroId.Value >= 0)
            Apply(heroId.Value);

        if (BotBrain.IsLocalHuman(this))
        {
            SetNameServerRpc(PreferredName);
            RequestHeroServerRpc(PreferredHero);
            HeadshotSound.Preload();
        }
    }

    public override void OnNetworkDespawn()
    {
        spawnedHeroes.Remove(this);
        heroId.OnValueChanged -= OnHeroChanged;
        ultCharge.OnValueChanged -= OnUltChargeChanged;
        isHidden.OnValueChanged -= OnHiddenChanged;
        boosted.OnValueChanged -= OnBoostedChanged;
        NanoAura.Set(transform, false);
        health.OnDeath -= OnDeath;
        health.currentHealth.OnValueChanged -= OnHealthChanged;
    }

    public void SelectHero(int index)
    {
        PreferredHero = index;
        if (IsOwner && IsSpawned)
            RequestHeroServerRpc(index);
    }

    // Vlastnik: dokud si vybira, stoji vysoko nad mapou; po vstupu do hry se objevi na spawnu sveho tymu.
    void Update()
    {
        using var perfScope = PerfMarkers.PlayerHeroLogic.Auto();
        UpdateSlivoviceAura();
        if (IsServer && IsSpawned)
        {
            ServerCheckFall();

            if (revealed.Value && Time.time >= revealUntil)
                revealed.Value = false;

            if (boosted.Value && (Time.time >= boostUntil || health.currentHealth.Value <= 0f))
                boosted.Value = false;
        }

        // Server: ultimatka se pomalu nabiji i sama (jen zivemu hraci behem zapasu).
        if (IsServer && IsSpawned && UsesUltCharge && !joining.Value && health.currentHealth.Value > 0f && ultCharge.Value < UltCost)
            ServerAddUltCharge(UltPassivePerSecond * Time.deltaTime);

        if (!IsOwner || !IsSpawned) return;

        TickIdleLines();

        if (joining.Value && !parked)
        {
            parked = true;
            MoveTo(new Vector3(OwnerClientId * 6f, 400f, 0f));
        }
        else if (!joining.Value && parked)
        {
            parked = false;
            var respawn = GetComponent<PlayerRespawn>();
            if (respawn != null)
                respawn.ResetToSpawn();
        }
        else if (parked && transform.position.y < 350f)
        {
            // Nekdo jiny hrace presunul (reset kola): vratit zpet mimo mapu.
            MoveTo(new Vector3(OwnerClientId * 6f, 400f, 0f));
        }
    }

    void MoveTo(Vector3 position)
    {
        var body = GetComponent<CharacterController>();
        if (body != null) body.enabled = false;
        transform.position = position;
        if (body != null) body.enabled = true;
    }

    // Tlacitko "Vstoupit do hry" v lobby.
    public void ConfirmJoin()
    {
        if (IsOwner && IsSpawned && joining.Value)
            ConfirmJoinServerRpc();
    }

    [ServerRpc]
    void ConfirmJoinServerRpc()
    {
        if (!joining.Value) return;

        joining.Value = false;
        health.ResetHealth();
    }

    // Vola MatchManager pri startu / restartu zapasu a navratu do lobby: vsichni jsou zase normalne ve hre.
    public void ServerClearJoining()
    {
        if (IsServer && joining.Value)
            joining.Value = false;
    }

    [ServerRpc]
    void SetNameServerRpc(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            name = $"Hráč {OwnerClientId}";

        if (name.Length > 20)
            name = name.Substring(0, 20);

        playerName.Value = new FixedString32Bytes(name);
    }

    // ---------------- kazdy hrdina jen jednou v tymu ----------------

    int TeamIndex
    {
        get
        {
            var t = GetComponent<PlayerTeam>();
            return t != null ? t.teamId.Value : 0;
        }
    }

    // Kdo v tymu 'team' uz hraje hrdinu 'heroIndex' (krome 'except'); null = volny.
    public static PlayerHero TeamHolder(int heroIndex, int team, PlayerHero except)
    {
        foreach (var p in FindObjectsByType<PlayerHero>())
        {
            if (p == null || p == except || !p.IsSpawned || p.heroId.Value != heroIndex) continue;
            var t = p.GetComponent<PlayerTeam>();
            if (t != null && t.teamId.Value == team) return p;
        }
        return null;
    }

    public static bool TakenInTeam(int heroIndex, int team, PlayerHero except) => TeamHolder(heroIndex, team, except) != null;

    // Volny hrdina pro tym: 'preferred', kdyz je volny, jinak prvni volny (kdyz jsou obsazeni vsichni, -1).
    public static int FreeHero(int team, int preferred, PlayerHero except)
    {
        if (HeroRegistry.Get(preferred) != null && !TakenInTeam(preferred, team, except)) return preferred;
        for (int i = 0; i < HeroRegistry.All.Length; i++)
            if (!TakenInTeam(i, team, except)) return i;
        return -1;
    }

    // (server) Po zmene tymu: kdyz ma hrdinu, ktereho uz novy tym ma, dostane volneho.
    public void ServerEnsureUniqueHero()
    {
        if (!IsServer || heroId.Value < 0 || !TakenInTeam(heroId.Value, TeamIndex, this)) return;
        int free = FreeHero(TeamIndex, heroId.Value, this);
        if (free >= 0) heroId.Value = free;
    }

    // Zmena hrdiny behem zapasu (F1): skore zustava, nabiti ultimatky se nuluje, hrac se objevi na zakladne.
    public void SwapHero(int index)
    {
        if (IsOwner && IsSpawned)
            SwapHeroServerRpc(index);
    }

    [ServerRpc]
    void SwapHeroServerRpc(int index)
    {
        var match = MatchManager.Instance;
        if (match == null || match.IsLobby || match.IsOver || joining.Value) return;
        if (HeroRegistry.Get(index) == null || index == heroId.Value) return;
        if (match.RandomHeroes) return;   // nahodni hrdinove: menit nejde
        if (TakenInTeam(index, TeamIndex, this)) return;   // toho uz ma nekdo z tymu

        // Zivy hrac musi stat na zakladne sveho tymu (mrtvy ceka na oziveni, ten muze).
        var team = GetComponent<PlayerTeam>();
        bool alive = health.currentHealth.Value > 0f;
        if (alive && team != null && !SpawnZone.Contains(team.teamId.Value, transform.position)) return;

        // Zmena hodnoty spusti Apply u vsech (zbran, schopnosti, model; zivemu hraci plne zdravi noveho hrdiny).
        heroId.Value = index;
        ultCharge.Value = 0f;

        // Mrtvy hrac se ozivi beznym zpusobem uz jako novy hrdina (spawn hlasku rekne pri oziveni).
        if (health.currentHealth.Value > 0f)
        {
            SwapDoneClientRpc();
            Say(VoiceKind.Spawn);   // Apply uz probehlo, takze mluvi novy hrdina
        }
    }

    [ClientRpc]
    void SwapDoneClientRpc()
    {
        if (!IsOwner) return;

        var respawn = GetComponent<PlayerRespawn>();
        if (respawn != null)
            respawn.ResetToSpawn();
    }

    [ServerRpc]
    void RequestHeroServerRpc(int index)
    {
        // Behem zapasu se hrdina menit nedá (jen prvni vyber pri pripojeni).
        bool alreadyChosen = heroId.Value >= 0;
        if (alreadyChosen && !joining.Value && MatchManager.Instance != null && !MatchManager.Instance.IsLobby)
            return;

        if (HeroRegistry.Get(index) == null)
            index = 0;

        // kazdy hrdina jen jednou v tymu: obsazeny se nevybere (prvni vyber dostane volneho)
        if (TakenInTeam(index, TeamIndex, this))
        {
            if (alreadyChosen) return;
            int free = FreeHero(TeamIndex, index, this);
            if (free < 0) free = index;   // (vic hracu nez hrdinu)
            index = free;
        }

        heroId.Value = index;
    }

    void OnHeroChanged(int previous, int current)
    {
        Apply(current);
    }

    void Apply(int index)
    {
        var definition = HeroRegistry.Get(index);
        if (definition == null) return;

        bool firstTime = Hero == null;
        Hero = definition;

        // Mrtvemu hraci (zmena hrdiny behem cekani na oziveni) se zdravi nevraci, to udela az oziveni.
        health.maxHealth = definition.maxHealth;
        // (snizeni zdravi na mensi maximum noveho hrdiny neni zasah - zadna hurt hlaska)
        if (IsServer && (firstTime || health.currentHealth.Value > 0f))
        {
            applyingHero = true;
            health.ResetHealth();
            applyingHero = false;
        }

        var bodyRenderer = GetComponent<Renderer>();
        if (bodyRenderer != null)
            bodyRenderer.material.color = definition.color;

        var visual = GetComponent<CharacterVisual>();
        if (visual == null)
            visual = gameObject.AddComponent<CharacterVisual>();
        visual.SetModel(definition.characterPrefab, definition.tintCharacter ? definition.color : Color.white, definition.animations);
        // ruce z pohledu prvni osoby pro killcam (z pohledu tohoto hrdiny) pripravit dopredu, postupne a mimo boj
        FirstPersonArms.Prewarm(definition.characterPrefab, true);
        HeroVoice.Preload(definition);   // (hlasky na pozadi, at prvni nezastavi hru)

        if (shooting != null)
            shooting.SetWeapon(definition.weapon);

        // Uskok muze byt na Q (puvodne) nebo na Shiftu (Viktor).
        bool dashOnShift = definition.secondaryAbilityKind == AbilityKind.Dash && definition.secondaryAbility != null;
        if (dash != null)
        {
            dash.Configure(dashOnShift ? definition.secondaryAbility : definition.ability, dashOnShift);
            dash.enabled = dashOnShift || definition.abilityKind == AbilityKind.Dash;
        }

        if (healField != null)
        {
            healField.Configure(definition.altAbility);
            healField.enabled = definition.altAbilityKind == AbilityKind.HealField && definition.altAbility != null;
        }

        if (flash != null)
        {
            flash.Configure(definition.rmbAbility);
            flash.enabled = definition.rmbAbilityKind == AbilityKind.Flash && definition.rmbAbility != null;
        }

        if (scout != null)
        {
            scout.Configure(definition.altAbility);
            scout.enabled = definition.altAbilityKind == AbilityKind.ScoutArrow && definition.altAbility != null;
        }

        if (rapidFire != null)
        {
            rapidFire.Configure(definition.rmbAbility);
            rapidFire.enabled = definition.rmbAbilityKind == AbilityKind.RapidFire && definition.rmbAbility != null;
        }

        if (storm != null)
        {
            storm.Configure(definition.ability);
            storm.enabled = definition.abilityKind == AbilityKind.Storm && definition.ability != null;
        }

        if (hook != null)
        {
            hook.Configure(definition.altAbility);
            hook.enabled = definition.altAbilityKind == AbilityKind.Hook && definition.altAbility != null;
        }

        if (visor != null)
        {
            visor.Configure(definition.ability);
            visor.enabled = definition.abilityKind == AbilityKind.Visor && definition.ability != null;
        }

        if (leap != null)
        {
            leap.Configure(definition.ability);
            leap.enabled = definition.abilityKind == AbilityKind.LeapStrike;
        }

        bool hasRush = definition.secondaryAbilityKind == AbilityKind.Rush && definition.secondaryAbility != null;
        if (rush != null)
        {
            rush.Configure(definition.secondaryAbility);
            rush.enabled = hasRush;
        }

        // Trojsek: zakladni utok zbrane s rotaci tri uderu (WeaponDefinition.comboRotation)
        bool hasTripleSlash = definition.weapon != null && definition.weapon.comboRotation;
        bool hasGroundSlam = definition.secondaryAbilityKind == AbilityKind.GroundSlam && definition.secondaryAbility != null;
        if (tripleSlash != null)
        {
            tripleSlash.Configure(hasTripleSlash ? definition.weapon : null);
            tripleSlash.ConfigureSlam(hasGroundSlam ? definition.secondaryAbility : null);
            tripleSlash.enabled = hasTripleSlash || hasGroundSlam;
        }

        if (block != null)
        {
            block.Configure(definition.blockAbility);
            block.ConfigureCounter(definition.blockAbility != null ? definition.counterAbility : null);
            block.enabled = definition.blockAbility != null;
        }

        bool hasMine = definition.secondaryAbilityKind == AbilityKind.Mine && definition.secondaryAbility != null;
        if (mine != null)
        {
            mine.Configure(definition.secondaryAbility);
            mine.enabled = hasMine;
        }

        if (trap != null)
        {
            trap.Configure(definition.altAbility);
            trap.enabled = definition.altAbilityKind == AbilityKind.Trap && definition.altAbility != null;
        }

        if (boulder != null)
        {
            boulder.Configure(definition.ability);
            boulder.enabled = definition.abilityKind == AbilityKind.Boulder && definition.ability != null;
        }

        bool hasSleepDart = definition.secondaryAbilityKind == AbilityKind.SleepDart && definition.secondaryAbility != null;
        if (sleepDart != null)
        {
            sleepDart.Configure(definition.secondaryAbility);
            sleepDart.enabled = hasSleepDart;
        }

        if (bioGrenade != null)
        {
            bioGrenade.Configure(definition.altAbility);
            bioGrenade.enabled = definition.altAbilityKind == AbilityKind.BioticGrenade && definition.altAbility != null;
        }

        if (nano != null)
        {
            nano.Configure(definition.ability);
            nano.enabled = definition.abilityKind == AbilityKind.NanoBoost && definition.ability != null;
        }

        bool hasGrapple = definition.secondaryAbilityKind == AbilityKind.Grapple && definition.secondaryAbility != null;
        if (grapple != null)
        {
            grapple.Configure(definition.secondaryAbility);
            grapple.enabled = hasGrapple;
        }

        if (smokeCapsule != null)
        {
            smokeCapsule.Configure(definition.altAbility, visual);
            smokeCapsule.enabled = definition.altAbilityKind == AbilityKind.SmokeCapsule && definition.altAbility != null;
        }

        if (infra != null)
        {
            infra.Configure(definition.ability);
            infra.enabled = definition.abilityKind == AbilityKind.Infra && definition.ability != null;
        }

        bool hasBlink = definition.secondaryAbilityKind == AbilityKind.Blink && definition.secondaryAbility != null;
        if (blink != null)
        {
            blink.Configure(definition.secondaryAbility);
            blink.enabled = hasBlink;
        }

        if (recall != null)
        {
            recall.Configure(definition.altAbility);
            recall.enabled = definition.altAbilityKind == AbilityKind.Recall && definition.altAbility != null;
        }

        if (pulseBomb != null)
        {
            pulseBomb.Configure(definition.ability);
            pulseBomb.enabled = definition.abilityKind == AbilityKind.PulseBomb && definition.ability != null;
        }

        bool hasBard = definition.secondaryAbilityKind == AbilityKind.Crossfade && definition.secondaryAbility != null;
        if (bard != null)
        {
            bard.Configure(hasBard ? definition.secondaryAbility : null,
                definition.altAbilityKind == AbilityKind.Amp ? definition.altAbility : null,
                definition.abilityKind == AbilityKind.Concert ? definition.ability : null,
                definition.rmbAbilityKind == AbilityKind.Soundwave ? definition.rmbAbility : null);
            bard.enabled = hasBard;
        }

        bool hasSindelLeap = definition.secondaryAbilityKind == AbilityKind.RighteousLeap && definition.secondaryAbility != null;
        bool hasSindelGrenade = definition.altAbilityKind == AbilityKind.HolyGrenade && definition.altAbility != null;
        if (sindel != null)
        {
            bool hasSayWhat = definition.rmbAbilityKind == AbilityKind.SayWhat && definition.rmbAbility != null;
            sindel.Configure(hasSindelLeap ? definition.secondaryAbility : null, hasSindelGrenade ? definition.altAbility : null,
                hasSayWhat ? definition.rmbAbility : null);
            sindel.enabled = hasSindelLeap || hasSindelGrenade || hasSayWhat;
        }

        if (ezekiel != null)
        {
            ezekiel.Configure(definition.ability);
            ezekiel.enabled = definition.abilityKind == AbilityKind.Ezekiel && definition.ability != null;
        }

        bool hasMaxReap = definition.secondaryAbilityKind == AbilityKind.MaxReap && definition.secondaryAbility != null;
        bool hasMaxStep = definition.altAbilityKind == AbilityKind.ShadowStep && definition.altAbility != null;
        bool hasMaxSlash = definition.rmbAbilityKind == AbilityKind.MaxSlash && definition.rmbAbility != null;
        if (max != null)
        {
            max.Configure(hasMaxReap ? definition.secondaryAbility : null, hasMaxStep ? definition.altAbility : null,
                hasMaxSlash ? definition.rmbAbility : null);
            max.enabled = hasMaxReap || hasMaxStep || hasMaxSlash;
        }

        if (trespass != null)
        {
            trespass.Configure(definition.ability);
            trespass.enabled = definition.abilityKind == AbilityKind.Trespass && definition.ability != null;
        }

        var controller = GetComponent<FirstPersonController>();
        if (controller != null)
        {
            controller.GrappleAirControl = hasGrapple;
            controller.ShiftReserved = hasMaxReap || hasRush || hasGroundSlam || hasMine || dashOnShift || hasSleepDart || hasGrapple || hasBlink || hasBard || hasSindelLeap;
            controller.DoubleJump = definition.doubleJump;
            controller.HeroSpeedScale = Mathf.Max(0.5f, definition.moveSpeed);
            controller.LedgeClimb = definition.ledgeClimb;
            controller.WallRide = hasBard;
        }

        if (firstTime)
        {
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Spawn, transform.position, 0.5f);
            // Spawn hlaska jen v rozbehnutem zapase (v lobby ne; na startu zapasu ji spusti MatchManager).
            var match = MatchManager.Instance;
            if (IsServer && match != null && !match.IsLobby && !match.IsOver)
                Say(VoiceKind.Spawn);
        }
    }

    public struct AbilitySlot
    {
        public string key;
        public AbilityDefinition ability;
        public float remaining;   // zbyvajici cooldown v sekundach
        public bool active;       // schopnost prave bezi
        public float charge;      // 0-1 u schopnosti s barem (blok), jinak -1
        public int count;         // pocet naboju (naloz), 0 = nezobrazovat
        public float recharge;    // za kolik s pribude dalsi naboj, i kdyz jeste nejaky zbyva (0 = nezobrazovat)
        public bool fullOnly;     // schopnost jde pouzit az pri plnem nabiti (ultimatka)
    }

    // Slot ultimatky: bud nabijena hrou (procenta), nebo na cooldown.
    AbilitySlot UltSlot(float cooldownRemaining, bool active)
    {
        return UsesUltCharge
            ? new AbilitySlot { key = "Q", ability = Hero.ability, remaining = 0f, active = active, charge = UltFraction, fullOnly = true }
            : new AbilitySlot { key = "Q", ability = Hero.ability, remaining = cooldownRemaining, active = active, charge = -1f };
    }

    // Schopnosti hrdiny pro HUD, v poradi zprava doleva (ultimatni na Q prvni).
    public void GetAbilitySlots(System.Collections.Generic.List<AbilitySlot> slots)
    {
        slots.Clear();
        if (Hero == null) return;

        if (Hero.abilityKind == AbilityKind.LeapStrike && leap != null && Hero.ability != null)
            slots.Add(UltSlot(leap.CooldownRemaining, leap.IsActive));
        else if (Hero.abilityKind == AbilityKind.Dash && dash != null && Hero.ability != null)
            slots.Add(new AbilitySlot { key = "Q", ability = Hero.ability, remaining = dash.CooldownRemaining, active = dash.IsActive, charge = -1f });
        else if (Hero.abilityKind == AbilityKind.Boulder && boulder != null && Hero.ability != null)
            slots.Add(UltSlot(boulder.CooldownRemaining, boulder.IsActive));

        else if (Hero.abilityKind == AbilityKind.Visor && visor != null && Hero.ability != null)
            slots.Add(UltSlot(visor.CooldownRemaining, visor.IsActive));

        else if (Hero.abilityKind == AbilityKind.Storm && storm != null && Hero.ability != null)
            slots.Add(UltSlot(storm.CooldownRemaining, false));

        else if (Hero.abilityKind == AbilityKind.NanoBoost && nano != null && Hero.ability != null)
            slots.Add(UltSlot(nano.CooldownRemaining, false));

        else if (Hero.abilityKind == AbilityKind.Infra && infra != null && Hero.ability != null)
            slots.Add(UltSlot(infra.CooldownRemaining, infra.IsActive));

        else if (Hero.abilityKind == AbilityKind.PulseBomb && pulseBomb != null && Hero.ability != null)
            slots.Add(UltSlot(pulseBomb.CooldownRemaining, false));

        else if (Hero.abilityKind == AbilityKind.Concert && bard != null && Hero.ability != null)
            slots.Add(UltSlot(bard.UltRemaining, false));

        else if (Hero.abilityKind == AbilityKind.Ezekiel && ezekiel != null && Hero.ability != null)
            slots.Add(UltSlot(ezekiel.CooldownRemaining, ezekiel.IsCasting));

        else if (Hero.abilityKind == AbilityKind.Trespass && trespass != null && Hero.ability != null)
            slots.Add(UltSlot(trespass.CooldownRemaining, trespass.IsActive));

        if (Hero.rmbAbilityKind == AbilityKind.MaxSlash && max != null && Hero.rmbAbility != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.rmbAbility, remaining = max.SlashRemaining, active = false, charge = -1f });
        if (Hero.altAbilityKind == AbilityKind.ShadowStep && max != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = max.StepRemaining, active = false, charge = -1f });
        if (Hero.secondaryAbilityKind == AbilityKind.MaxReap && max != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = max.ReapRemaining, active = max.Busy, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.HolyGrenade && sindel != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = sindel.GrenadeRemaining, active = false, charge = -1f });

        if (Hero.rmbAbilityKind == AbilityKind.SayWhat && sindel != null && Hero.rmbAbility != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.rmbAbility, remaining = sindel.SayWhatRemaining, active = false, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.RighteousLeap && sindel != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = sindel.LeapRemaining, active = false, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.Amp && bard != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = bard.AmpRemaining, active = bard.Amped, charge = -1f });

        if (Hero.rmbAbilityKind == AbilityKind.Soundwave && bard != null && Hero.rmbAbility != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.rmbAbility, remaining = bard.WaveRemaining, active = false, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.Crossfade && bard != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = bard.ToggleRemaining, active = bard.SpeedMode, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.Recall && recall != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = recall.CooldownRemaining, active = recall.IsActive, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.Blink && blink != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = blink.CooldownRemaining, active = false, charge = -1f, count = blink.Charges,
                recharge = blink.Charges > 0 ? blink.RechargeRemaining : 0f });

        if (Hero.altAbilityKind == AbilityKind.SmokeCapsule && smokeCapsule != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = smokeCapsule.CooldownRemaining, active = false, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.Grapple && grapple != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = grapple.CooldownRemaining, active = false, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.BioticGrenade && bioGrenade != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = bioGrenade.CooldownRemaining, active = false, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.SleepDart && sleepDart != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = sleepDart.CooldownRemaining, active = false, charge = -1f });

        if (Hero.rmbAbilityKind == AbilityKind.RapidFire && rapidFire != null && Hero.rmbAbility != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.rmbAbility, remaining = rapidFire.CooldownRemaining, active = rapidFire.IsActive, charge = -1f, count = rapidFire.ShotsLeft });

        if (Hero.altAbilityKind == AbilityKind.ScoutArrow && scout != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = scout.CooldownRemaining, active = scout.IsActive, charge = -1f });

        if (Hero.rmbAbilityKind == AbilityKind.Flash && flash != null && Hero.rmbAbility != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.rmbAbility, remaining = flash.CooldownRemaining, active = false, charge = -1f, count = flash.MaxCharges > 1 ? flash.Charges : 0,
                recharge = flash.Charges > 0 ? flash.RechargeRemaining : 0f });

        if (Hero.altAbilityKind == AbilityKind.HealField && healField != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = healField.CooldownRemaining, active = healField.IsActive, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.Dash && dash != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = dash.CooldownRemaining, active = dash.IsActive, charge = -1f });

        if (Hero.blockAbility != null && block != null)
            slots.Add(new AbilitySlot { key = "PTM", ability = Hero.blockAbility, remaining = 0f, active = block.IsBlocking, charge = block.Fraction });
        if (Hero.blockAbility != null && Hero.counterAbility != null && block != null)
            // Odveta: bar = hnev (pod minimem jako nepripravena), svitit = ted jde vratit ranu
            slots.Add(new AbilitySlot { key = "LTM", ability = Hero.counterAbility, remaining = block.CounterCooldownRemaining, active = block.CounterWindow,
                charge = block.CounterReady ? block.Rage / BlockAbility.MaxRage : Mathf.Min(0.01f, block.Rage / BlockAbility.MaxRage),
                count = Mathf.RoundToInt(block.Rage) });   // cislo = kolik hnevu je v sekyrkach

        if (Hero.secondaryAbilityKind == AbilityKind.Rush && rush != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = rush.CooldownRemaining, active = rush.IsActive, charge = -1f, count = rush.HasSeveralCharges ? rush.Charges : 0 });

        if (Hero.secondaryAbilityKind == AbilityKind.GroundSlam && tripleSlash != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = tripleSlash.SlamRemaining, active = tripleSlash.Slamming, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.Hook && hook != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = hook.CooldownRemaining, active = hook.IsActive, charge = -1f });

        if (Hero.altAbilityKind == AbilityKind.Trap && trap != null && Hero.altAbility != null)
            slots.Add(new AbilitySlot { key = "E", ability = Hero.altAbility, remaining = trap.CooldownRemaining, active = false, charge = -1f });

        if (Hero.secondaryAbilityKind == AbilityKind.Mine && mine != null && Hero.secondaryAbility != null)
            slots.Add(new AbilitySlot { key = "SHIFT", ability = Hero.secondaryAbility, remaining = mine.CooldownRemaining, active = mine.IsActive && mine.Charges > 0, charge = -1f, count = mine.Charges });
    }

    public string AbilityStatus()
    {
        if (Hero == null) return "";

        string primary = StatusOf(Hero.abilityKind);
        string secondary = StatusOf(Hero.secondaryAbilityKind);
        if (primary.Length > 0 && secondary.Length > 0)
            return primary + "    " + secondary;

        return primary.Length > 0 ? primary : secondary;
    }

    string StatusOf(AbilityKind kind)
    {
        switch (kind)
        {
            case AbilityKind.Dash: return dash != null ? dash.StatusText() : "";
            case AbilityKind.LeapStrike: return leap != null ? leap.StatusText() : "";
            case AbilityKind.Rush: return rush != null ? rush.StatusText() : "";
            default: return "";
        }
    }

    float nextHurtSound;
    bool applyingHero;

    // Zvuk zasahu slysi vsichni v okoli (ne casteji nez jednou za chvili, aby prubezne poskozeni nedrncelo).
    void OnHealthChanged(float previous, float current)
    {
        if (current >= previous - 0.01f || current <= 0f || Time.time < nextHurtSound || applyingHero) return;

        // Zmena hrdiny na nekoho s mensim maximem zdravi: zdravi spadne na plne nove maximum - to neni zasah.
        var heroNow = HeroRegistry.Get(heroId.Value);
        if (heroNow != null && current >= heroNow.maxHealth - 0.01f) return;

        // Bez nahravek: kratky generovany zvuk zasahu u vsech. S nahravkami: hlaska nejvys jednou za par sekund.
        if (!HeroVoice.HasLines(Hero, VoiceKind.Hurt, 0))
        {
            nextHurtSound = Time.time + 0.35f;
            ProceduralSfx.PlayForActor(this, ProceduralSfx.Hurt, transform.position, 0.7f);
        }
        else if (IsServer)
        {
            nextHurtSound = Time.time + 3f;
            Say(VoiceKind.Hurt);
        }
    }

    // ---------------- hlasky ----------------

    // Prehraje hlasku u vsech hracu (nahodny vyber dela server). Volat na serveru nebo na vlastnikovi hrace.
    // phase > 0: konkretni faze schopnosti (nahravka step_<phase>), jinak nahodna hlaska.
    public void Say(VoiceKind kind, int slot = 0, int phase = 0)
    {
        if (!IsSpawned || !HeroVoice.HasLines(Hero, kind, slot)) return;

        if (IsServer)
            SayClientRpc((int)kind, slot, PickFor(kind, slot, phase));
        else if (IsOwner)
            SayServerRpc((int)kind, slot, phase);
    }

    // Veta z rozhovoru dvou hrdinu (MatchManagerBanter): nahravka Resources/Banter/<slozka>, poradi 'index'.
    [ClientRpc]
    public void SayBanterClientRpc(string folder, int index, int priority) => PlayFolderLine(folder, index, priority);

    // Hlaska jen pro vlastnika tohoto hrdiny (ostatni ji neslysi) - napr. Honza, kdyz nekdo sklapne jeho past.
    [ClientRpc]
    void SayOwnLineClientRpc(string folder, int index, ClientRpcParams rpcParams = default)
    {
        if (IsOwner) PlayFolderLine(folder, index, HeroVoice.TopLinePriority);   // prebije vse, prerusi ji jen ultimatka
    }

    void PlayFolderLine(string folder, int index, int priority = 3)
    {
        if (voice == null) return;
        var clips = new System.Collections.Generic.List<AudioClip>(Resources.LoadAll<AudioClip>("Banter/" + folder));
        clips.Sort((x, y) => string.CompareOrdinal(x.name, y.name));
        if (index >= 0 && index < clips.Count)
            voice.PlayLine(clips[index], priority);
    }

    // Nahodna hlaska z Resources/Banter/<slozka>. Jen server; prazdna / chybejici slozka = nic.
    // ownerOnly: uslysi ji jen hrac, ktery tohoto hrdinu hraje (bot nikomu) - napr. Honza, kdyz nekdo sklapne jeho past.
    // priority: jak dulezita je (3 = jako rozhovor; 5 = prebije i hlasku ke schopnosti).
    public void ServerSayFolderLine(string folder, bool ownerOnly = false, int priority = 3)
    {
        if (!IsServer) return;
        if (ownerOnly && (isBot.Value || BotBrain.IsBot(gameObject))) return;
        int count = Resources.LoadAll<AudioClip>("Banter/" + folder).Length;
        if (count == 0) return;
        int index = Random.Range(0, count);
        if (ownerOnly)
        {
            var target = new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { OwnerClientId } } };
            SayOwnLineClientRpc(folder, index, target);
            return;
        }
        nextAttackLine = Mathf.Max(nextAttackLine, Time.time + 6f);   // (at hned nenavaze obecna hlaska)
        SayBanterClientRpc(folder, index, priority);
    }

    // Hlaska k utoku (vola server pri zasahu nepritele zbrani): obcas, nejvys jednou za 12-20 s, at to neotravuje.
    float nextAttackLine;

    float nextTargetLine;
    const float TargetLineChance = 0.5f;

    public void ServerAttackLine(PlayerHero target = null)
    {
        // hlaska na konkretniho soupere (MatchManager.TargetLines), napr. Viktor strili na Povu
        if (IsServer && target != null && target.Hero != null && Hero != null && Time.time >= nextTargetLine)
            foreach (var (attacker, victim, folder) in MatchManager.TargetLines)
            {
                if (Hero.name != attacker || target.Hero.name != victim) continue;
                nextTargetLine = Time.time + Random.Range(15f, 25f);
                if (Random.value >= TargetLineChance) break;
                int count = Resources.LoadAll<AudioClip>("Banter/" + folder).Length;
                if (count == 0) break;
                nextAttackLine = Mathf.Max(nextAttackLine, Time.time + 8f);   // (at hned nenavaze obecna hlaska)
                SayBanterClientRpc(folder, Random.Range(0, count), 3);
                return;
            }

        if (!IsServer || Time.time < nextAttackLine || !HeroVoice.HasLines(Hero, VoiceKind.Attack, 0)) return;
        // Neuspesny los zkusi znovu za chvili (driv cekal 12-20 s i bez hlasky -> pri strelbe skoro nemluvil).
        if (Random.value < 0.6f)
        {
            nextAttackLine = Time.time + Random.Range(10f, 16f);
            Say(VoiceKind.Attack);
        }
        else
            nextAttackLine = Time.time + Random.Range(2.5f, 4f);
    }

    // Obcasna hlaska (leceni, headshot, minuti, scope): s pravdepodobnosti 'chance' a nejvys jednou za minGap-maxGap s.
    // Volat na serveru (leceni, headshot, minuti) nebo na vlastnikovi (scope).
    readonly System.Collections.Generic.Dictionary<VoiceKind, float> nextOccasionalLine = new System.Collections.Generic.Dictionary<VoiceKind, float>();

    public void SayOccasionally(VoiceKind kind, float chance, float minGap, float maxGap)
    {
        if (!HeroVoice.HasLines(Hero, kind, 0)) return;
        if (nextOccasionalLine.TryGetValue(kind, out float next) && Time.time < next) return;
        nextOccasionalLine[kind] = Time.time + Random.Range(minGap, maxGap);
        if (Random.value < chance)
            Say(kind);
    }

    // Hlaska ke schopnosti (vola schopnost na vlastnikovi, kdyz se spusti). Viceprazova schopnost posila cislo faze.
    public void SayAbility(AbilityDefinition ability, int phase = 0)
    {
        int slot = HeroVoice.SlotOf(Hero, ability);
        if (slot >= 0)
            Say(VoiceKind.Ability, slot, phase);
    }

    // Zaporne cislo = faze (vsichni prehraji stejnou nahravku), jinak nahodny vyber, ktery nikdy nezopakuje
    // stejnou hlasku dvakrat po sobe (pri dvou nahravkach se tedy pravidelne stridaji). Vola jen server.
    readonly System.Collections.Generic.Dictionary<int, int> lastPick = new System.Collections.Generic.Dictionary<int, int>();

    int PickFor(VoiceKind kind, int slot, int phase)
    {
        if (phase > 0) return -phase;

        int count = HeroVoice.NormalLineCount(Hero, kind, slot);
        if (count <= 1) return Random.Range(0, 100000);

        int key = (int)kind * 10 + slot;
        int pick = lastPick.TryGetValue(key, out int last)
            ? (last + 1 + Random.Range(0, count - 1)) % count
            : Random.Range(0, count);
        lastPick[key] = pick;
        return pick;
    }

    [ServerRpc]
    void SayServerRpc(int kind, int slot, int phase)
    {
        // (vlastnik posila jen schopnosti, oziveni, chuzi... a scope; zasahy a leceni hlasi server sam)
        if (kind < 0 || (kind > (int)VoiceKind.Snare && kind != (int)VoiceKind.Scope && kind != (int)VoiceKind.Miss)) return;
        SayClientRpc(kind, slot, PickFor((VoiceKind)kind, slot, Mathf.Clamp(phase, 0, 9)));
    }

    [ClientRpc]
    void SayClientRpc(int kind, int slot, int pick)
    {
        if (voice != null)
            voice.Play(Hero, (VoiceKind)kind, slot, pick);
    }

    // Nahodna hlaska pri chozeni (vlastnik): jednou za 15-30 s chuze (prvni po 20 s).
    float walkTime;
    float nextIdleLine = 20f;
    Vector3 lastWalkPosition;

    void TickIdleLines()
    {
        Vector3 position = transform.position;
        Vector3 delta = position - lastWalkPosition;
        lastWalkPosition = position;
        delta.y = 0f;

        var match = MatchManager.Instance;
        bool playing = match != null && !match.IsLobby && !match.IsOver && health.currentHealth.Value > 0f;
        float speed = Time.deltaTime > 0f ? delta.magnitude / Time.deltaTime : 0f;
        if (!playing || speed < 1.5f || speed > 30f) return;

        walkTime += Time.deltaTime;
        if (walkTime < nextIdleLine) return;

        walkTime = 0f;
        nextIdleLine = Random.Range(15f, 30f);
        Say(VoiceKind.Idle);
    }

    // ---------------- potvrzeni zasahu (krizek u zamerovace, lebka pri zabiti) ----------------

    // Vola Combat na serveru, kdyz tenhle hrac nekomu zpusobil poskozeni.
    public void ServerNotifyHit(bool kill)
    {
        if (IsServer && IsSpawned)
            HitClientRpc(kill);
    }

    [ClientRpc]
    void HitClientRpc(bool kill)
    {
        if (BotBrain.IsLocalHuman(this))
            HudUI.NotifyHit(kill);
    }

    // Vola Combat na serveru, kdyz tenhle hrac dal nebo dostal zasah do hlavy: zvuk jen jeho pocitaci (botum nic).
    public void ServerPlayHeadshotSound()
    {
        if (!IsServer || !IsSpawned || isBot.Value || BotBrain.IsBot(gameObject)) return;
        var target = new ClientRpcParams { Send = new ClientRpcSendParams { TargetClientIds = new[] { OwnerClientId } } };
        HeadshotSoundClientRpc(target);
    }

    [ClientRpc]
    void HeadshotSoundClientRpc(ClientRpcParams rpcParams = default)
    {
        if (BotBrain.IsLocalHuman(this))
            HeadshotSound.Play();
    }

    void OnBoostedChanged(bool previous, bool current)
    {
        NanoAura.Set(transform, current);
        if (current && BotBrain.IsLocalHuman(this))
            HudUI.NotifyTint(new Color(0.45f, 0.8f, 1f, 0.45f), 0.6f);
    }

    // Pricina smrti bez vraha (auto, pad, kotel...) - nastavuje zdroj tesne pred zabitim; pro kill feed.
    public string ServerDeathCause { get; set; } = "";
    public int ServerKillReportedFrame { get; set; } = -1;

    // Kdyz smrt nikdo nezpusobil (zadne ReportKill v tomhle snimku), ukaze se v kill feedu s pricinou.
    System.Collections.IEnumerator EnvironmentDeathFeed(int frame)
    {
        yield return null;
        var match = MatchManager.Instance;
        if (match != null && !match.IsLobby && ServerKillReportedFrame < frame)
            match.ServerEnvironmentDeath(this, ServerDeathCause);
        ServerDeathCause = "";
    }

    static bool PenalizedDeath(string cause) => cause == "env:fall" || cause == "env:glum" || cause == "env:car";

    void OnDeath()
    {
        if (IsServer) slivoviceEnd.Value = 0;
        ProceduralSfx.PlayForActor(this, ProceduralSfx.Death, transform.position, 0.8f);
        if (IsServer)
        {
            Say(VoiceKind.Death);
            StartCoroutine(EnvironmentDeathFeed(Time.frameCount));
            if (MatchManager.Instance != null) MatchManager.Instance.ServerHeroDied(this);   // nahodny hrdina po smrti

            var match = MatchManager.Instance;
            if (match != null && !match.IsLobby && !match.IsOver)
            {
                deaths.Value++;
                // team deathmatch: smrt sebere hraci jeden kill (ne pod nulu) a s nim i bod tymu
                // (skore tymu = soucet killu jeho hracu) - jen pri hloupe smrti: pad z mapy, Glum, Yaris
                if (match.IsDeathmatchMode && kills.Value > 0 && PenalizedDeath(ServerDeathCause))
                {
                    kills.Value--;
                    var team = GetComponent<PlayerTeam>();
                    if (team != null) match.AddScore(team.teamId.Value, -1);
                }
            }
        }

        if (IsServer && Hero != null && Hero.deathGrenades > 0)
            StartCoroutine(DeathGrenades());
    }

    // Pasivni schopnost (Honza): po smrti z nej vypadnou granaty, ktere za chvili vybuchnou.
    const float DeathGrenadeDelay = 1.1f;

    System.Collections.IEnumerator DeathGrenades()
    {
        var match = MatchManager.Instance;
        if (match != null && (match.IsOver || match.IsLobby)) yield break;

        int count = Mathf.Clamp(Hero.deathGrenades, 1, 8);
        Vector3 body = transform.position;
        var points = new Vector3[count];
        float turn = Random.value * Mathf.PI * 2f;

        for (int i = 0; i < count; i++)
        {
            float angle = turn + i * Mathf.PI * 2f / count;
            Vector3 point = body + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * Random.Range(0.9f, 2.1f);

            // Granat dopadne na zem pod tim mistem (kdyz je v ceste zed, zustane u tela).
            if (Physics.Linecast(body + Vector3.up, point + Vector3.up, ~0, QueryTriggerInteraction.Ignore))
                point = body;
            foreach (var ground in Physics.RaycastAll(point + Vector3.up, Vector3.down, 6f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (ground.collider.GetComponentInParent<NetworkObject>() != null) continue;
                point = ground.point;
                break;
            }

            points[i] = point;
        }

        float radius = Hero.deathGrenadeRadius;
        float damage = Hero.deathGrenadeDamage;
        DeathGrenadesClientRpc(body + Vector3.up, points, radius);

        yield return new WaitForSeconds(DeathGrenadeDelay);

        foreach (var point in points)
            Combat.Explode(gameObject, point + Vector3.up * 0.2f, radius, damage, 0.4f, null, "weapon:explosion");
    }

    [ClientRpc]
    void DeathGrenadesClientRpc(Vector3 from, Vector3[] points, float radius)
    {
        foreach (var point in points)
            DeathGrenadeVisual.Spawn(from, point, DeathGrenadeDelay, radius);
    }

    // Vola server, kdyz tenhle hrac nekoho zabil.
    public void NotifyKill()
    {
        if (!IsServer) return;
        Say(VoiceKind.Kill);
    }
}

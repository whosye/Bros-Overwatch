using System.Collections;
using Unity.Netcode;
using UnityEngine;

public class PlayerRespawn : NetworkBehaviour
{
    public float respawnDelay = 2f;

    CharacterController controller;
    Health health;
    PlayerTeam team;
    FirstPersonController fpc;

    void Awake()
    {
        controller = GetComponent<CharacterController>();
        health = GetComponent<Health>();
        team = GetComponent<PlayerTeam>();
        fpc = GetComponent<FirstPersonController>();
    }

    public override void OnNetworkSpawn()
    {
        if (!IsOwner) return;

        if (TryFindSpawn(out Vector3 spawn))
        {
            transform.position = spawn;
            if (!HasGround(spawn)) HoldUntilGround();
        }
    }

    void OnEnable()
    {
        health.OnDeath += HandleDeath;
    }

    void OnDisable()
    {
        health.OnDeath -= HandleDeath;
    }

    // Doba oziveni po smrti (jako v Overwatchi); killcam se prehraje behem ni.
    public const float RespawnSeconds = 10f;

    // Kdy se ozivi mistni hrac (odpocet na obrazovce); -1 = nezije se na nic.
    public static float LocalRespawnAt = -1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => LocalRespawnAt = -1f;

    void HandleDeath()
    {
        float delay = Mathf.Max(RespawnSeconds, respawnDelay, Killcam.RespawnDelay);
        Invoke(nameof(Respawn), delay);
        if (IsOwner && !BotBrain.IsBot(gameObject))
            LocalRespawnAt = Time.time + delay;
    }

    void Respawn()
    {
        if (MatchManager.Instance != null && MatchManager.Instance.IsOver) return;

        Teleport();
        health.ResetHealth();
        if (IsOwner && !BotBrain.IsBot(gameObject))
            LocalRespawnAt = -1f;
        Debug.Log("Respawn.");

        var hero = GetComponent<PlayerHero>();
        if (hero != null && MatchManager.Instance != null && !MatchManager.Instance.IsLobby)
            hero.Say(VoiceKind.Spawn);
    }

    // Vola MatchManager pri restartu zapasu (na vlastniku hrace).
    public void ResetToSpawn()
    {
        // Mrtvy, ktery na oziveni teprve ceka (napr. presun na dalsi bod): oziveni nerusit - ozivi se uz na novem spawnu.
        // (Driv se oziveni zrusilo a mrtvola zustala lezet na spawnu navzdy.)
        if (health != null && health.currentHealth.Value <= 0f && IsInvoking(nameof(Respawn)))
            return;
        CancelInvoke(nameof(Respawn));
        Teleport();
    }

    void Teleport()
    {
        bool hasSpawn = TryFindSpawn(out Vector3 spawn);
        var pushMatch = MatchManager.Instance;
        if (pushMatch != null && pushMatch.IsPushMode && !pushMatch.IsLobby && IsOwner)
            Debug.Log($"[Tlacenice] Oziveni {name} (tym {team.teamId.Value}, {pushMatch.round.Value}. kolo, strana {MatchManager.PushSide(team.teamId.Value, pushMatch.pushSwapped.Value)}): "
                + (hasSpawn ? $"spawn {spawn:0}" : "zadny spawn"));

        var leap = GetComponent<LeapStrikeAbility>();
        if (leap != null)
            leap.Cancel();

        var rush = GetComponent<RushAbility>();
        if (rush != null)
            rush.Cancel();

        var mine = GetComponent<MineAbility>();
        if (mine != null)
            mine.Cancel();

        var trap = GetComponent<TrapAbility>();
        if (trap != null)
            trap.Cancel();

        var boulder = GetComponent<BoulderAbility>();
        if (boulder != null)
            boulder.Cancel();

        var visor = GetComponent<VisorAbility>();
        if (visor != null)
            visor.Cancel();

        var storm = GetComponent<StormAbility>();
        if (storm != null)
            storm.Cancel();

        var rapidFire = GetComponent<RapidFireAbility>();
        if (rapidFire != null)
            rapidFire.Cancel();

        var ezekiel = GetComponent<EzekielAbility>();
        if (ezekiel != null)
            ezekiel.Cancel();

        var trespass = GetComponent<TrespassAbility>();
        if (trespass != null)
            trespass.Cancel();

        var max = GetComponent<MaxAbility>();
        if (max != null)
            max.CancelShadow();

        controller.enabled = false;
        if (hasSpawn)
            transform.position = spawn;
        controller.enabled = true;

        if (fpc != null)
        {
            fpc.ResetVertical();
            fpc.ClearForces();
            fpc.ForgetSafeGround();
        }

        // pod spawnem zatim neni podlaha (mapa se teprve zapina - pripojeni do bezici hry, prepnuti mapy):
        // drzet postavu na miste, dokud se podlaha neobjevi, at nespadne pod mapu
        if (hasSpawn && !HasGround(spawn)) HoldUntilGround();
    }

    // ---------------- bezpecny spawn ----------------

    Coroutine holding;

    void HoldUntilGround()
    {
        if (holding != null) StopCoroutine(holding);
        holding = StartCoroutine(HoldRoutine());
    }

    IEnumerator HoldRoutine()
    {
        float until = Time.time + 4f;
        while (Time.time < until)
        {
            yield return null;
            if (!TryFindSpawn(out Vector3 spawn)) break;
            controller.enabled = false;
            transform.position = spawn;
            controller.enabled = true;
            if (fpc != null) fpc.ResetVertical();
            if (HasGround(spawn)) break;
        }
        holding = null;
    }

    // Je pod mistem pevna zem (kousek pod nohama)?
    static bool HasGround(Vector3 feet) => GroundBelow(feet, out _);

    // Nejblizsi pevna vodorovna plocha u vysky 'feet' (paprsek z 1,2 m nad ni az 2,8 m pod ni).
    static bool GroundBelow(Vector3 feet, out float y)
    {
        y = feet.y;
        float best = float.MaxValue;
        foreach (var hit in Physics.RaycastAll(feet + Vector3.up * 1.2f, Vector3.down, 4f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.normal.y < 0.6f || hit.collider is CharacterController || hit.collider.GetComponentInParent<PlayerHero>() != null) continue;
            float gap = Mathf.Abs(hit.point.y - feet.y);
            if (gap < best) { best = gap; y = hit.point.y; }
        }
        return best < float.MaxValue;
    }

    // Volno na postavu (krome jinych hracu - ti se rozestoupi)?
    static bool Free(Vector3 feet)
    {
        foreach (var c in Physics.OverlapCapsule(feet + Vector3.up * 0.6f, feet + Vector3.up * 1.5f, 0.42f, ~0, QueryTriggerInteraction.Ignore))
            if (!(c is CharacterController) && c.GetComponentInParent<PlayerHero>() == null) return false;
        // traktor (pri jizde ma vypnute kolize - jeho kvadr nese ridic, ten se vyse nepocita) a Yarisy / obr Tlacenice
        if (Tractor.Instance != null && Tractor.Instance.isActiveAndEnabled && Tractor.Instance.Covers(feet, 0.8f)) return false;
        if (PushRobot.Instance != null && PushRobot.Instance.isActiveAndEnabled && PushRobot.Instance.Occupies(feet, 0.7f)) return false;
        return true;
    }

    // Misto oziveni kousek vedle znacky: postava stoji na podlaze (i kdyz znacka trci kousek do ni nebo visi nad ni)
    // a neni ve zdi - kdyz je misto vedle znacky zablokovane, zkusi se jine smery a nakonec znacka sama.
    static Vector3 SafeSpawn(Vector3 marker, Vector3 offset)
    {
        // (kruh kolem znacky, kdyz je plny - napr. zaparkovany traktor - jeste dva vetsi kruhy, nakonec znacka)
        for (int attempt = 0; attempt <= 18; attempt++)
        {
            float ring = 1f + attempt / 6;
            Vector3 p = marker + (attempt < 18 ? Quaternion.Euler(0f, attempt * 60f + (attempt / 6) * 30f, 0f) * offset * ring : Vector3.zero);
            if (!GroundBelow(p, out float y)) continue;
            p.y = y + 0.05f;
            if (Free(p)) return p;
        }
        Vector3 fallback = marker + offset;
        if (GroundBelow(fallback, out float fy)) fallback.y = fy + 0.05f;
        return fallback;
    }

    // Misto oziveni: v dobyvani bodu u aktualniho bodu (kazdy hrac kousek vedle, at nestoji v sobe),
    // jinak zakladna tymu ze sceny.
    bool TryFindSpawn(out Vector3 position)
    {
        var match = MatchManager.Instance;
        if (match != null && match.TryGetSpawn(team.teamId.Value, out position))
        {
            float angle = NetworkObjectId * 2.4f;
            position = SafeSpawn(position, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 1.4f);
            return true;
        }

        if (MapSpawnPoints.TryGetSpawn(team.teamId.Value, NetworkObjectId, out position))
            return true;

        string spawnPointName = $"SpawnPoint_Team{team.teamId.Value}";
        GameObject spawnPointObject = GameObject.Find(spawnPointName);
        position = spawnPointObject != null ? spawnPointObject.transform.position : Vector3.zero;

        // Kazdy hrac kousek vedle bodu (kruh kolem nej), at se pri startu zapasu neobjevi vsichni v sobe.
        if (spawnPointObject != null)
        {
            float angle = NetworkObjectId * 2.4f;
            position = SafeSpawn(position, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * (1.4f + (NetworkObjectId % 2) * 0.8f));
        }
        return spawnPointObject != null;
    }
}

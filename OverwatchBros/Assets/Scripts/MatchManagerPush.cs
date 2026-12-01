using Unity.Netcode;
using UnityEngine;

// Herni rezim "Tlacenice" (jako Push v Overwatchi 2). Hraje se jen na mape Domasov (Tlacenice) - MapDomasovPush.
//
//  - Trasa (PushRoute): s = 0 u zakladny tymu 0 (modri), s = Length u zakladny tymu 1 (cerveni).
//  - Kazdy tym ma svuj Yaris. Na zacatku stoji oba uprostred trasy a mezi nimi obri Honza (robot, PushRobot).
//    Yaris tymu 0 je na strane tymu 1 a tym 0 ho tlaci k zakladne tymu 1 (s roste); Yaris tymu 1 opacne.
//  - Honza tlaci Yaris tymu, ktery je u nej sam (PushRadius). Oba tymy = sporny, stoji. Nikdo = stoji (Yarisy necouvaji).
//  - Kdyz Honzu prevezme druhy tym, Honza dobehne po trase k jeho Yarisu (PushWalkSpeed) a teprve pak tlaci.
//    Yarisy zustavaji, kde je kdo nechal - postup tymu = jak daleko je jeho Yaris od startu.
//  - Checkpointy (PushRoute.checkpoints, metry od startu Yarisu): poprve dotlaceno = bonusovy cas kola.
//  - Spawn: kazdy tym ma po cele kolo jen svou zakladnu (Spawn_T{strana}_0), checkpointy ho neposouvaji.
//  - Dve kola. Kolo konci po case (prodlouzeni: cas vyprsel a prohravajici tym stoji u Honzy - hraje se dal,
//    dokud neodejde) nebo kdyz nektery Yaris dojede az na konec trasy. Po 1. kole zatmaveni, mezihra a vymena
//    stran (tym 0 je ve 2. kole na zakladne u s = Length a tlaci k s = 0). Vyhrava, kdo za obe kola dotlacil
//    celkem dal (pushFirst = 1. kolo + pushBest = rozehrane kolo).
// Server je autorita: poloha obou Yarisu a Honzy na trase (s), komu Honza patri, stav, postup a checkpointy jsou
// NetworkVariable. Polohu Honzy posila server 5x za s i s rychlosti - klienti mezi tim dopocitavaji (PushRobot).
public partial class MatchManager
{
    public const int ModePush = 2;
    public bool IsPushMode => gameMode.Value == ModePush;
    public bool IsDeathmatchMode => gameMode.Value == ModeDeathmatch;

    // stav Honzy
    public const int PushLocked = 0, PushIdle = 1, PushPushing = 2, PushContested = 3, PushWalking = 4;

    public const float PushSetupSeconds = 15f;
    public const float PushMatchSeconds = 480f;   // vychozi delka (host ji muze zmenit: pushMinutes)
    public const int PushMinMinutes = 2, PushMaxMinutes = 20;
    public const float PushCheckpointBonus = 60f;
    public const float PushRadius = 8f;            // kdo je bliz k Honzovi (nebo k Yarisu, ktery prave tlaci), je "u nej"
    const float PushHeight = 3f;
    public const float PushWalkSpeed = 3f;         // Honza bezi k Yarisu druheho tymu
    public const float PushHealPerSecond = 10f;    // tym, ktery ma Honzu sam pro sebe, se u nej leci (jako u nakladu v OW)
    const float PushHealInterval = 0.5f;
    float nextPushHeal;
    const float PushOvertimeGrace = 1.5f;
    public const float PushIntermissionSeconds = 8f;   // mezihra po 1. kole (po zatmaveni), pak vymena stran
    const float PushBlackAt = 0.5f;                    // prechod je od teto chvile uplne cerny (CaptureTransitionView.Opacity)
    static readonly float[] PushSpeeds = { 0f, 0.9f, 1.05f, 1.2f };   // podle poctu tlacicich (strop 3+)
    // (rozestup Honzy od stredu Yarisu: PushRoute.robotOffset - podle velikosti auta, u vsech stejne ze sceny)

    public NetworkVariable<float> pushCar0 = new NetworkVariable<float>(-1f);   // s Yarisu tymu 0 (-1 = start)
    public NetworkVariable<float> pushCar1 = new NetworkVariable<float>(-1f);   // s Yarisu tymu 1
    public NetworkVariable<float> pushRobot = new NetworkVariable<float>(-1f);  // s Honzy
    public NetworkVariable<float> pushRobotRate = new NetworkVariable<float>(0f); // jak rychle se Honza prave hybe (+ k zakladne tymu 1)
    public NetworkVariable<int> pushOwner = new NetworkVariable<int>(-1);       // komu Honza patri (-1 = nikomu, start)
    public NetworkVariable<int> pushState = new NetworkVariable<int>(PushLocked);
    public NetworkVariable<int> pushers = new NetworkVariable<int>(0);          // u Honzy: tym 0 + 16 * tym 1
    public NetworkVariable<float> pushBest0 = new NetworkVariable<float>(0f);   // jak daleko od startu je Yaris tymu (m)
    public NetworkVariable<float> pushBest1 = new NetworkVariable<float>(0f);
    public NetworkVariable<int> pushCheckpoints0 = new NetworkVariable<int>(0);
    public NetworkVariable<int> pushCheckpoints1 = new NetworkVariable<int>(0);
    // delka kola (min) - nastavuje host v menu nebo v lobby
    public NetworkVariable<int> pushMinutes = new NetworkVariable<int>(Mathf.RoundToInt(PushMatchSeconds / 60f));
    // 2. kolo: tymy si vymenily zakladny. Dotlacene metry z 1. kola se pricitaji k rozehranemu kolu.
    public NetworkVariable<bool> pushSwapped = new NetworkVariable<bool>(false);
    public NetworkVariable<float> pushFirst0 = new NetworkVariable<float>(0f);
    public NetworkVariable<float> pushFirst1 = new NetworkVariable<float>(0f);

    public static int ClampPushMinutes(int minutes) => Mathf.Clamp(minutes, PushMinMinutes, PushMaxMinutes);

    public void SetPushMinutes(int minutes)
    {
        if (IsServer) pushMinutes.Value = ClampPushMinutes(minutes);
    }

    // Kde Honza prave stoji (server - boti).
    public static Vector3 PushRobotPosition { get; private set; }

    // Cil botu: v tlacenici Honza, jinak bod.
    public Vector3 ObjectivePosition => IsPushMode ? PushRobotPosition : pointPosition.Value;

    public int PushersOf(int team) => team == 0 ? pushers.Value & 15 : (pushers.Value >> 4) & 15;
    public float PushBest(int team) => team == 0 ? pushBest0.Value : pushBest1.Value;
    public float PushFirst(int team) => team == 0 ? pushFirst0.Value : pushFirst1.Value;
    // Celkem za zapas (1. kolo + rozehrane kolo) - rozhoduje o vitezi.
    public float PushTotal(int team) => PushFirst(team) + PushBest(team);
    public int PushCheckpointsOf(int team) => team == 0 ? pushCheckpoints0.Value : pushCheckpoints1.Value;
    public int PushOwner => pushOwner.Value;

    // Jsou strany prohozene (2. kolo)? Pri prehravani POTG podle zaznamu, jinak podle zapasu.
    public static bool PushSwapped
    {
        get
        {
            var recorded = ReplayPlayer.RecordedPush;
            if (recorded != null) return recorded.pushSwapped;
            var match = Instance;
            return match != null && match.IsSpawned && match.IsPushMode && match.pushSwapped.Value;
        }
    }

    // Strana trasy tymu: 0 = zakladna u s = 0 (tlaci k s = Length), 1 = zakladna u s = Length. Ve 2. kole prohozene.
    public static int PushSide(int team, bool swapped) => swapped ? 1 - team : team;
    public static int PushSide(int team) => PushSide(team, PushSwapped);

    // Kam tym tlaci svuj Yaris (+1 k s = Length, -1 k s = 0).
    public static int PushDirection(int team, bool swapped) => PushSide(team, swapped) == 0 ? 1 : -1;
    public static int PushDirection(int team) => PushDirection(team, PushSwapped);

    // Start Yarisu tymu a kde stoji Honza, kdyz ho tlaci.
    public static float PushCarStart(PushRoute route, int team, bool swapped) => route.Center + PushDirection(team, swapped) * route.robotOffset;
    public static float PushCarStart(PushRoute route, int team) => PushCarStart(route, team, PushSwapped);
    public static float PushBehind(PushRoute route, int team, float car, bool swapped) => car - PushDirection(team, swapped) * route.robotOffset;

    // Kolik metru muze tym v kole nejvys dotlacit (od startu Yarisu az do cile kola).
    public static float PushMaxReach(PushRoute route, int team, bool swapped)
    {
        float start = PushCarStart(route, team, swapped);
        return PushDirection(team, swapped) > 0 ? route.Length - start : start;
    }

    // Jak daleko je Yaris tymu od startu k cili kola (0..1).
    public float PushProgress(PushRoute route, int team)
    {
        int dir = PushDirection(team);
        float start = PushCarStart(route, team), end = dir > 0 ? route.Length : 0f;
        float total = Mathf.Abs(end - start);
        return total > 0.01f ? Mathf.Clamp01((PushCarOf(route, team) - start) * dir / total) : 0f;
    }

    // Polohy ze sitovych promennych (-1 = start).
    public float PushCarOf(PushRoute route, int team)
    {
        float s = team == 0 ? pushCar0.Value : pushCar1.Value;
        return s < 0f ? PushCarStart(route, team) : s;
    }

    public float PushRobotOf(PushRoute route) => pushRobot.Value < 0f ? route.Center : pushRobot.Value;

    // server
    readonly float[] serverCar = { -1f, -1f };
    float serverRobot = -1f;
    float pushTimer, pushLock, pushOvertimeEmpty, nextRobotSync;
    float pushPhaseTimer;                          // mezihra po 1. kole
    double pushSwapAt = -1, pushTeleportAt = -1;   // vymena stran (za tmy) a presun hracu

    // ---------------- prubeh (server) ----------------

    // Vola ResetRound (vzdy) a zacatek 2. kola (keepSides): Honza a Yarisy zpet na start, postup kola vynulovat.
    // Bez keepSides i novy zapas: strany puvodni, metry z 1. kola pryc.
    void ServerResetPush(bool keepSides = false)
    {
        if (!IsServer) return;
        if (!keepSides)
        {
            pushSwapped.Value = false;
            pushFirst0.Value = 0f;
            pushFirst1.Value = 0f;
            pushSwapAt = pushTeleportAt = -1;
        }
        bool swapped = pushSwapped.Value;
        var route = PushRoute.Active;
        serverCar[0] = route != null ? PushCarStart(route, 0, swapped) : -1f;
        serverCar[1] = route != null ? PushCarStart(route, 1, swapped) : -1f;
        serverRobot = route != null ? route.Center : -1f;
        pushCar0.Value = serverCar[0];
        pushCar1.Value = serverCar[1];
        pushRobot.Value = serverRobot;
        pushRobotRate.Value = 0f;
        pushOwner.Value = -1;
        pushState.Value = PushLocked;
        pushers.Value = 0;
        pushBest0.Value = 0f;
        pushBest1.Value = 0f;
        pushCheckpoints0.Value = 0;
        pushCheckpoints1.Value = 0;
        pushOvertimeEmpty = 0f;
        if (route != null) PushRobotPosition = route.Point(route.Center);
    }

    // Vola ResetRound pri startu zapasu v tlacenici.
    void ServerBeginPushMatch()
    {
        ServerResetPush();
        round.Value = 1;
        roundKind.Value = KindFirst;
        team0Score.Value = 0;
        team1Score.Value = 0;
        ServerStartPushRound(PushSetupSeconds);
    }

    // Kolo zacina odpoctem (Honza spi, tymy stoji na zakladnach). Spawn = zakladna strany, na ktere tym prave je.
    void ServerStartPushRound(float lockSeconds)
    {
        var route = PushRoute.Active;
        pushTimer = ClampPushMinutes(pushMinutes.Value) * 60f;
        pushLock = lockSeconds;
        pushOvertimeEmpty = 0f;
        roundPhase.Value = RoundSetup;
        secondsLeft.Value = Mathf.CeilToInt(pushLock);

        customSpawns = route != null;
        for (int team = 0; team < 2; team++)
            customSpawn[team] = PushSpawn(route, PushSide(team, pushSwapped.Value));

        // Oba tymy chvili stoji ve spawnu (Honza se probouzi) - po presunu na spawn, proto s malym zpozdenim.
        StopCoroutine(nameof(HoldPushTeamsSoon));
        StartCoroutine(nameof(HoldPushTeamsSoon));
    }

    System.Collections.IEnumerator HoldPushTeamsSoon()
    {
        yield return new WaitForSeconds(0.3f);
        if (!IsPushMode || roundPhase.Value != RoundSetup) yield break;
        foreach (var client in PlayerSlots())
        {
            var movement = client.PlayerObject != null ? client.PlayerObject.GetComponent<FirstPersonController>() : null;
            if (movement != null) movement.ServerHold(Mathf.Max(0f, pushLock));
        }
    }

    // Zakladna strany trasy (Spawn_T{strana}_0).
    Vector3 PushSpawn(PushRoute route, int side)
    {
        if (route != null && route.TryGetSpawn(side, 0, out var position)) return position;
        var marker = GameObject.Find($"SpawnPoint_Team{side}");
        return marker != null ? marker.transform.position : Vector3.zero;
    }

    void ServerPushTick()
    {
        if (!IsPushMode || IsLobby || IsOver) return;
        var route = PushRoute.Active;
        if (route == null) return;
        float length = route.Length;
        bool swapped = pushSwapped.Value;
        if (serverRobot < 0f) serverRobot = route.Center;
        for (int t = 0; t < 2; t++) if (serverCar[t] < 0f) serverCar[t] = PushCarStart(route, t, swapped);
        float dt = Time.deltaTime;

        Vector3 robot = route.Point(serverRobot);
        PushRobotPosition = robot;

        // po 1. kole: mezihra a vymena stran
        if (roundPhase.Value == RoundIntermission)
        {
            ServerPushIntermission(dt);
            return;
        }
        if (roundPhase.Value == RoundDone) return;

        // priprava: Honza spi
        if (pushLock > 0f)
        {
            pushLock -= dt;
            SetSeconds(secondsLeft, Mathf.Max(0f, pushLock));
            if (pushLock > 0f) return;
            roundPhase.Value = RoundAttack;
            pushState.Value = PushIdle;
            secondsLeft.Value = Mathf.CeilToInt(pushTimer);
            PushStartedClientRpc(round.Value);
        }

        // kdo je u Honzy (a u Yarisu, ktery prave tlaci)
        int owner = pushOwner.Value;
        bool attached = owner >= 0 && Mathf.Abs(serverRobot - PushBehind(route, owner, serverCar[owner], swapped)) < 0.05f;
        Vector3 car = attached ? route.Point(serverCar[owner]) : robot;
        CountAtRobot(robot, car, out int n0, out int n1);
        int packed = Mathf.Min(n0, 15) + Mathf.Min(n1, 15) * 16;
        if (pushers.Value != packed) pushers.Value = packed;

        int state;
        float rate = 0f;
        if (n0 > 0 && n1 > 0) state = PushContested;
        else if (n0 > 0 || n1 > 0)
        {
            int team = n0 > 0 ? 0 : 1;
            if (owner != team)
            {
                owner = team;
                pushOwner.Value = team;
            }
            int dir = PushDirection(team, swapped);
            float behind = PushBehind(route, team, serverCar[team], swapped);
            if (Mathf.Abs(serverRobot - behind) > 0.05f)
            {
                // Honza bezi po trase k Yarisu tymu, ktery ho prevzal
                state = PushWalking;
                float step = PushWalkSpeed * dt;
                rate = Mathf.Sign(behind - serverRobot) * PushWalkSpeed;
                serverRobot = Mathf.Abs(behind - serverRobot) <= step ? behind : serverRobot + Mathf.Sign(behind - serverRobot) * step;
            }
            else
            {
                state = PushPushing;
                float speed = PushSpeeds[Mathf.Min(team == 0 ? n0 : n1, PushSpeeds.Length - 1)];
                rate = dir * speed;
                serverCar[team] = Mathf.Clamp(serverCar[team] + rate * dt, 0f, length);
                serverRobot = PushBehind(route, team, serverCar[team], swapped);
                SyncCar(team);
            }
        }
        else state = PushIdle;

        if (pushState.Value != state) pushState.Value = state;

        // leceni u Honzy: jen tym, ktery u nej je sam (ne pri sporu)
        if ((state == PushPushing || state == PushWalking) && Time.time >= nextPushHeal)
        {
            nextPushHeal = Time.time + PushHealInterval;
            ServerPushHeal(robot, car, owner, PushHealPerSecond * PushHealInterval);
        }
        if (!Mathf.Approximately(pushRobotRate.Value, rate))
        {
            pushRobotRate.Value = rate;
            pushRobot.Value = serverRobot;
            for (int t = 0; t < 2; t++) ForceSyncCar(t);
            nextRobotSync = Time.time + 0.2f;
        }
        // poloha Honzy 5x za sekundu (klienti mezi tim dopocitavaji podle pushRobotRate)
        if (Time.time >= nextRobotSync && !Mathf.Approximately(pushRobot.Value, serverRobot))
        {
            nextRobotSync = Time.time + 0.2f;
            pushRobot.Value = serverRobot;
        }

        // postup kola (jak daleko od startu je Yaris tymu) a skore = dotlacene metry za cely zapas
        float reach0 = (serverCar[0] - PushCarStart(route, 0, swapped)) * PushDirection(0, swapped);
        float reach1 = (serverCar[1] - PushCarStart(route, 1, swapped)) * PushDirection(1, swapped);
        if (reach0 > pushBest0.Value + 0.05f)
        {
            pushBest0.Value = reach0;
            team0Score.Value = Mathf.FloorToInt(PushTotal(0));
        }
        if (reach1 > pushBest1.Value + 0.05f)
        {
            pushBest1.Value = reach1;
            team1Score.Value = Mathf.FloorToInt(PushTotal(1));
        }
        ServerPushCheckpoints(route, 0, reach0);
        ServerPushCheckpoints(route, 1, reach1);

        // 2. kolo: kdyz druhy tym nedozene ani dotlacenim az do cile, je rozhodnuto - zapas konci hned (v OW eskorte
        // konci 2. kolo, jakmile je vysledek jasny; tady tlaci oba tymy zaroven, rozhoduje soucet z obou kol)
        if (round.Value >= 2)
            for (int t = 0; t < 2; t++)
            {
                int other = 1 - t;
                if (PushTotal(t) <= PushFirst(other) + PushMaxReach(route, other, swapped) + 0.1f) continue;
                for (int k = 0; k < 2; k++) ForceSyncCar(k);
                pushRobot.Value = serverRobot;
                ServerFinishPushRound($"{TeamName(other)} uz nemuze dohnat", "soupeř už nemůže dohnat");
                return;
            }

        // Yaris dotlaceny az na konec trasy = konec kola
        for (int t = 0; t < 2; t++)
        {
            bool atEnd = PushDirection(t, swapped) > 0 ? serverCar[t] >= length - 0.01f : serverCar[t] <= 0.01f;
            if (!atEnd) continue;
            ForceSyncCar(t);
            pushRobot.Value = serverRobot;
            ServerFinishPushRound($"{TeamName(t)} dotlačil Yaris až do základny");
            return;
        }

        // cas a prodlouzeni
        pushTimer -= dt;
        SetSeconds(secondsLeft, Mathf.Max(0f, pushTimer));
        if (pushTimer > 0f) return;

        int leader = PushLeader();
        int loser = leader < 0 ? -1 : 1 - leader;
        bool losingAtRobot = loser < 0 ? n0 + n1 > 0 : (loser == 0 ? n0 : n1) > 0;
        if (losingAtRobot)
        {
            pushOvertimeEmpty = 0f;
            if (roundPhase.Value != RoundOvertime) roundPhase.Value = RoundOvertime;
            return;
        }
        pushOvertimeEmpty += dt;
        if (roundPhase.Value == RoundOvertime && pushOvertimeEmpty < PushOvertimeGrace) return;

        ServerFinishPushRound("čas vypršel");
    }

    // Konec kola: po 1. kole zatmaveni, mezihra a vymena stran; po 2. kole rozhoduje soucet metru z obou kol.
    void ServerFinishPushRound(string reason, string winTitle = null)
    {
        pushRobotRate.Value = 0f;
        pushState.Value = PushLocked;
        pushers.Value = 0;
        if (round.Value <= 1)
        {
            pushFirst0.Value = pushBest0.Value;
            pushFirst1.Value = pushBest1.Value;
            roundPhase.Value = RoundIntermission;
            pushPhaseTimer = CaptureTransitionSeconds + PushIntermissionSeconds;
            SetSeconds(secondsLeft, pushPhaseTimer);
            capturePresentation.Value = new CapturePresentationState { kind = CapturePresentationState.PushRoundOver,
                team = -1, point = 1, next = 2, started = CaptureClock, duration = CaptureTransitionSeconds };
            Debug.Log($"[Tlacenice] Konec 1. kola ({reason}): {TeamName(0)} {pushFirst0.Value:0} m, {TeamName(1)} {pushFirst1.Value:0} m. Nasleduje vymena stran.");
            return;
        }

        string score = $"{TeamName(0)} {PushTotal(0):0} m : {TeamName(1)} {PushTotal(1):0} m za obě kola";
        int leader = PushLeader();
        Debug.Log($"[Tlacenice] Konec 2. kola ({reason}): {score}.");
        if (leader < 0) ServerEndPush(-1, "oba týmy dotlačily stejně daleko", score);
        else ServerEndPush(leader, winTitle ?? "dotlačil Yaris celkem dál", score);
    }

    // Mezihra: zatmaveni po 1. kole + PushIntermissionSeconds, pak dalsi zatmaveni - za tmy se prohodi strany
    // (Yarisy a Honza zpet na start) a po CaptureTeleportDelay se hraci presunou na nove zakladny. Odpocet 2. kola
    // bezi od presunu, prodlouzeny o zbytek zatmaveni (jako po vymene stran v utoku).
    void ServerPushIntermission(float dt)
    {
        if (pushSwapAt < 0)
        {
            pushPhaseTimer -= dt;
            SetSeconds(secondsLeft, pushPhaseTimer);
            if (pushPhaseTimer > 0f) return;
            capturePresentation.Value = new CapturePresentationState { kind = CapturePresentationState.PushSwitch,
                team = -1, point = 2, next = -1, started = CaptureClock, duration = CaptureTransitionSeconds };
            pushSwapAt = CaptureClock + PushBlackAt;
            pushTeleportAt = CaptureClock + CaptureTeleportDelay;
            return;
        }
        if (!pushSwapped.Value && CaptureClock >= pushSwapAt)
        {
            // (o chvili drive nez presun hracu, at maji klienti novou stranu, az se budou presouvat na zakladnu)
            pushSwapped.Value = true;
            round.Value = 2;
            roundKind.Value = KindSecond;
            ServerResetPush(keepSides: true);
        }
        if (CaptureClock < pushTeleportAt) return;

        pushSwapAt = pushTeleportAt = -1;
        ServerResetPickups();
        ServerResetBoiler();
        ServerResetTractor();
        foreach (var client in PlayerSlots())
        {
            var health = client.PlayerObject != null ? client.PlayerObject.GetComponent<Health>() : null;
            if (health != null) health.ResetHealth();
        }
        ServerStartPushRound(PushSetupSeconds + CaptureTransitionSeconds - CaptureTeleportDelay);
        Debug.Log($"[Tlacenice] 2. kolo: strany vymeneny, zakladny {customSpawn[0]:0} (tym 0) a {customSpawn[1]:0} (tym 1).");
        ResetPlayersClientRpc(customSpawns, customSpawn[0], customSpawn[1]);
    }

    // Poloha tlaceneho Yarisu do site 5x za s (klienti ho mezi tim dopocitavaji z polohy Honzy).
    void SyncCar(int team)
    {
        if (Time.time >= nextRobotSync) ForceSyncCar(team);
    }

    void ForceSyncCar(int team)
    {
        var variable = team == 0 ? pushCar0 : pushCar1;
        if (!Mathf.Approximately(variable.Value, serverCar[team])) variable.Value = serverCar[team];
    }

    // Kdo dotlacil za zapas celkem dal (1. kolo + rozehrane kolo; -1 = stejne).
    int PushLeader()
    {
        float diff = PushTotal(0) - PushTotal(1);
        if (Mathf.Abs(diff) < 0.1f) return -1;
        return diff > 0f ? 0 : 1;
    }

    // Checkpoint = bonusovy cas kola (spawn zustava na zakladne).
    void ServerPushCheckpoints(PushRoute route, int team, float reach)
    {
        var reached = team == 0 ? pushCheckpoints0 : pushCheckpoints1;
        while (reached.Value < route.CheckpointCount && reach >= route.checkpoints[reached.Value])
        {
            reached.Value++;
            pushTimer += PushCheckpointBonus;
            Debug.Log($"[Tlacenice] {round.Value}. kolo: checkpoint {reached.Value} tymu {team} ({reach:0} m), +{PushCheckpointBonus:0} s.");
            PushCheckpointClientRpc(team, reached.Value, route.Point(serverCar[team]));
        }
    }

    void ServerEndPush(int winner, string title, string subtitle)
    {
        roundPhase.Value = RoundDone;
        pushRobotRate.Value = 0f;
        pushState.Value = PushIdle;
        PushOverClientRpc(winner, title, subtitle);
        EndMatch(winner);
    }

    // Kdo stoji u Honzy: do PushRadius od usecky Honza - tlaceny Yaris (vodorovne), vyskove do PushHeight.
    void CountAtRobot(Vector3 robot, Vector3 car, out int team0, out int team1)
    {
        team0 = 0;
        team1 = 0;
        foreach (var client in PlayerSlots())
        {
            var player = client.PlayerObject;
            if (player == null) continue;
            var team = player.GetComponent<PlayerTeam>();
            if (!AtRobot(player, robot, car)) continue;

            if (team.teamId.Value == 0) team0++;
            else team1++;
        }
    }

    // Leceni hracu tymu 'team', kteri jsou u Honzy (server).
    void ServerPushHeal(Vector3 robot, Vector3 car, int team, float amount)
    {
        if (team < 0) return;
        foreach (var client in PlayerSlots())
        {
            var player = client.PlayerObject;
            if (player == null) continue;
            var playerTeam = player.GetComponent<PlayerTeam>();
            if (playerTeam == null || playerTeam.teamId.Value != team || !AtRobot(player, robot, car)) continue;
            var health = player.GetComponent<Health>();
            if (health != null && health.currentHealth.Value < health.maxHealth) health.Heal(amount);
        }
    }

    // Je hrac (zivy, ve hre) u Honzy - do PushRadius od usecky Honza - tlaceny Yaris, vyskove do PushHeight (nebo na strese)?
    static bool AtRobot(NetworkObject player, Vector3 robot, Vector3 car)
    {
        {
            var health = player.GetComponent<Health>();
            var hero = player.GetComponent<PlayerHero>();
            var team = player.GetComponent<PlayerTeam>();
            if (health == null || team == null || health.currentHealth.Value <= 0f || (hero != null && hero.IsJoining)) return false;

            Vector3 feet = player.transform.position;
            Vector3 a = new Vector3(robot.x, 0f, robot.z), b = new Vector3(car.x, 0f, car.z), p = new Vector3(feet.x, 0f, feet.z);
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-4f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            if (Vector3.Distance(p, a + ab * t) > PushRadius) return false;
            float groundY = Mathf.Lerp(robot.y, car.y, t);
            // kdo stoji na strese Yarisu (nebo na Honzovi), je u nej taky - i kdyz je vys nez PushHeight
            bool onTop = feet.y > groundY + PushHeight && feet.y < groundY + 8f
                && PushRobot.Instance != null && PushRobot.Instance.Occupies(feet, 0.3f);
            if (feet.y < groundY - 1.5f || (feet.y > groundY + PushHeight && !onTop)) return false;
            return true;
        }
    }

    // ---------------- hlaseni (klienti) ----------------

    // Konec Tlacenice: kazdemu velke VITEZSTVI / PORAZKA (podle jeho tymu), kdo vyhral a proc.
    [ClientRpc]
    void PushOverClientRpc(int winner, string title, string subtitle)
    {
        int local = LocalTeam();
        CaptureUI.Headline(Verdict(winner, local), $"{WinnerLine(winner, local)}  ·  {title}  ·  {subtitle}", VerdictColor(winner, local), 8f);
    }

    [ClientRpc]
    void PushStartedClientRpc(int roundNumber)
    {
        var listener = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
        ProceduralSfx.Play(ProceduralSfx.CaptureUnlock, listener, 1f);
        if (roundNumber <= 1)
            CaptureUI.Headline("HONZA SE PROBUDIL", "stůj u obřího Honzy - tlačí Yaris tvého týmu k základně soupeře", UiKit.Accent);
        else
            CaptureUI.Headline("2. KOLO  ·  HONZA SE PROBUDIL", "strany jsou vyměněné  ·  vyhrává, kdo za obě kola dotlačí celkem dál", UiKit.Accent);
        if (PushRobot.Instance != null) PushRobot.Instance.Say();
    }

    [ClientRpc]
    void PushCheckpointClientRpc(int team, int index, Vector3 position)
    {
        Fx.Sparks(position + Vector3.up, UiKit.TeamColor(team));
        Fx.Sparks(position + Vector3.up * 2f, UiKit.TeamColor(team));
        if (PushRobot.Instance != null)
        {
            PushRobot.Instance.Horn(team);
            PushRobot.Instance.Say();
        }
        CaptureUI.Headline($"CHECKPOINT {index}  ·  {TeamName(team)}",
            $"+{PushCheckpointBonus:0} s do konce kola", UiKit.TeamColor(team));
    }

    // ---------------- texty pro HUD ----------------

    public static string PushObjectiveText(MatchManager match, int myTeam)
    {
        if (myTeam < 0) return "";
        int state = match.pushState.Value;
        if (state == PushLocked || match.roundPhase.Value == RoundOvertime) return "";
        int owner = match.PushOwner;
        if (state == PushContested)
            return "ÚKOL: vyžeň soupeře od Honzy  ·  dokud jsou u něj oba týmy, stojí";
        if (owner == myTeam)
            return state == PushWalking
                ? "ÚKOL: Honza běží k vašemu Yarisu  ·  doprovoď ho a kryj"
                : "ÚKOL: tlač svůj Yaris k základně soupeře  ·  stůj u Honzy, víc vás = rychleji";
        if (owner < 0)
            return "ÚKOL: dojdi k obřímu Honzovi uprostřed - bude tlačit Yaris vašeho týmu";
        return "ÚKOL: převezmi Honzu  ·  stoupni si k němu - až tam soupeř nebude, poběží k vašemu Yarisu";
    }
}

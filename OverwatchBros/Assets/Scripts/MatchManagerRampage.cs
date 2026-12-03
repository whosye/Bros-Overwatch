using Unity.Netcode;
using UnityEngine;

// RAMPAGE (lebka v galerii Grand Theft Domasov v tunelu, jako rampage v GTA): kdo ji sebere, ma 30 s +50 % poskozeni
// a ukol zabit 5 nepratel. Kazde zabiti prodlouzi cas o 5 s. Pet zabiti = "RAMPAGE COMPLETE!": plne zdravi, nabita
// ultimatka a "zlata rampage" - +50 % jeste na zbyly cas + RampageGoldenExtra s, se zlatou aurou a odpoctem v HUD
// (konci i smrti). Kdyz cas dojde nebo zemre, "RAMPAGE FAILED". Hlida server, hlasky posila vsem.
public partial class MatchManager
{
    public const float RampageSeconds = 30f, RampageExtend = 5f, RampageDamage = 1.5f;
    public const int RampageKillsNeeded = 5;
    public const float RampageGoldenExtra = 10f;

    const byte RampageStart = 0, RampageKill = 1, RampageComplete = 2, RampageFailed = 3, RampageGoldenEnd = 4;

    PlayerHero rampageHero;
    float rampageUntil;
    int rampageKills;

    // zlata rampage po splneni (server)
    PlayerHero goldenHero;
    ulong goldenId;
    float goldenUntil;

    public static readonly Color RampageColor = new Color(1f, 0.22f, 0.15f);
    public static readonly Color RampageGoldColor = new Color(1f, 0.82f, 0.2f);

    // Mistni hrac (HUD - BuffUI): do kdy mu rampage bezi.
    public static float LocalRampageUntil;
    // Kdo ma prave rampage (u kazdeho hrace - aura a zaznam pro POTG / killcam); MaxValue = nikdo.
    public static ulong RampageHolderId = ulong.MaxValue;
    // Rampage drzitele je uz splnena (zlata rampage) - zlata aura (i v zaznamu pro POTG / killcam).
    public static bool RampageGolden;
    static ParticleSystem rampageAura;
    static ulong rampageAuraOwner = ulong.MaxValue;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetRampageStatics()
    {
        LocalRampageUntil = 0f;
        RampageHolderId = ulong.MaxValue;
        RampageGolden = false;
        rampageAura = null;
        rampageAuraOwner = ulong.MaxValue;
        rampageVoice = null;
        rampageVoiceLoaded = false;
    }

    // Hlas "RAMPAGE!" po splneni vyzvy (RAMPAGE COMPLETE; Resources/Audio/rampage_announcer): kdo splnil naplno,
    // ostatni slabeji. Pres Fx.PlayGlobal - zaznam ho ma, takze zazni i v POTG / killcamu. Bez souboru zustane puvodni
    // zvuk vitezstvi. Pri sebrani lebky jen kratky zvuk uderu.
    static AudioClip rampageVoice;
    static bool rampageVoiceLoaded;

    static bool PlayRampageVoice(bool local)
    {
        if (!rampageVoiceLoaded)
        {
            rampageVoiceLoaded = true;
            rampageVoice = Resources.Load<AudioClip>("Audio/rampage_announcer");
        }
        if (rampageVoice == null) return false;
        Fx.PlayGlobal(rampageVoice, (local ? 1f : 0.5f) * GameSettings.VoiceVolume);
        return true;
    }

    // Aura kolem hrace s rampage - cervena, po splneni zlata (vidi ji vsichni; vlastnik v 1. osobe ne).
    static void SetRampageAura(NetworkObject player, bool on, Color color = default)
    {
        if (rampageAura != null)
        {
            rampageAura.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            Object.Destroy(rampageAura.gameObject, 2f);
            rampageAura = null;
        }
        rampageAuraOwner = on && player != null ? player.NetworkObjectId : ulong.MaxValue;
        if (!on || player == null || player.IsOwner) return;
        rampageAura = Fx.CreateAura(player.transform, color == default ? RampageColor : color);
        rampageAura.Play();
    }

    // Napis ve hre (jen mistni hrac) a do zaznamu (POTG / killcam ho ukaze, kdyz se prehrava z oci tohoto hrace).
    static void RampageAnnounce(ulong playerId, bool local, string title, string subtitle, Color color, float seconds, bool headline)
    {
        ReplayLog.Announce(playerId, title, subtitle, color, seconds, headline);
        if (!local) return;
        if (headline) CaptureUI.Headline(title, subtitle, color, seconds);
        else CaptureUI.Announce(title, color, seconds);
    }

    // Sebrani lebky (ApplyPickup). Kdyz uz nekdo rampage ma, lebka zustane lezet.
    bool ServerStartRampage(PlayerHero hero)
    {
        if (hero == null || rampageHero != null) return false;
        if (goldenHero == hero) { goldenHero = null; goldenId = 0; }   // (nova rampage prebije zlatou)
        rampageHero = hero;
        rampageKills = 0;
        rampageUntil = Time.time + RampageSeconds;
        hero.ServerDamageBuff(RampageDamage, RampageSeconds);
        RampageClientRpc(hero.NetworkObjectId, RampageStart, RampageSeconds, 0);
        return true;
    }

    // Z ServerPickupTick: konec casu, smrt, konec kola.
    void ServerRampageTick()
    {
        if (goldenHero != null || goldenId != 0)
        {
            var goldenHealth = goldenHero != null ? goldenHero.GetComponent<Health>() : null;
            bool ended = goldenHero == null || !goldenHero.IsSpawned || goldenHealth == null || goldenHealth.currentHealth.Value <= 0f
                || IsLobby || IsOver || Time.time >= goldenUntil;
            if (ended)
            {
                if (goldenHero != null && goldenHero.IsSpawned && goldenHealth != null && goldenHealth.currentHealth.Value <= 0f)
                    goldenHero.ServerClearDamageBuff();   // (smrt: posileni konci se zlatou rampage)
                ulong id = goldenId;
                goldenHero = null;
                goldenId = 0;
                if (IsSpawned) RampageClientRpc(id, RampageGoldenEnd, 0f, 0);
            }
        }
        if (rampageHero == null) return;
        var health = rampageHero.GetComponent<Health>();
        bool gone = !rampageHero.IsSpawned || health == null || health.currentHealth.Value <= 0f;
        if (gone && rampageHero.IsSpawned && health != null) rampageHero.ServerClearDamageBuff();   // (smrt: posileni konci)
        if (gone || IsLobby || IsOver || Time.time >= rampageUntil)
            ServerEndRampage(false);
    }

    // Z ReportKill: zabiti hrace s rampage.
    void ServerRampageOnKill(GameObject killer)
    {
        if (rampageHero == null || killer == null || killer != rampageHero.gameObject) return;
        rampageKills++;
        if (rampageKills >= RampageKillsNeeded)
        {
            var health = rampageHero.GetComponent<Health>();
            if (health != null && !health.HealBlocked) Combat.HealedLine(health, health.Heal(health.maxHealth));
            rampageHero.ServerFillUltCharge();
            // zlata rampage: +50 % na zbyly cas a jeste RampageGoldenExtra s
            float golden = Mathf.Max(0f, rampageUntil - Time.time) + RampageGoldenExtra;
            rampageHero.ServerDamageBuff(RampageDamage, golden);
            goldenHero = rampageHero;
            goldenId = rampageHero.NetworkObjectId;
            goldenUntil = Time.time + golden;
            ServerEndRampage(true, golden);
            return;
        }
        rampageUntil += RampageExtend;
        rampageHero.ServerDamageBuff(RampageDamage, rampageUntil - Time.time);
        RampageClientRpc(rampageHero.NetworkObjectId, RampageKill, rampageUntil - Time.time, rampageKills);
    }

    void ServerEndRampage(bool complete, float golden = 0f)
    {
        if (rampageHero == null) return;
        ulong id = rampageHero.NetworkObjectId;
        int kills = rampageKills;
        rampageHero = null;
        if (IsSpawned) RampageClientRpc(id, complete ? RampageComplete : RampageFailed, golden, kills);
    }

    // Novy zapas / kolo (ServerResetPickups).
    void ServerResetRampage()
    {
        rampageHero = null;
        rampageKills = 0;
        goldenHero = null;
        goldenId = 0;
    }

    [ClientRpc]
    void RampageClientRpc(ulong playerId, byte phase, float remaining, int kills)
    {
        if (ReplayPlayer.Active) return;
        var network = NetworkManager.Singleton;
        if (network == null) return;
        var localPlayer = network != null && network.LocalClient != null ? network.LocalClient.PlayerObject : null;
        bool local = localPlayer != null && localPlayer.NetworkObjectId == playerId;
        string name = "Někdo";
        if (network.SpawnManager.SpawnedObjects.TryGetValue(playerId, out var player))
        {
            var hero = player.GetComponent<PlayerHero>();
            if (hero != null) name = hero.DisplayName;
        }

        var red = RampageColor;
        var gold = RampageGoldColor;
        network.SpawnManager.SpawnedObjects.TryGetValue(playerId, out var holder);
        switch (phase)
        {
            case RampageStart:
                RampageHolderId = playerId;
                RampageGolden = false;
                SetRampageAura(holder, true);
                if (local) LocalRampageUntil = Time.time + remaining;
                else CaptureUI.Announce($"{name} spustil RAMPAGE!", red, 3f);
                RampageAnnounce(playerId, local, "RAMPAGE!", $"Zabij {RampageKillsNeeded} nepřátel  ·  +50 % poškození  ·  každé zabití +{RampageExtend:0} s", red, 3.5f, true);
                if (local) Fx.PlayGlobal(ProceduralSfx.PotgSlowHit, 0.8f);
                break;
            case RampageKill:
                if (local)
                {
                    LocalRampageUntil = Time.time + remaining;
                    Fx.PlayGlobal(ProceduralSfx.CaptureUnlock, 0.7f);
                }
                RampageAnnounce(playerId, local, $"RAMPAGE  {kills}/{RampageKillsNeeded}   +{RampageExtend:0} s", "", red, 2f, false);
                break;
            case RampageComplete:
                // zlata rampage: aura zezlatne, odpocet v HUD bezi dal (konec - RampageGoldenEnd)
                RampageHolderId = playerId;
                RampageGolden = true;
                SetRampageAura(holder, true, gold);
                if (local) LocalRampageUntil = Time.time + remaining;
                else CaptureUI.Announce($"{name}: RAMPAGE COMPLETE!", gold, 3f);
                if (!PlayRampageVoice(local) && local) Fx.PlayGlobal(ProceduralSfx.CaptureWon, 0.9f);
                RampageAnnounce(playerId, local, "RAMPAGE COMPLETE!",
                    $"Plné zdraví  ·  nabitá ultimátka  ·  +50 % poškození ještě {remaining:0} s", gold, 4f, true);
                break;
            case RampageGoldenEnd:
                if (RampageHolderId == playerId) { RampageHolderId = ulong.MaxValue; RampageGolden = false; }
                if (rampageAuraOwner == playerId) SetRampageAura(null, false);
                if (local) LocalRampageUntil = 0f;
                break;
            case RampageFailed:
                RampageHolderId = ulong.MaxValue;
                RampageGolden = false;
                SetRampageAura(null, false);
                if (local) LocalRampageUntil = 0f;
                RampageAnnounce(playerId, local, "RAMPAGE FAILED", $"{kills}/{RampageKillsNeeded} zabití", red, 3f, true);
                break;
        }
    }
}

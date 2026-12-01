using Unity.Profiling;

// Vlastni znacky profileru. Unity bez pripojeneho profileru neuvadi casy jednotlivych skriptu (jen vsechny skripty
// dohromady), proto maji hlavni skripty vlastni znacku. PerfLogger je vypise u zaseku (radek TOP) a kazdou minutu
// v souhrnu (radek MIN). Jen v editoru a vyvojovem buildu - v beznem buildu se volani znacek vubec neprekladaji.
// Vznikaji hned pri spusteni logovani, at je PerfLogger zna uz od zacatku.
public static class PerfMarkers
{
    // jednorazova prace: killcam, POTG, prenos zaznamu
    public static readonly ProfilerMarker ClipSerialize = new ProfilerMarker("Bros.Zaznam.Zabalit");
    public static readonly ProfilerMarker ClipDeserialize = new ProfilerMarker("Bros.Zaznam.Rozbalit");
    public static readonly ProfilerMarker CaptureExtract = new ProfilerMarker("Bros.Zaznam.Vyriznout");
    public static readonly ProfilerMarker ReplayBegin = new ProfilerMarker("Bros.Prehravac.Start");
    public static readonly ProfilerMarker ReplayLookups = new ProfilerMarker("Bros.Prehravac.HledaniZvukuAMaterialu");
    public static readonly ProfilerMarker ReplayObjects = new ProfilerMarker("Bros.Prehravac.Objekty");
    public static readonly ProfilerMarker GhostModel = new ProfilerMarker("Bros.Duch.Model");
    public static readonly ProfilerMarker GhostWeapons = new ProfilerMarker("Bros.Duch.Zbrane");
    public static readonly ProfilerMarker GhostActivate = new ProfilerMarker("Bros.Duch.Zapnuti");
    public static readonly ProfilerMarker GhostVisual = new ProfilerMarker("Bros.Duch.Postava");   // (cast Bros.Hrac.Postava)
    public static readonly ProfilerMarker LiveHide = new ProfilerMarker("Bros.Hrac.Postava.Viditelnost");
    public static readonly ProfilerMarker CharacterGrip = new ProfilerMarker("Bros.Hrac.Postava.Sevreni");   // (prsty kolem zbrane)
    public static readonly ProfilerMarker PsoWarmup = new ProfilerMarker("Bros.Shadery.Predehrati");
    public static readonly ProfilerMarker FpArms = new ProfilerMarker("Bros.RukyZPohledu.Vytvorit");
    public static readonly ProfilerMarker PotgScene = new ProfilerMarker("Bros.Potg.Scenka");

    // kazdy snimek: hraci a boti (soucet za vsechny hrace)
    public static readonly ProfilerMarker BotAi = new ProfilerMarker("Bros.Bot.Rozhodovani");
    public static readonly ProfilerMarker PlayerMovement = new ProfilerMarker("Bros.Hrac.Pohyb");
    public static readonly ProfilerMarker PlayerVisual = new ProfilerMarker("Bros.Hrac.Postava");
    public static readonly ProfilerMarker PlayerWeapons = new ProfilerMarker("Bros.Hrac.ZbraneVRukou");
    public static readonly ProfilerMarker PlayerHeroLogic = new ProfilerMarker("Bros.Hrac.Hrdina");
    public static readonly ProfilerMarker PlayerShooting = new ProfilerMarker("Bros.Hrac.Strelba");
    public static readonly ProfilerMarker PlayerHealth = new ProfilerMarker("Bros.Hrac.Zivoty");
    public static readonly ProfilerMarker PlayerJiggle = new ProfilerMarker("Bros.Hrac.Bricho");
    public static readonly ProfilerMarker PlayerLabels = new ProfilerMarker("Bros.Hrac.Jmenovky");
    public static readonly ProfilerMarker PlayerVoice = new ProfilerMarker("Bros.Hrac.Hlasky");

    // kazdy snimek: hra a svet
    public static readonly ProfilerMarker CaptureRecord = new ProfilerMarker("Bros.Zaznam.Nahravani");
    public static readonly ProfilerMarker Match = new ProfilerMarker("Bros.Zapas");
    public static readonly ProfilerMarker Ui = new ProfilerMarker("Bros.Rozhrani");
    public static readonly ProfilerMarker Effects = new ProfilerMarker("Bros.Efekty");
    public static readonly ProfilerMarker Projectiles = new ProfilerMarker("Bros.Strely.Fyzika");
    public static readonly ProfilerMarker Pickups = new ProfilerMarker("Bros.Balicky");
    public static readonly ProfilerMarker Music = new ProfilerMarker("Bros.Hudba");
    public static readonly ProfilerMarker MapLife = new ProfilerMarker("Bros.Mapa");
    public static readonly ProfilerMarker MapObjects = new ProfilerMarker("Bros.Mapa.Objekty");
    public static readonly ProfilerMarker MapVideo = new ProfilerMarker("Bros.Mapa.Video");
    public static readonly ProfilerMarker Abilities = new ProfilerMarker("Bros.Schopnosti");

    // MatchManager.Update po castech
    public static readonly ProfilerMarker MatchAttack = new ProfilerMarker("Bros.Zapas.Utok");
    public static readonly ProfilerMarker MatchPush = new ProfilerMarker("Bros.Zapas.Tlacenice");
    public static readonly ProfilerMarker MatchPickups = new ProfilerMarker("Bros.Zapas.Balicky");
    public static readonly ProfilerMarker MatchBoiler = new ProfilerMarker("Bros.Zapas.Kotel");
    public static readonly ProfilerMarker MatchTractor = new ProfilerMarker("Bros.Zapas.Traktor");
    public static readonly ProfilerMarker MatchGollum = new ProfilerMarker("Bros.Zapas.Glum");
    public static readonly ProfilerMarker MatchBanter = new ProfilerMarker("Bros.Zapas.Rozhovory");
    public static readonly ProfilerMarker MatchPointView = new ProfilerMarker("Bros.Zapas.BodZobrazeni");
    public static readonly ProfilerMarker MatchRing = new ProfilerMarker("Bros.Zapas.Prsten");
    public static readonly ProfilerMarker MatchRingView = new ProfilerMarker("Bros.Zapas.PrstenZobrazeni");
    public static readonly ProfilerMarker MatchSpawnZone = new ProfilerMarker("Bros.Zapas.Spawny");

    static PerfMarkers() { }

    // Vola PerfLogger pred prvnim hledanim znacek (staticky konstruktor je vytvori).
    public static void Register() => _ = ClipSerialize;
}

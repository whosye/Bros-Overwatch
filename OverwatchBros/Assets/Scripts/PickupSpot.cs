using System.Collections.Generic;
using UnityEngine;

public enum PickupKind
{
    Health,       // lekarnicka: +75 HP (jen zraneny)
    BigHealth,    // velka lekarnicka: plne zdravi (jen zraneny)
    Speed,        // pivo: rychlost
    Power,        // slivovice: posileni (jako Annina ultimatka, kratce)
    Shield,       // stit: docasny stit nad zdravim
    Invulnerable, // dedova slivovice (spiz velke chaty): nesmrtelnost
    Tramal,       // Tramal ve skrince pod diplomem MUDr. Tomaska: plne zdravi + kratce mensi poskozeni
    Carburetor,   // Honzuv karburator: minutu u sebe, s nim jde nastartovat sneznou rolbu u chaty (R)
    Coffee,       // kava z kavovaru: kratsi cooldowny schopnosti + rychlejsi pohyb
    Beer,         // pivo z vycepu: vetsi poskozeni
    Lasagne,      // lasagne: plne zdravi + stit, ktery chvili drzi
    WhitePowder,  // cara bileho prasku na podtacku: kratce o 50 % vetsi poskozeni
    KangarooSkin, // klokani kuze: hned +100 stitu (drzi, dokud ho poskozeni nezbori)
    Ring,         // zlaty prsten na konci tajne jeskyne: hrac ho nese, dokud zije; po jeho smrti se vrati na misto
    Pellets,      // pytel pelet: hrac ho nese, dokud zije; u feederu kotle ho nasype (R) - pristi zatopeni pali vic
    Rampage,      // lebka v galerii Grand Theft Domasov: RAMPAGE (MatchManagerRampage) - +50 % poskozeni, 5 zabiti
}

// Buffy z balicku, ktere zobrazuje HUD mistniho hrace (BuffUI). Nastavuje je MatchManager, kdyz balicek sebere
// mistni hrac (ucinek sam hlida server).
public static class PickupBuffs
{
    public const float InvulnerableSeconds = 10f;
    public static float InvulnerableUntil;

    public const float TramalSeconds = 25f;
    public const float TramalDamageTaken = 0.8f;   // o 20 % mensi poskozeni
    public static float TramalUntil;

    // Kava: cooldowny schopnosti o 30 % kratsi (hlida vlastnik, jako Respin Joker) a o 15 % rychlejsi pohyb.
    public const float CoffeeSeconds = 20f;
    public const float CoffeeCooldownScale = 0.7f;
    public const float CoffeeSpeed = 1.15f;
    public static float CoffeeUntil;

    // Pivo z vycepu: o 15 % vetsi poskozeni (hlida server).
    public const float BeerSeconds = 25f;
    public const float BeerDamage = 1.15f;
    public static float BeerUntil;

    // Lasagne: plne zdravi a stit 100 (overhealth), ktery 15 s drzi naplno.
    public const float LasagneSeconds = 15f;
    public const float LasagneShield = 100f;
    public static float LasagneUntil;

    // Bila latka: 12 s o 50 % vetsi poskozeni (hlida server).
    public const float PowderSeconds = 12f;
    public const float PowderDamage = 1.5f;
    public static float PowderUntil;

    // Klokani kuze: okamzite +100 stitu navic (secte se s dosavadnim, max 200). Nevyprcha - zmizi jen poskozenim nebo smrti.
    public const float KangarooShield = 100f;
    public const float KangarooShieldMax = 200f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        InvulnerableUntil = 0f;
        TramalUntil = 0f;
        CoffeeUntil = 0f;
        BeerUntil = 0f;
        LasagneUntil = 0f;
        PowderUntil = 0f;
    }
}

// Misto s balickem na mape (znacka ve scene, rozmisti ji editorovy skript). Vizual si postavi samo za behu;
// jestli je balicek k dispozici, rika MatchManager (bitova maska sdilena se vsemi hraci).
public class PickupSpot : MonoBehaviour
{
    public PickupKind kind = PickupKind.Health;
    // Jak hluboko pod balickem muze hrac stat, aby ho sebral (balicek na skrince/stole je nad chodidly).
    public float reachBelow = 0.5f;
    // Lekarnicka: kolik vyleci (0 = vychozi 75 HP).
    public float healAmount = 0f;

    // Balicek polozeny na nabytku (zachod, skrinka): maly podstavec, predmet nizko nad nim.
    bool OnFurniture => kind == PickupKind.Tramal || kind == PickupKind.Coffee || kind == PickupKind.Beer
        || kind == PickupKind.Lasagne || kind == PickupKind.WhitePowder || kind == PickupKind.KangarooSkin || reachBelow > 0.6f;

    public static readonly List<PickupSpot> All = new List<PickupSpot>();
    static bool sorted;

    // Poradi podle jmena - stejne u vsech hracu (scena je u vsech stejna).
    public static List<PickupSpot> Sorted
    {
        get
        {
            if (!sorted)
            {
                All.RemoveAll(s => s == null);
                All.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                sorted = true;
            }
            return All;
        }
    }

    public int Index => Sorted.IndexOf(this);

    public float RespawnSeconds => kind switch
    {
        PickupKind.Health => 12f,
        PickupKind.BigHealth => 20f,
        PickupKind.Speed => 30f,
        PickupKind.Power => 45f,
        PickupKind.Invulnerable => 60f,
        PickupKind.Tramal => 30f,
        PickupKind.Carburetor => 90f,
        PickupKind.Coffee => 12f,
        PickupKind.Beer => 12f,
        PickupKind.Lasagne => 12f,
        PickupKind.WhitePowder => 60f,
        PickupKind.KangarooSkin => 40f,
        PickupKind.Pellets => 10f,
        PickupKind.Rampage => 90f,
        PickupKind.Ring => float.MaxValue,   // vrati se az se smrti nositele (MatchManagerRing)
        _ => 30f,
    };

    // Lekarnicka na zachode (leci 100 HP a vic): vlastni vzhled a barva, at se odlisi od obycejnych.
    public bool IsToiletPack => kind == PickupKind.Health && healAmount >= 100f;
    static readonly Color ToiletColor = new Color(0.2f, 0.95f, 0.5f);   // lekarnicka zelena

    public Color Color => IsToiletPack ? ToiletColor : KindColor(kind);

    public static Color KindColor(PickupKind kind) => kind switch
    {
        PickupKind.Health => new Color(0.95f, 0.25f, 0.25f),
        PickupKind.BigHealth => new Color(1f, 0.2f, 0.2f),
        PickupKind.Speed => new Color(1f, 0.75f, 0.2f),
        PickupKind.Power => new Color(0.75f, 0.35f, 1f),
        PickupKind.Invulnerable => new Color(1f, 0.72f, 0.25f),
        PickupKind.Tramal => new Color(0.35f, 0.75f, 0.55f),
        PickupKind.Carburetor => new Color(0.95f, 0.45f, 0.15f),
        PickupKind.Coffee => new Color(0.72f, 0.48f, 0.28f),
        PickupKind.Beer => new Color(1f, 0.86f, 0.3f),
        PickupKind.Lasagne => new Color(0.95f, 0.38f, 0.2f),
        PickupKind.WhitePowder => new Color(0.92f, 0.95f, 1f),
        PickupKind.KangarooSkin => new Color(0.8f, 0.55f, 0.32f),
        PickupKind.Ring => new Color(1f, 0.78f, 0.22f),
        PickupKind.Pellets => new Color(0.88f, 0.68f, 0.36f),
        PickupKind.Rampage => new Color(1f, 0.22f, 0.15f),
        _ => new Color(0.45f, 0.85f, 1f),
    };

    public static string KindName(PickupKind kind) => kind switch
    {
        PickupKind.Health => "Lékárnička",
        PickupKind.BigHealth => "Velká lékárnička",
        PickupKind.Speed => "Pivo",
        PickupKind.Power => "Slivovice",
        PickupKind.Invulnerable => "Dědova slivovice",
        PickupKind.Tramal => "Tramal",
        PickupKind.Carburetor => "Honzův karburátor",
        PickupKind.Coffee => "Káva",
        PickupKind.Beer => "Pivo z výčepu",
        PickupKind.Lasagne => "Maxovy lasagne",
        PickupKind.WhitePowder => "Bílá látka",
        PickupKind.KangarooSkin => "Klokaní kůže",
        PickupKind.Ring => "Prsten",
        PickupKind.Pellets => "Pytel pelet",
        PickupKind.Rampage => "Rampage",
        _ => "Štít",
    };

    Transform item;
    Light glow;
    Renderer[] itemRenderers;
    bool shown = true;
    Transform progress;        // svitici kotouc na podstavci: roste, jak se balicek obnovuje
    float takenAt = -1f;       // kdy (mistne) zmizel; -1 = nevime (pripojeni pozdeji) - odpocet od ted
    float shownAt = -10f;      // kdy se znovu objevil (vyskoci)
    float padSize = 1.1f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        All.Clear();
        sorted = false;
    }

    void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
        sorted = false;
    }

    void OnDisable()
    {
        All.Remove(this);
        sorted = false;
    }

    void Start()
    {
        BuildVisual();
    }

    void Update()
    {
        using var perfScope = PerfMarkers.Pickups.Auto();
        var match = MatchManager.Instance;
        // (v POTG / killcamu podle zaznamu, ne podle stavu po zapase)
        bool available = ReplayPlayer.Active ? ReplayPlayer.PickupAvailable(Index) : match == null || match.PickupAvailable(Index);
        if (available != shown)
        {
            shown = available;
            foreach (var r in itemRenderers) if (r != null) r.enabled = available;
            if (glow != null) glow.enabled = available;
            if (available) shownAt = Time.time;
            else takenAt = Time.time;
        }
        if (item != null && available)
        {
            bool low = OnFurniture;   // na nabytku lezi nizko
            item.localPosition = new Vector3(0f, (low ? 0.22f : 0.75f) + Mathf.Sin(Time.time * 2f + Index) * (low ? 0.03f : 0.08f), 0f);
            item.localRotation = Quaternion.Euler(0f, Time.time * 70f + Index * 40f, 0f);
            // po obnoveni kratce vyskoci (je videt, ze je zpet)
            float pop = Mathf.Clamp01((Time.time - shownAt) / 0.3f);
            item.localScale = Vector3.one * (pop >= 1f ? 1f : 0.3f + 0.7f * pop + Mathf.Sin(pop * Mathf.PI) * 0.25f);
        }
        UpdateProgress(available);
    }

    // Odpocet obnovy: kotouc v barve balicku roste od stredu podstavce, dokud se balicek nevrati (jako v Overwatchi).
    void UpdateProgress(bool available)
    {
        if (progress == null) return;
        float total = RespawnSeconds;
        bool counting = !available && total < 1000f;
        if (progress.gameObject.activeSelf != counting) progress.gameObject.SetActive(counting);
        if (!counting) return;
        if (takenAt < 0f) takenAt = Time.time;
        float t = Mathf.Clamp01((Time.time - takenAt) / total);
        float size = Mathf.Lerp(0.12f, 0.98f, t) * padSize;
        progress.localScale = new Vector3(size, 0.022f, size);
    }

    // Znacka v editoru (vizual se stavi az ve hre).
    void OnDrawGizmos()
    {
        Gizmos.color = Color;
        Gizmos.DrawWireSphere(transform.position + Vector3.up * 0.75f, 0.4f);
        Gizmos.DrawWireCube(transform.position + Vector3.up * 0.02f, new Vector3(1.2f, 0.04f, 1.2f));
    }

    // ---------------- vizual ----------------

    void BuildVisual()
    {
        var color = Color;

        // Podstavec: tmavy kotouc se svitivym okrajem (vidi se i kdyz je balicek sebrany - misto se pozna).
        // (Tramal lezi na skrince - jen maly svitici kruzek.)
        padSize = OnFurniture ? 0.32f : 1.1f;
        Part(PrimitiveType.Cylinder, transform, new Vector3(0f, 0.03f, 0f), new Vector3(padSize, 0.03f, padSize), new Color(0.12f, 0.13f, 0.15f));
        progress = Part(PrimitiveType.Cylinder, transform, new Vector3(0f, 0.045f, 0f), new Vector3(0.1f, 0.022f, 0.1f), color * 0.8f, 0.9f).transform;
        progress.gameObject.SetActive(false);
        var ring = Part(PrimitiveType.Cylinder, transform, new Vector3(0f, 0.035f, 0f), new Vector3(padSize * 1.14f, 0.02f, padSize * 1.14f), color, 1.5f);
        ring.transform.SetSiblingIndex(0);

        item = new GameObject("Predmet").transform;
        item.SetParent(transform, false);
        float big = kind == PickupKind.BigHealth ? 1.35f : 1f;

        switch (kind)
        {
            case PickupKind.Health when IsToiletPack:
                // Lekarnicka na zachode (100 HP): zelena lekarnicka se svitivym bilym krizem, zlate rohy
                // a na ni role toaletniho papiru - na prvni pohled jina nez cervene lekarnicky.
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.44f, 0.3f, 0.3f), color, 0.35f);
                foreach (float side in new[] { -1f, 1f })
                {
                    Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0.152f * side), new Vector3(0.24f, 0.075f, 0.01f), Color.white, 1.6f);
                    Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0.152f * side), new Vector3(0.075f, 0.24f, 0.01f), Color.white, 1.6f);
                    foreach (float end in new[] { -1f, 1f })
                        Part(PrimitiveType.Cube, item, new Vector3(0.2f * end, 0.13f, 0.13f * side), new Vector3(0.06f, 0.06f, 0.06f), new Color(1f, 0.8f, 0.25f), 1f);
                }
                var paper = Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.24f, 0f), new Vector3(0.17f, 0.08f, 0.17f), new Color(0.97f, 0.97f, 0.95f), 0.3f);
                paper.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var core = Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.24f, 0f), new Vector3(0.07f, 0.082f, 0.07f), new Color(0.55f, 0.42f, 0.28f));
                core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var paperTail = Part(PrimitiveType.Cube, item, new Vector3(0.05f, 0.17f, 0.07f), new Vector3(0.16f, 0.008f, 0.06f), new Color(0.97f, 0.97f, 0.95f), 0.3f);
                paperTail.transform.localRotation = Quaternion.Euler(0f, 0f, -20f);
                break;
            case PickupKind.Health:
            case PickupKind.BigHealth:
                // Bila krabicka s cervenym krizem na obou stranach.
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.5f, 0.34f, 0.32f) * big, Color.white);
                foreach (float side in new[] { -1f, 1f })
                {
                    Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0.165f * side * big), new Vector3(0.26f, 0.08f, 0.01f) * big, color, 1.2f);
                    Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0.165f * side * big), new Vector3(0.08f, 0.26f, 0.01f) * big, color, 1.2f);
                }
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0.2f * big, 0f), new Vector3(0.22f, 0.05f, 0.06f) * big, new Color(0.2f, 0.2f, 0.22f));
                break;
            case PickupKind.Speed:
                // Pullitr piva s penou a uchem.
                Part(PrimitiveType.Cylinder, item, Vector3.zero, new Vector3(0.26f, 0.2f, 0.26f), new Color(0.95f, 0.62f, 0.12f), 0.6f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.21f, 0f), new Vector3(0.28f, 0.04f, 0.28f), new Color(0.98f, 0.97f, 0.92f));
                Part(PrimitiveType.Cube, item, new Vector3(0.18f, 0.02f, 0f), new Vector3(0.05f, 0.24f, 0.05f), new Color(0.85f, 0.9f, 0.9f));
                break;
            case PickupKind.Power:
                // Lahev slivovice: telo, hrdlo, zatka a etiketa.
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.05f, 0f), new Vector3(0.2f, 0.2f, 0.2f), new Color(0.55f, 0.25f, 0.75f), 0.8f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.22f, 0f), new Vector3(0.08f, 0.1f, 0.08f), new Color(0.55f, 0.25f, 0.75f), 0.8f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.34f, 0f), new Vector3(0.06f, 0.03f, 0.06f), new Color(0.35f, 0.2f, 0.1f));
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.04f, 0f), new Vector3(0.205f, 0.08f, 0.205f), new Color(0.95f, 0.92f, 0.8f));
                break;
            case PickupKind.Invulnerable:
                // Dedova slivovice: vysoka lahev z cireho skla, zlatava palenka, cervena zatka, rucne psana etiketa,
                // vedle stamprlicka.
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.02f, 0f), new Vector3(0.18f, 0.24f, 0.18f), new Color(0.85f, 0.95f, 0.88f), 0.2f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.06f, 0f), new Vector3(0.185f, 0.18f, 0.185f), new Color(1f, 0.75f, 0.3f), 0.9f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.3f, 0f), new Vector3(0.07f, 0.1f, 0.07f), new Color(0.85f, 0.95f, 0.88f), 0.2f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.42f, 0f), new Vector3(0.075f, 0.03f, 0.075f), new Color(0.75f, 0.1f, 0.08f));
                Part(PrimitiveType.Cube, item, new Vector3(0f, -0.02f, 0.092f), new Vector3(0.12f, 0.12f, 0.01f), new Color(0.96f, 0.93f, 0.82f));
                Part(PrimitiveType.Cylinder, item, new Vector3(0.2f, -0.18f, 0f), new Vector3(0.07f, 0.05f, 0.07f), new Color(1f, 0.8f, 0.4f), 0.6f);
                break;
            case PickupKind.Tramal:
                // Krabicka leku: bila se zelenym pruhem a modrym napisem, vedle platek tablet.
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.2f, 0.07f, 0.11f), Color.white);
                Part(PrimitiveType.Cube, item, new Vector3(-0.05f, 0f, 0f), new Vector3(0.05f, 0.072f, 0.112f), color, 0.8f);
                Part(PrimitiveType.Cube, item, new Vector3(0.04f, 0.036f, 0f), new Vector3(0.09f, 0.002f, 0.04f), new Color(0.2f, 0.25f, 0.6f));
                Part(PrimitiveType.Cube, item, new Vector3(0.02f, -0.02f, 0.11f), new Vector3(0.12f, 0.008f, 0.06f), new Color(0.82f, 0.84f, 0.86f), 0.2f);
                break;
            case PickupKind.Carburetor:
                // Karburator: hlinikove telo s plovakovou komorou, vzduchovy filtr nahore, sani a oranzovy stitek.
                var metal = new Color(0.72f, 0.74f, 0.78f);
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.26f, 0.2f, 0.2f), metal, 0.15f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.13f, 0f), new Vector3(0.24f, 0.05f, 0.24f), new Color(0.55f, 0.57f, 0.6f));
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.17f, 0f), new Vector3(0.3f, 0.05f, 0.3f), new Color(0.15f, 0.15f, 0.17f));
                var intake = Part(PrimitiveType.Cylinder, item, new Vector3(0.19f, 0.02f, 0f), new Vector3(0.1f, 0.07f, 0.1f), metal, 0.15f);
                intake.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0.105f), new Vector3(0.12f, 0.1f, 0.01f), color, 1.2f);
                Part(PrimitiveType.Cube, item, new Vector3(-0.11f, 0.06f, 0f), new Vector3(0.03f, 0.03f, 0.16f), new Color(0.75f, 0.6f, 0.2f));
                break;
            case PickupKind.Coffee:
                // Salek kavy s podsalkem: bily salek, tmava kava, ucho.
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, -0.05f, 0f), new Vector3(0.2f, 0.008f, 0.2f), Color.white);
                Part(PrimitiveType.Cylinder, item, Vector3.zero, new Vector3(0.11f, 0.05f, 0.11f), Color.white);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.046f, 0f), new Vector3(0.095f, 0.006f, 0.095f), new Color(0.25f, 0.13f, 0.06f));
                Part(PrimitiveType.Cube, item, new Vector3(0.068f, 0.005f, 0f), new Vector3(0.02f, 0.05f, 0.012f), Color.white);
                break;
            case PickupKind.Beer:
                // Vycepovany pullitr: zlate pivo, hustá pena pres okraj, ucho.
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.02f, 0f), new Vector3(0.13f, 0.1f, 0.13f), new Color(0.95f, 0.65f, 0.12f), 0.5f);
                Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.135f, 0f), new Vector3(0.14f, 0.025f, 0.14f), new Color(0.99f, 0.98f, 0.93f));
                Part(PrimitiveType.Cube, item, new Vector3(0.09f, 0.03f, 0f), new Vector3(0.025f, 0.12f, 0.025f), new Color(0.85f, 0.9f, 0.9f));
                break;
            case PickupKind.KangarooSkin:
                // Srolovana klokani kuze: rezava srst, svetlejsi bricho, ocas a dve usi trci z rolky.
                var roll = Part(PrimitiveType.Cylinder, item, Vector3.zero, new Vector3(0.16f, 0.17f, 0.16f), new Color(0.72f, 0.45f, 0.24f));
                roll.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                var belly = Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0.004f, 0.004f), new Vector3(0.12f, 0.175f, 0.12f), new Color(0.9f, 0.76f, 0.58f));
                belly.transform.localRotation = Quaternion.Euler(0f, 0f, 90f);
                var tail = Part(PrimitiveType.Cube, item, new Vector3(0.24f, -0.06f, 0.03f), new Vector3(0.2f, 0.025f, 0.05f), new Color(0.66f, 0.4f, 0.21f));
                tail.transform.localRotation = Quaternion.Euler(0f, 15f, -12f);
                foreach (float s in new[] { -1f, 1f })
                {
                    var ear = Part(PrimitiveType.Cube, item, new Vector3(-0.19f, 0.07f, s * 0.04f), new Vector3(0.025f, 0.09f, 0.035f), new Color(0.7f, 0.43f, 0.23f));
                    ear.transform.localRotation = Quaternion.Euler(s * 12f, 0f, 20f);
                }
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0f, 0f), new Vector3(0.025f, 0.165f, 0.165f), new Color(0.35f, 0.22f, 0.12f));   // remen
                break;
            case PickupKind.Ring:
                // Zlaty prsten: obrucka z kratkych clanku do kruhu, postaveny na hranu (otaci se), zlaty lesk.
                var gold = new Color(1f, 0.76f, 0.2f);
                const int links = 16;
                for (int i = 0; i < links; i++)
                {
                    float a = i * Mathf.PI * 2f / links;
                    var link = Part(PrimitiveType.Cube, item, new Vector3(Mathf.Cos(a) * 0.13f, Mathf.Sin(a) * 0.13f, 0f),
                        new Vector3(0.026f, 0.054f, 0.035f), gold, 1.4f);
                    link.transform.localRotation = Quaternion.Euler(0f, 0f, a * Mathf.Rad2Deg);
                }
                break;
            case PickupKind.Lasagne:
                // Alobalova vanicka s lasagnemi a lopatkou.
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.3f, 0.06f, 0.2f), new Color(0.78f, 0.8f, 0.83f));
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0.031f, 0f), new Vector3(0.27f, 0.006f, 0.17f), new Color(0.85f, 0.4f, 0.15f), 0.3f);
                Part(PrimitiveType.Cube, item, new Vector3(0.05f, 0.036f, 0.02f), new Vector3(0.08f, 0.006f, 0.06f), new Color(0.98f, 0.85f, 0.45f));
                Part(PrimitiveType.Cube, item, new Vector3(0.14f, 0.05f, 0.03f), new Vector3(0.2f, 0.008f, 0.04f), new Color(0.12f, 0.12f, 0.13f));
                break;
            case PickupKind.Pellets:
                // Pytel pelet: igelitovy pytel se zelenym pruhem, zavazany nahore, pred nim par rozsypanych pelet.
                Part(PrimitiveType.Cube, item, Vector3.zero, new Vector3(0.34f, 0.4f, 0.2f), new Color(0.93f, 0.9f, 0.82f), 0.15f);
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0.05f, 0.101f), new Vector3(0.3f, 0.1f, 0.005f), new Color(0.2f, 0.6f, 0.3f), 0.5f);
                Part(PrimitiveType.Cube, item, new Vector3(0f, -0.07f, 0.101f), new Vector3(0.18f, 0.06f, 0.005f), color, 0.6f);
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0.22f, 0f), new Vector3(0.14f, 0.05f, 0.1f), new Color(0.93f, 0.9f, 0.82f));
                for (int i = 0; i < 5; i++)
                {
                    var pellet = Part(PrimitiveType.Cylinder, item, new Vector3(-0.1f + i * 0.05f, -0.17f, 0.15f + (i % 2) * 0.03f),
                        new Vector3(0.025f, 0.02f, 0.025f), color, 0.3f);
                    pellet.transform.localRotation = Quaternion.Euler(90f, i * 35f, 0f);
                }
                break;
            case PickupKind.WhitePowder:
                // Podtacek (tmave sklo) s carou bileho prasku a srolovanou bankovkou.
                Part(PrimitiveType.Cylinder, item, Vector3.zero, new Vector3(0.22f, 0.006f, 0.22f), new Color(0.12f, 0.12f, 0.14f));
                Part(PrimitiveType.Cube, item, new Vector3(0f, 0.01f, 0f), new Vector3(0.14f, 0.008f, 0.012f), Color.white, 0.6f);
                var note = Part(PrimitiveType.Cylinder, item, new Vector3(0.02f, 0.012f, 0.05f), new Vector3(0.012f, 0.045f, 0.012f), new Color(0.55f, 0.7f, 0.5f));
                note.transform.localRotation = Quaternion.Euler(0f, 30f, 90f);
                break;
            case PickupKind.Rampage:
                // Lebka jako rampage v GTA: lebka s ocnicemi, nosem a zuby, cervene svitici oci.
                var bone = new Color(0.93f, 0.9f, 0.82f);
                var socket = new Color(0.06f, 0.05f, 0.05f);
                Part(PrimitiveType.Sphere, item, new Vector3(0f, 0.06f, 0f), new Vector3(0.36f, 0.32f, 0.38f), bone, 0.25f);
                Part(PrimitiveType.Cube, item, new Vector3(0f, -0.1f, 0.06f), new Vector3(0.22f, 0.12f, 0.2f), bone, 0.25f);
                foreach (float side in new[] { -1f, 1f })
                {
                    Part(PrimitiveType.Sphere, item, new Vector3(0.075f * side, 0.04f, 0.165f), new Vector3(0.1f, 0.09f, 0.06f), socket);
                    Part(PrimitiveType.Sphere, item, new Vector3(0.075f * side, 0.04f, 0.18f), new Vector3(0.035f, 0.035f, 0.02f), color, 3f);
                }
                Part(PrimitiveType.Cube, item, new Vector3(0f, -0.04f, 0.19f), new Vector3(0.04f, 0.05f, 0.02f), socket);
                for (int tooth = -2; tooth <= 2; tooth++)
                    Part(PrimitiveType.Cube, item, new Vector3(tooth * 0.035f, -0.12f, 0.162f), new Vector3(0.025f, 0.04f, 0.012f), Color.white, 0.3f);
                break;
            default:
                // Modry sestiuhelnikovy stit.
                var shield = Part(PrimitiveType.Cylinder, item, Vector3.zero, new Vector3(0.5f, 0.04f, 0.5f), color, 1.6f);
                shield.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                var boss = Part(PrimitiveType.Cylinder, item, new Vector3(0f, 0f, 0.03f), new Vector3(0.2f, 0.03f, 0.2f), Color.white, 1f);
                boss.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                break;
        }

        itemRenderers = item.GetComponentsInChildren<Renderer>();

        glow = new GameObject("Svetlo").AddComponent<Light>();
        glow.transform.SetParent(transform, false);
        glow.transform.localPosition = new Vector3(0f, 0.9f, 0f);
        glow.type = LightType.Point;
        glow.color = color;
        glow.range = IsToiletPack ? 4.5f : 3.5f;
        glow.intensity = IsToiletPack ? 2.4f : 1.6f;
        glow.shadows = LightShadows.None;
    }

    static GameObject Part(PrimitiveType type, Transform parent, Vector3 position, Vector3 scale, Color color, float emission = 0f)
    {
        var go = GameObject.CreatePrimitive(type);
        DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = scale;
        Fx.Paint(go, color);
        var renderer = go.GetComponent<Renderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        if (emission > 0f)
        {
            var material = renderer.material;
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", color * emission);
        }
        return go;
    }
}

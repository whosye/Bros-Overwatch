using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Ikony aktivnich buffu dole uprostred obrazovky. Kazdy buff: ikona, zbyvajici sekundy, posledni 3 s blika.
// Vlastni obrazek: Assets/Resources/Icons/buff_<jmeno>.png (barevny, zobrazi se tak, jak je);
// dokud chybi, kresli se zlaty zastupny symbol se zkratkou.
// Zaznam: kazdy snimek se ulozi vsechny aktivni buffy hrace (CaptureLive - index v Defs, zbyvajici cas a doplnek
// k popisku), POTG je ukaze ze zaznamu. Killcam (pohled vraha, jehoz buffy nezname): jen jeho nesmrtelnost ze slivovice.
public class BuffUI
{
    class Def
    {
        public string key, shortName;
        public Color color;
        public System.Func<float> until;           // cas konce buffu (Time.time); <= ted = neaktivni
        public System.Func<int> detail;            // doplnek k popisku (zesilena aura, pocet hracu) - jde i do zaznamu
        public System.Func<int, string> caption;   // text misto zbyvajicich sekund (trvale stavy - aura); nebliká
        public System.Func<Texture> texture;       // obrazek odjinud (ikona schopnosti); jinak Resources/Icons/buff_<key>
    }

    const float Forever = 99f;   // trvale stavy (aura, pelety)
    // (killcam: nesmrtelnost vraha ze snimku postav)
    public const int SlivoviceIndex = 1;

    static Def[] defs;
    static Def[] Defs => defs ??= new[]
    {
        new Def { key = "respin_joker", shortName = "RJ", color = new Color(1f, 0.82f, 0.2f), until = () => AbilityDefinition.FastCooldownUntil },
        new Def { key = "dedova_slivovice", shortName = "DS", color = new Color(1f, 0.72f, 0.25f), until = () => PickupBuffs.InvulnerableUntil },
        new Def { key = "tramal", shortName = "TR", color = new Color(0.35f, 0.75f, 0.55f), until = () => PickupBuffs.TramalUntil },
        new Def { key = "karburator", shortName = "HK", color = new Color(0.95f, 0.45f, 0.15f), until = () => MatchManager.LocalCarburetorUntil },
        new Def { key = "pelety", shortName = "PE", color = new Color(0.88f, 0.68f, 0.36f),
            until = () => MatchManager.LocalHasPellets ? Time.time + Forever : 0f },
        new Def { key = "kava", shortName = "KA", color = new Color(0.72f, 0.48f, 0.28f), until = () => PickupBuffs.CoffeeUntil },
        new Def { key = "pivo", shortName = "PI", color = new Color(1f, 0.86f, 0.3f), until = () => PickupBuffs.BeerUntil },
        new Def { key = "lasagne", shortName = "LA", color = new Color(0.95f, 0.38f, 0.2f), until = () => PickupBuffs.LasagneUntil },
        new Def { key = "bila_latka", shortName = "BL", color = new Color(0.92f, 0.95f, 1f), until = () => PickupBuffs.PowderUntil },
        new Def { key = "rampage", shortName = "RA", color = new Color(1f, 0.22f, 0.15f), until = () => MatchManager.LocalRampageUntil },
        new Def { key = "monster", shortName = "MO", color = NanoAura.AuraColor, until = () => NanoBoostAbility.LocalBoostUntil,
            texture = NanoBoostAbility.BuffIcon },
        new Def { key = "biotika", shortName = "BG", color = new Color(0.55f, 1f, 0.65f), until = () => BioticGrenadeAbility.LocalPowerUntil,
            texture = BioticGrenadeAbility.BuffIcon },
        // Mosinova aura (testeri: neni poznat, co Mosino dela): spoluhraci vidi, ze je leci / zrychluje
        new Def { key = "mosino_leceni", shortName = "ML", color = BardAbility.HealColor,
            until = () => BardAbility.LocalInAura(false, out _) ? Time.time + Forever : 0f,
            detail = () => BardAbility.LocalInAura(false, out bool amp) && amp ? 1 : 0,
            caption = amp => amp == 1 ? "léčí ×" : "léčí" },
        new Def { key = "mosino_rychlost", shortName = "MR", color = BardAbility.SpeedColor,
            until = () => BardAbility.LocalInAura(true, out _) ? Time.time + Forever : 0f,
            detail = () => BardAbility.LocalInAura(true, out bool amp) && amp ? 1 : 0,
            caption = amp => amp == 1 ? "rychle ×" : "rychle" },
        // sam Mosino: kolik spoluhracu jeho aura prave zasahuje
        new Def { key = "mosino_dosah", shortName = "AU", color = new Color(0.85f, 0.9f, 1f),
            until = () => BardAbility.LocalAudience() >= 0 ? Time.time + Forever : 0f,
            detail = () => Mathf.Clamp(BardAbility.LocalAudience(), 0, 255),
            caption = n => n == 1 ? "1 hráč" : n >= 2 && n <= 4 ? $"{n} hráči" : $"{n} hráčů" },
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => captureBuffer.Clear();

    // Pro zaznam: vsechny prave aktivni buffy mistniho hrace.
    static readonly List<ReplayBuff> captureBuffer = new List<ReplayBuff>();

    public static ReplayBuff[] CaptureLive()
    {
        captureBuffer.Clear();
        var all = Defs;
        float now = Time.time;
        for (int i = 0; i < all.Length; i++)
        {
            float left = all[i].until() - now;
            if (left <= 0f) continue;
            int detail = all[i].detail != null ? Mathf.Clamp(all[i].detail(), 0, 255) : 0;
            captureBuffer.Add(new ReplayBuff { index = (byte)i, remaining = left, detail = (byte)detail });
        }
        return captureBuffer.Count == 0 ? System.Array.Empty<ReplayBuff>() : captureBuffer.ToArray();
    }

    class Slot
    {
        public Def def;
        public GameObject root;
        public RawImage icon;
        public Image frame;
        public TextMeshProUGUI label, seconds;
    }

    const float Size = 64f, Gap = 12f;

    Transform panel;
    Slot[] slots;

    public void Build(Transform canvas)
    {
        var holder = new GameObject("Buffs", typeof(RectTransform));
        holder.transform.SetParent(canvas, false);
        var rect = (RectTransform)holder.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, 222f);   // nad ultimatkou (ta je dole uprostred)
        rect.sizeDelta = new Vector2(600f, Size + 30f);
        panel = holder.transform;

        var all = Defs;
        slots = new Slot[all.Length];
        for (int i = 0; i < all.Length; i++)
            slots[i] = Create(all[i]);
    }

    Slot Create(Def def)
    {
        var b = new Slot { def = def };
        b.root = new GameObject("Buff_" + def.key, typeof(RectTransform));
        b.root.transform.SetParent(panel, false);
        var rect = (RectTransform)b.root.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.sizeDelta = new Vector2(Size, Size + 26f);

        b.frame = UiKit.MakeImage(b.root.transform, "Ramecek", new Color(0.05f, 0.07f, 0.10f, 0.8f), new Vector2(0.5f, 0f),
            new Vector2(0f, 26f + Size * 0.5f), new Vector2(Size, Size));
        var outline = b.frame.gameObject.AddComponent<Outline>();
        outline.effectColor = def.color;
        outline.effectDistance = new Vector2(2f, -2f);

        Texture texture = def.texture != null ? def.texture() : null;
        if (texture == null) texture = Resources.Load<Texture2D>("Icons/buff_" + def.key);
        if (texture != null)
        {
            var iconObject = new GameObject("Ikona", typeof(RectTransform), typeof(RawImage));
            iconObject.transform.SetParent(b.frame.transform, false);
            var iconRect = (RectTransform)iconObject.transform;
            iconRect.anchorMin = iconRect.anchorMax = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(Size - 12f, Size - 12f);
            b.icon = iconObject.GetComponent<RawImage>();
            b.icon.texture = texture;
            b.icon.color = Color.white;   // barevny obrazek se nebarvi (ramecek ma barvu buffu)
            b.icon.raycastTarget = false;
        }
        else
        {
            // zastupny symbol: zlaty kosoctverec se zkratkou
            var diamond = UiKit.MakeImage(b.frame.transform, "Zastupna", def.color, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(30f, 30f));
            diamond.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            b.label = UiKit.MakeText(b.frame.transform, "Zkratka", def.shortName, 18, TextAlignmentOptions.Center, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(Size, 24f), new Color(0.1f, 0.08f, 0.02f));
        }

        b.seconds = UiKit.MakeText(b.root.transform, "Sekundy", "", 20, TextAlignmentOptions.Center, new Vector2(0.5f, 0f),
            new Vector2(0f, 11f), new Vector2(Size + 20f, 24f), def.color);
        b.root.SetActive(false);
        return b;
    }

    public void Tick(bool playing)
    {
        if (slots == null) return;
        int shown = 0;
        bool replay = ReplayPlayer.Active;
        for (int i = 0; i < slots.Length; i++)
        {
            var b = slots[i];
            var def = b.def;
            float left;
            int detail = 0;
            if (replay) ReplayPlayer.Buff(i, out left, out detail);   // ze zaznamu (POTG; killcam jen slivovice vraha)
            else
            {
                left = def.until() - Time.time;
                if (left > 0f && def.caption != null && def.detail != null) detail = def.detail();
            }
            bool on = playing && left > 0f;
            if (b.root.activeSelf != on) b.root.SetActive(on);
            if (!on) continue;
            shown++;
            b.seconds.text = def.caption != null ? def.caption(detail) : $"{Mathf.CeilToInt(left)} s";
            // posledni 3 s blika (trvale stavy s popiskem ne)
            float alpha = def.caption == null && left < 3f ? 0.45f + 0.55f * Mathf.Abs(Mathf.Sin(Time.time * 6f)) : 1f;
            b.frame.color = new Color(0.05f, 0.07f, 0.10f, 0.8f * alpha);
            b.seconds.alpha = alpha;
        }

        // aktivni buffy vedle sebe, vycentrovane
        float x = -(shown - 1) * (Size + Gap) * 0.5f;
        foreach (var b in slots)
        {
            if (!b.root.activeSelf) continue;
            ((RectTransform)b.root.transform).anchoredPosition = new Vector2(x, 0f);
            x += Size + Gap;
        }
    }
}

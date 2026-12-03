using UnityEngine;
using UnityEngine.UI;
using TMPro;

// Panel pod zamerovacem pro hrdiny s blokem (Pova): dva ciste pruhy s cislem, bez nadpisu.
//  - horni (modry) = BLOK: kolik bloku zbyva (%). Pri blokovani svitici obrys; ubrany kus chvili zustane svetly (stopa)
//    a pak dojede; pod 30 % cerveny a blika.
//  - dolni (oranzovy, jen s Odvetou) = hnev v sekyrkach (%). Bila carka = minimum, od ktereho jde Odveta pouzit.
//    Pripravena = pulzujici oranzovy obrys; plny hnev "MAX"; po pouziti sedy pruh a odpocet v sekundach.
public class BlockRageBarsUI
{
    const float Width = 236f, RowHeight = 26f, BarHeight = 14f;
    const float BarX = 12f, BarWidth = 150f, ValueRight = 12f;
    const float TrailHold = 0.35f, TrailSpeed = 1.3f;

    static readonly Color PanelColor = new Color(0.04f, 0.05f, 0.08f, 0.74f);
    static readonly Color BarBack = new Color(1f, 1f, 1f, 0.12f);
    static readonly Color BlockColor = new Color(0.36f, 0.74f, 1f, 1f);
    static readonly Color BlockActive = new Color(0.62f, 0.9f, 1f, 1f);
    static readonly Color BlockLow = new Color(1f, 0.3f, 0.22f, 1f);
    static readonly Color TrailColor = new Color(1f, 1f, 1f, 0.85f);
    static readonly Color RageLow = new Color(1f, 0.62f, 0.12f, 1f);
    static readonly Color RageHigh = new Color(1f, 0.25f, 0.06f, 1f);
    static readonly Color Grey = new Color(0.55f, 0.57f, 0.62f, 1f);

    GameObject root;
    CanvasGroup fade;
    RectTransform panel, rageRow;
    Image blockFill, blockTrail, blockOutline, rageFill, rageOutline, rageTick;
    TextMeshProUGUI blockValue, rageValue;
    float trail = 1f, trailHoldUntil, lastFraction = 1f, appear;

    public void Build(Transform parent, Vector2 position)
    {
        root = new GameObject("BlokOdveta", typeof(RectTransform));
        var rootRect = (RectTransform)root.transform;
        rootRect.SetParent(parent, false);
        rootRect.anchorMin = rootRect.anchorMax = rootRect.pivot = new Vector2(0.5f, 0.5f);
        rootRect.anchoredPosition = position;
        rootRect.sizeDelta = new Vector2(Width, RowHeight * 2f + 12f);
        fade = root.AddComponent<CanvasGroup>();
        fade.blocksRaycasts = false;
        fade.interactable = false;

        var back = Sliced(rootRect, "Panel", Pill, PanelColor);
        back.rectTransform.anchorMin = Vector2.zero;
        back.rectTransform.anchorMax = Vector2.one;
        back.rectTransform.offsetMin = back.rectTransform.offsetMax = Vector2.zero;
        panel = back.rectTransform;

        var blockRow = Row(rootRect, "Blok", RowHeight * 0.5f);
        BuildRow(blockRow, out blockOutline, out blockTrail, out blockFill, out blockValue);
        for (int i = 1; i < 4; i++)   // dilky po 25 %
            UiKit.MakeImage(blockRow, "Dilek", new Color(0f, 0f, 0f, 0.45f), new Vector2(0f, 0.5f),
                new Vector2(BarX + BarWidth * i / 4f, 0f), new Vector2(2f, BarHeight));

        rageRow = Row(rootRect, "Odveta", -RowHeight * 0.5f);
        BuildRow(rageRow, out rageOutline, out _, out rageFill, out rageValue);
        rageTick = UiKit.MakeImage(rageRow, "Minimum", Color.white, new Vector2(0f, 0.5f), Vector2.zero, new Vector2(2f, BarHeight + 6f));

        root.SetActive(false);
    }

    // Stav pruhu: zivy (BlockAbility) nebo ze zaznamu (POTG - ReplayFrame).
    public struct State
    {
        public bool show, blocking, hasCounter, counterReady;
        public float fraction, rage, counterCooldown;   // rage 0-1

        public static State From(BlockAbility block, bool show) => block == null ? default : new State
        {
            show = show, blocking = block.IsBlocking, hasCounter = block.HasCounter, counterReady = block.CounterReady,
            fraction = block.Fraction, rage = Mathf.Clamp01(block.Rage / BlockAbility.MaxRage), counterCooldown = block.CounterCooldownRemaining,
        };
    }

    // Kazdy snimek (MatchUI).
    public void Tick(BlockAbility block, bool show) => Tick(State.From(block, show));

    public void Tick(State block)
    {
        if (root == null) return;
        bool show = block.show;
        bool hasCounter = show && block.hasCounter;
        float fraction = show || block.fraction > 0f ? block.fraction : 1f;   // (bez dat = plny)
        float rage = hasCounter ? Mathf.Clamp01(block.rage) : 0f;
        bool visible = show && (block.blocking || fraction < 0.999f || rage > 0.005f);
        appear = Mathf.MoveTowards(appear, visible ? 1f : 0f, Time.unscaledDeltaTime * (visible ? 10f : 4f));
        if (root.activeSelf != appear > 0.001f) root.SetActive(appear > 0.001f);
        if (appear <= 0.001f || !show) { lastFraction = trail = fraction; return; }
        fade.alpha = appear;
        float t = Time.unscaledTime;

        // panel: jen radek bloku, nebo oba
        if (rageRow.gameObject.activeSelf != hasCounter) rageRow.gameObject.SetActive(hasCounter);
        panel.offsetMin = new Vector2(0f, hasCounter ? 0f : RowHeight);

        // ---- blok
        if (fraction < lastFraction - 0.001f) trailHoldUntil = t + TrailHold;
        if (fraction >= trail) trail = fraction;
        else if (t >= trailHoldUntil) trail = Mathf.MoveTowards(trail, fraction, Time.unscaledDeltaTime * TrailSpeed);
        lastFraction = fraction;
        SetFill(blockFill, fraction);
        SetFill(blockTrail, trail);
        bool blocking = block.blocking;
        bool low = fraction < 0.3f;
        float blink = low ? 0.55f + 0.45f * Mathf.Sin(t * 12f) : 1f;
        var blockColor = low ? BlockLow : blocking ? BlockActive : BlockColor;
        blockFill.color = new Color(blockColor.r, blockColor.g, blockColor.b, blink);
        blockOutline.color = blocking ? new Color(BlockActive.r, BlockActive.g, BlockActive.b, 0.9f) : Color.clear;
        blockValue.text = $"{Mathf.RoundToInt(fraction * 100f)} %";
        blockValue.color = low ? new Color(1f, 0.5f, 0.4f, blink) : Color.white;

        if (!hasCounter) return;

        // ---- Odveta
        SetFill(rageFill, rage);
        float minimum = BlockAbility.MinRage / BlockAbility.MaxRage;
        rageTick.rectTransform.anchoredPosition = new Vector2(BarX + BarWidth * minimum - 1f, 0f);
        float cooldown = block.counterCooldown;
        bool ready = block.counterReady;
        bool full = rage >= 0.98f;
        float pulse = 0.5f + 0.5f * Mathf.Sin(t * (full ? 11f : 6f));
        if (cooldown > 0.05f)
        {
            rageFill.color = Grey;
            rageOutline.color = Color.clear;
            rageValue.text = $"{cooldown:0.0} s";
            rageValue.color = new Color(0.8f, 0.82f, 0.86f, 1f);
        }
        else
        {
            rageFill.color = Color.Lerp(RageLow, RageHigh, rage);
            rageOutline.color = ready ? new Color(1f, 0.7f, 0.25f, 0.55f + 0.45f * pulse) : Color.clear;
            rageValue.text = full ? "MAX" : $"{Mathf.RoundToInt(rage * 100f)} %";
            rageValue.color = ready ? new Color(1f, 0.8f, 0.45f, 1f) : new Color(1f, 1f, 1f, 0.7f);
        }
    }

    // ---------------- stavba ----------------

    static RectTransform Row(RectTransform parent, string name, float y)
    {
        var go = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, y);
        rect.sizeDelta = new Vector2(Width, RowHeight);
        return rect;
    }

    // pruh (obrys - svitici, kdyz je aktivni; pozadi, stopa, vypln) a cislo vpravo
    static void BuildRow(RectTransform row, out Image outline, out Image trail, out Image fill, out TextMeshProUGUI value)
    {
        var left = new Vector2(0f, 0.5f);
        outline = Sliced(row, "Obrys", Pill, Color.clear);
        Place(outline.rectTransform, left, new Vector2(BarX - 3f, 0f), new Vector2(BarWidth + 6f, BarHeight + 6f));
        var back = Sliced(row, "Pozadi", Pill, BarBack);
        Place(back.rectTransform, left, new Vector2(BarX, 0f), new Vector2(BarWidth, BarHeight));
        trail = Sliced(back.rectTransform, "Stopa", Pill, TrailColor);
        StretchFill(trail.rectTransform);
        fill = Sliced(back.rectTransform, "Vypln", Pill, Color.white);
        StretchFill(fill.rectTransform);
        value = UiKit.MakeText(row, "Cislo", "", 17f, TextAlignmentOptions.MidlineRight, new Vector2(1f, 0.5f), new Vector2(-ValueRight, 0f),
            new Vector2(Width - BarX - BarWidth - ValueRight - 6f, RowHeight));
        if (MenuStyle.DisplayFont != null) value.font = MenuStyle.DisplayFont;
        value.fontStyle = FontStyles.Bold;
        value.outlineWidth = 0.2f;
        value.outlineColor = new Color32(0, 0, 0, 200);
    }

    static void SetFill(Image image, float fraction)
    {
        fraction = Mathf.Clamp01(fraction);
        image.rectTransform.anchorMax = new Vector2(fraction, 1f);
        image.enabled = fraction > 0.004f;
    }

    static void Place(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
    }

    static void StretchFill(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0f, 0.5f);
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    static Image Sliced(Transform parent, string name, Sprite sprite, Color color)
    {
        var image = UiKit.MakeImage(parent, name, color, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = 1.6f;
        return image;
    }

    // ---------------- zaobleny obdelnik (9-slice, vytvori se jednou) ----------------

    static Sprite pill;
    static Sprite Pill
    {
        get
        {
            if (pill != null) return pill;
            const int size = 32;
            const float radius = 10f;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "HUD pruh", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float dx = Mathf.Max(radius - px, px - (size - radius), 0f);
                    float dy = Mathf.Max(radius - py, py - (size - radius), 0f);
                    float alpha = Mathf.Clamp01(radius + 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            texture.SetPixels32(pixels);
            texture.Apply();
            pill = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                new Vector4(radius, radius, radius, radius));
            pill.hideFlags = HideFlags.HideAndDontSave;
            return pill;
        }
    }
}

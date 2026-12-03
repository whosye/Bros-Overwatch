using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

// Uvodni intro po logu Unity (jen pri spusteni hry, ~4,3 s; nahled: artifact "Bros Overwatch intro"):
//   0-0,3 s     seda pozadi loga Unity prejde do tmy,
//   0,3-1,05 s  uprostred se zaostri a dotoci zamerovac,
//   1,05 s      vystrel: zablesk, otres, dopadne BROS, nastoupi hudba menu (HoldsMusic),
//   1,3-2,5 s   zprava prijede OVERWATCH, protahne se podtrzeni, pres pismena prejede mentolovy lesk,
//   2,9-4,3 s   odkryje se menu (pozadi s chatou), logo odjede presne na nadpis menu, naskoci tlacitka.
// Logo jsou dve kopie nadpisu menu (cely text, stejne rozlozeni; cizi radek je pruhledny - <alpha=#00>), takze na konci
// splynou se skutecnym nadpisem. (Ne firstVisibleCharacter: TMP znaky pred nim vynecha z rozlozeni a OVERWATCH by
// skocil na prvni radek pres BROS.) Libovolna klavesa / klik / tlacitko gamepadu skoci na prechod do menu, dalsi stisk intro ukonci.
// Postavi MatchUI po menu (nad vsim). Kdyz se menu schova (pripojeni, ukazka POTG uvodu), intro hned skonci.
public class GameIntroUI : MonoBehaviour
{
    // casy od konce loga Unity (s)
    const float UnityFade = 0.3f;               // seda pozadi loga Unity -> tma
    const float CrossStart = 0.3f;              // zamerovac se zaostruje az do vystrelu
    public const float ShotAt = 1.05f;          // vystrel: BROS dopadne, nastoupi hudba menu
    const float WordAt = 1.3f, BarAt = 1.45f, GlintAt = 1.8f;
    const float HandoffAt = 2.9f;               // odkryva se menu
    const float GlideAt = 3.1f, GlideTime = 1f; // logo odjede na nadpis menu
    const float ButtonsAt = 3.45f;
    public const float Length = 4.3f;
    const float LogoScale = 1.8f;

    static readonly Color UnityGrey = new Color(0.137f, 0.122f, 0.125f, 1f);   // = Player Settings > Splash > Background
    static readonly Color Dark = new Color(0.027f, 0.063f, 0.043f, 1f);
    static readonly Color32 GlintColor = new Color32(196, 255, 208, 255);

    static GameIntroUI instance;
    public static bool Active => instance != null;
    // Hudba menu (MenuMusic, AdaptiveMusic) ceka na vystrel.
    public static bool HoldsMusic => instance != null && instance.time < ShotAt;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => instance = null;

    MainMenuUI menu;
    float time;
    bool measured, zoomPlayed, shotPlayed, finished;
    int brosGlint, overwatchGlint;   // 0 pred, 1 behem, 2 po lesku
    Image blocker, dark, vignette, unity, flash;
    RectTransform layout, cross, group, bros, overwatch, bar;
    CanvasGroup crossFade, hintFade;
    TextMeshProUGUI brosText, overwatchText;
    int brosFrom, brosTo, overwatchFrom, overwatchTo;   // znaky radku v textu nadpisu
    Vector2 groupFinal, brosRest, overwatchRest, barRest;
    readonly List<CanvasGroup> buttonFades = new List<CanvasGroup>();
    readonly List<Vector2> buttonRest = new List<Vector2>();
    AudioSource sound;

    public static void Create(Transform canvasRoot, MainMenuUI menu)
    {
        if (instance != null || menu == null || menu.Root == null || menu.Title == null) return;
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        var go = new GameObject("UvodniIntro", typeof(RectTransform));
        go.transform.SetParent(canvasRoot, false);
        go.transform.SetAsLastSibling();
        instance = go.AddComponent<GameIntroUI>();
        instance.Build(menu);
    }

    // ---------------- stavba ----------------

    void Build(MainMenuUI owner)
    {
        menu = owner;
        var center = new Vector2(0.5f, 0.5f);
        var root = (RectTransform)transform;
        UiKit.Stretch(root);
        blocker = gameObject.AddComponent<Image>();   // kliknuti do menu behem intra jen preskoci
        blocker.color = Color.clear;
        blocker.raycastTarget = true;

        dark = Layer(root, "Tma", Dark);
        vignette = Layer(root, "Vineta", Color.white);
        vignette.sprite = VignetteSprite;

        // stejny ramec jako domovska stranka menu (1920x1080 uprostred) - souradnice nadpisu sedi
        layout = UiKit.MakeImage(root, "Ramec", Color.clear, center, Vector2.zero, new Vector2(1920f, 1080f)).rectTransform;

        cross = UiKit.MakeImage(layout, "Zamerovac", Color.clear, center, Vector2.zero, new Vector2(340f, 340f)).rectTransform;
        crossFade = cross.gameObject.AddComponent<CanvasGroup>();
        UiKit.MakeImage(cross, "Krouzky", MenuStyle.Cream, center, Vector2.zero, new Vector2(340f, 340f)).sprite = CrosshairSprite;
        UiKit.MakeImage(cross, "Stred", MenuStyle.Peach, center, Vector2.zero, new Vector2(10f, 10f)).sprite = DotSprite;

        // logo: kopie nadpisu menu (BROS / OVERWATCH zvlast) + podtrzeni
        var title = menu.Title.rectTransform;
        group = UiKit.MakeImage(layout, "Logo", Color.clear, center, title.anchoredPosition, title.sizeDelta).rectTransform;
        int length = menu.Title.text.Length;
        int split = menu.Title.text.IndexOf('\n');
        brosFrom = 0;
        brosTo = split >= 0 ? split : length;
        overwatchFrom = split >= 0 ? split + 1 : length;
        overwatchTo = length;
        brosText = TitleCopy("BROS", brosFrom, brosTo);
        overwatchText = TitleCopy("OVERWATCH", overwatchFrom, overwatchTo);
        bros = brosText.rectTransform;
        overwatch = overwatchText.rectTransform;
        if (menu.TitleAccent != null)
        {
            var accent = menu.TitleAccent.rectTransform;
            bar = MenuStyle.Box(group, "Podtrzeni", accent.anchoredPosition - title.anchoredPosition, accent.sizeDelta,
                menu.TitleAccent.color).rectTransform;
            bar.pivot = new Vector2(0f, 0.5f);   // protahuje se zleva
            bar.anchoredPosition -= new Vector2(bar.sizeDelta.x * 0.5f, 0f);
            barRest = bar.anchoredPosition;
        }

        var hint = UiKit.MakeText(root, "Preskocit", "Libovolná klávesa = přeskočit", 24f, TextAlignmentOptions.BottomRight,
            new Vector2(1f, 0f), new Vector2(-56f, 44f), new Vector2(700f, 40f), new Color(1f, 0.97f, 0.87f, 0.55f));
        if (MenuStyle.BodyFont != null) hint.font = MenuStyle.BodyFont;
        hintFade = hint.gameObject.AddComponent<CanvasGroup>();

        unity = Layer(root, "LogoUnity", UnityGrey);
        flash = Layer(root, "Zablesk", Color.clear);

        // menu pod intrem: skutecny nadpis az na konci (do te doby ho drzi kopie), tlacitka naskoci pri prechodu
        menu.Title.enabled = false;
        if (menu.TitleAccent != null) menu.TitleAccent.enabled = false;
        foreach (var button in menu.HomeButtons)
        {
            var fade = button.GetComponent<CanvasGroup>();
            if (fade == null) fade = button.gameObject.AddComponent<CanvasGroup>();
            buttonFades.Add(fade);
            buttonRest.Add(button.anchoredPosition);
        }

        sound = gameObject.AddComponent<AudioSource>();   // (GameAudioLock zvuky intra v menu nevypina)
        sound.playOnAwake = false;
        sound.spatialBlend = 0f;
        sound.priority = 16;

        Animate(0f);
    }

    // Kopie nadpisu: cely text (stejne rozlozeni), viditelne jen znaky from..to, zbytek pruhledny.
    TextMeshProUGUI TitleCopy(string name, int from, int to)
    {
        var source = menu.Title;
        string all = source.text;
        string shown = all.Substring(from, to - from);
        string before = all.Substring(0, from), after = all.Substring(to);
        string tagged = (before.Length > 0 ? "<alpha=#00>" + Escape(before) + "<alpha=#FF>" : "") + Escape(shown)
            + (after.Length > 0 ? "<alpha=#00>" + Escape(after) : "");
        var text = MenuStyle.Text(group, "GameTitle", "", Vector2.zero, source.rectTransform.sizeDelta, source.fontSize, source.color, source.alignment);
        text.gameObject.name = name;
        text.font = source.font;
        text.fontStyle = source.fontStyle;
        text.textWrappingMode = source.textWrappingMode;
        text.richText = true;
        text.text = tagged;
        return text;
    }

    static string Escape(string value) => value.Replace("<", "<noparse><</noparse>");

    static Image Layer(RectTransform parent, string name, Color color)
    {
        var image = UiKit.MakeImage(parent, name, color, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
        UiKit.Stretch(image.rectTransform);
        return image;
    }

    // Pivoty podle skutecneho textu (az po prvnim rozlozeni TMP): BROS se pri dopadu zvetsuje kolem sveho stredu,
    // cele logo kolem stredu obou radku a podtrzeni.
    void Measure()
    {
        measured = true;
        brosText.ForceMeshUpdate();
        overwatchText.ForceMeshUpdate();
        bool hasBros = TextBounds(brosText, brosFrom, brosTo, out var brosBounds);
        bool hasOverwatch = TextBounds(overwatchText, overwatchFrom, overwatchTo, out var overwatchBounds);
        if (hasBros) MovePivot(bros, brosBounds.center);
        brosRest = bros.anchoredPosition;
        overwatchRest = overwatch.anchoredPosition;

        var all = hasBros ? brosBounds : overwatchBounds;
        if (hasBros && hasOverwatch) all.Encapsulate(overwatchBounds);
        if (bar != null)
        {
            all.Encapsulate(new Vector3(barRest.x, barRest.y, 0f));
            all.Encapsulate(new Vector3(barRest.x + bar.sizeDelta.x, barRest.y, 0f));
        }
        var title = menu.Title.rectTransform;
        Vector2 middle = hasBros || hasOverwatch ? (Vector2)all.center : Vector2.zero;
        MovePivot(group, middle);
        groupFinal = title.anchoredPosition + middle;
    }

    static bool TextBounds(TextMeshProUGUI text, int from, int to, out Bounds bounds)
    {
        bounds = default;
        bool any = false;
        var info = text.textInfo;
        for (int i = from; i < to && i < info.characterCount; i++)
        {
            var c = info.characterInfo[i];
            if (!c.isVisible) continue;
            var min = new Vector3(Mathf.Min(c.bottomLeft.x, c.topLeft.x), c.bottomLeft.y, 0f);
            var max = new Vector3(Mathf.Max(c.topRight.x, c.bottomRight.x), c.topRight.y, 0f);
            if (!any) { bounds = new Bounds(min, Vector3.zero); any = true; }
            bounds.Encapsulate(min);
            bounds.Encapsulate(max);
        }
        return any;
    }

    // Presune pivot na bod (mistni souradnice vuci stredu) a vyrovna polohu, aby se nic nepohnulo.
    static void MovePivot(RectTransform rect, Vector2 point)
    {
        var size = rect.rect.size;
        if (size.x <= 0f || size.y <= 0f) return;
        rect.pivot += new Vector2(point.x / size.x, point.y / size.y);
        rect.anchoredPosition += point;
    }

    // ---------------- prubeh ----------------

    void Update()
    {
        if (finished) return;
        if (menu == null || menu.Root == null || !menu.Root.activeInHierarchy) { Finish(); return; }
        // zaseky pri nacitani po startu intro nepreskoci: krok nejvys 1/30 s
        time += Mathf.Min(Time.unscaledDeltaTime, 1f / 30f);
        if (SkipPressed()) time = time < HandoffAt ? HandoffAt : Length;
        if (!measured) Measure();
        if (time >= Length) { Finish(); return; }
        Animate(time);
    }

    void Animate(float t)
    {
        unity.color = WithAlpha(UnityGrey, 1f - Mathf.Clamp01(t / UnityFade));

        // zamerovac: zaostreni, pri vystrelu cuk a rozprsknuti
        if (t < ShotAt)
        {
            float zoom = EaseOut(Mathf.Clamp01((t - CrossStart) / (ShotAt - CrossStart)));
            crossFade.alpha = zoom;
            cross.localScale = Vector3.one * Mathf.Lerp(2.8f, 1f, zoom);
            cross.localEulerAngles = new Vector3(0f, 0f, Mathf.Lerp(40f, 0f, zoom));
        }
        else
        {
            float burst = Mathf.Clamp01((t - ShotAt) / 0.3f);
            crossFade.alpha = 1f - burst;
            cross.localScale = Vector3.one * (burst < 0.06f ? 0.92f : Mathf.Lerp(0.92f, 1.7f, EaseOut(burst)));
            cross.localEulerAngles = new Vector3(0f, 0f, -8f * burst);
        }
        if (!zoomPlayed && t >= CrossStart)
        {
            zoomPlayed = true;
            if (t < ShotAt) Play(ProceduralSfx.LeapStart, 0.25f);
        }
        if (!shotPlayed && t >= ShotAt)
        {
            shotPlayed = true;
            if (t < ShotAt + 0.2f)   // (preskoceni pred vystrelem: bez rany)
            {
                Play(ProceduralSfx.StunConfirm, 0.7f);
                Play(ProceduralSfx.PotgSlowHit, 0.6f);
            }
        }

        // zablesk a otres
        float f = (t - ShotAt) / 0.26f;
        float flashAlpha = f < 0f || f > 1f ? 0f : f < 0.2f ? f / 0.2f * 0.85f : (1f - f) / 0.8f * 0.85f;
        flash.color = WithAlpha(MenuStyle.Cream, flashAlpha);
        float shake = (t - ShotAt) / 0.32f;
        if (shake >= 0f && shake <= 1f)
        {
            float amplitude = 14f * (1f - shake) * (1f - shake);
            layout.anchoredPosition = new Vector2(Mathf.Sin(shake * 55f) * amplitude, Mathf.Cos(shake * 47f) * amplitude * 0.65f);
        }
        else layout.anchoredPosition = Vector2.zero;

        // BROS dopadne
        float slam = (t - ShotAt) / 0.3f;
        brosText.alpha = Mathf.Clamp01(slam / 0.6f);
        bros.localScale = Vector3.one * (slam < 0.6f ? Mathf.Lerp(1.7f, 0.96f, EaseOut(Mathf.Clamp01(slam / 0.6f)))
            : Mathf.Lerp(0.96f, 1f, Mathf.Clamp01((slam - 0.6f) / 0.4f)));

        // OVERWATCH prijede zprava, podtrzeni se protahne
        float word = Mathf.Clamp01((t - WordAt) / 0.42f);
        overwatchText.alpha = Mathf.Clamp01(word / 0.4f);
        overwatch.anchoredPosition = overwatchRest + new Vector2(140f * (1f - EaseOutBack(word)), 0f);
        if (bar != null) bar.localScale = new Vector3(EaseOut(Mathf.Clamp01((t - BarAt) / 0.38f)), 1f, 1f);

        // mentolovy lesk
        brosGlint = GlintStep(brosText, brosFrom, brosTo, (t - GlintAt) / 0.6f, brosGlint);
        overwatchGlint = GlintStep(overwatchText, overwatchFrom, overwatchTo, (t - GlintAt - 0.09f) / 0.6f, overwatchGlint);

        // napoveda k preskoceni
        hintFade.alpha = Mathf.Clamp01((t - 0.4f) / 0.375f) * Mathf.Clamp01((HandoffAt - t) / 0.375f);

        // logo odjede na nadpis menu
        float glide = EaseInOut(Mathf.Clamp01((t - GlideAt) / GlideTime));
        if (measured) group.anchoredPosition = Vector2.Lerp(Vector2.zero, groupFinal, glide);
        group.localScale = Vector3.one * Mathf.Lerp(LogoScale, 1f, glide);

        // odkryti menu
        float reveal = EaseOut(Mathf.Clamp01((t - HandoffAt) / 1.2f));
        dark.color = WithAlpha(Dark, 1f - reveal);
        vignette.color = WithAlpha(Color.white, 1f - Mathf.Clamp01((t - HandoffAt) / 1f));
        if (menu.BackgroundRect != null) menu.BackgroundRect.localScale = Vector3.one * Mathf.Lerp(1.06f, 1f, reveal);
        blocker.raycastTarget = t < HandoffAt;   // pri prechodu uz jde klikat do menu
        for (int i = 0; i < buttonFades.Count; i++)
        {
            float appear = EaseOut(Mathf.Clamp01((t - ButtonsAt - i * 0.09f) / 0.38f));
            if (buttonFades[i] != null) buttonFades[i].alpha = appear;
            var button = menu.HomeButtons[i];
            if (button != null) button.anchoredPosition = buttonRest[i] + new Vector2(-24f * (1f - appear), 0f);
        }
    }

    void Finish()
    {
        if (finished) return;
        finished = true;
        if (instance == this) instance = null;
        if (menu != null)
        {
            if (menu.Title != null) menu.Title.enabled = true;
            if (menu.TitleAccent != null) menu.TitleAccent.enabled = true;
            if (menu.BackgroundRect != null) menu.BackgroundRect.localScale = Vector3.one;
            for (int i = 0; i < buttonFades.Count; i++)
            {
                if (buttonFades[i] != null) buttonFades[i].alpha = 1f;
                var button = menu.HomeButtons[i];
                if (button != null) button.anchoredPosition = buttonRest[i];
            }
        }
        Destroy(gameObject);
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    static bool SkipPressed()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null && keyboard.anyKey.wasPressedThisFrame) return true;
        var mouse = Mouse.current;
        if (mouse != null && (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame)) return true;
        var pad = Gamepad.current;
        return pad != null && (pad.buttonSouth.wasPressedThisFrame || pad.buttonEast.wasPressedThisFrame || pad.startButton.wasPressedThisFrame);
    }

    void Play(AudioClip clip, float volume)
    {
        if (clip != null && sound != null) sound.PlayOneShot(clip, volume * GameSettings.EffectsVolume);
    }

    // Lesk: svetly pruh pres vrcholy pismen (barvy vrcholu TMP), pak zpet puvodni barvy.
    static int GlintStep(TextMeshProUGUI text, int from, int to, float progress, int state)
    {
        if (progress < 0f) return state;
        if (progress > 1f)
        {
            if (state == 1) text.ForceMeshUpdate();
            return 2;
        }
        text.ForceMeshUpdate();
        var info = text.textInfo;
        float min = float.MaxValue, max = float.MinValue;
        for (int i = from; i < to && i < info.characterCount; i++)
        {
            var c = info.characterInfo[i];
            if (!c.isVisible) continue;
            min = Mathf.Min(min, c.bottomLeft.x);
            max = Mathf.Max(max, c.topRight.x);
        }
        if (min > max) return 1;
        const float band = 70f;
        float x = Mathf.Lerp(min - band, max + band, progress);
        for (int i = from; i < to && i < info.characterCount; i++)
        {
            var c = info.characterInfo[i];
            if (!c.isVisible) continue;
            var mesh = info.meshInfo[c.materialReferenceIndex];
            for (int k = 0; k < 4; k++)
            {
                int v = c.vertexIndex + k;
                var p = mesh.vertices[v];
                float g = 1f - Mathf.Clamp01(Mathf.Abs(p.x + p.y * 0.35f - x) / band);
                g = g * g * (3f - 2f * g);
                var color = mesh.colors32[v];
                mesh.colors32[v] = Color32.Lerp(color, new Color32(GlintColor.r, GlintColor.g, GlintColor.b, color.a), g);
            }
        }
        text.UpdateVertexData(TMP_VertexDataUpdateFlags.Colors32);
        return 1;
    }

    static Color WithAlpha(Color color, float alpha) => new Color(color.r, color.g, color.b, alpha);
    static float EaseOut(float x) => 1f - (1f - x) * (1f - x) * (1f - x);
    static float EaseInOut(float x) => x < 0.5f ? 4f * x * x * x : 1f - Mathf.Pow(-2f * x + 2f, 3f) / 2f;
    static float EaseOutBack(float x)
    {
        const float c1 = 1.56f, c3 = c1 + 1f;
        return 1f + c3 * Mathf.Pow(x - 1f, 3f) + c1 * Mathf.Pow(x - 1f, 2f);
    }

    // ---------------- textury (vytvori se jednou) ----------------

    static Sprite crosshair, dot, vignetteSprite;

    // Zamerovac 340x340 (jako v nahledu): kruh r 118, carkovany kruh r 150, ctyri carky 88-160 od stredu.
    static Sprite CrosshairSprite
    {
        get
        {
            if (crosshair != null) return crosshair;
            const int size = 320;
            const float units = 340f;
            float k = size / units;   // pixelu na jednotku
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float px = (x + 0.5f - size * 0.5f) / k, py = (y + 0.5f - size * 0.5f) / k;
                    float r = Mathf.Sqrt(px * px + py * py);
                    float a = Mathf.Clamp01((2f - Mathf.Abs(r - 118f)) * k + 0.5f);
                    float outer = Mathf.Abs(r - 150f);
                    if (outer < 2f)
                    {
                        float arc = (Mathf.Atan2(py, px) + Mathf.PI) * 150f;
                        if (arc % 20f < 6f) a = Mathf.Max(a, Mathf.Clamp01((1f - outer) * k + 0.5f) * 0.25f);
                    }
                    float ax = Mathf.Abs(px), ay = Mathf.Abs(py);
                    a = Mathf.Max(a, Mathf.Max(Tick(ax, ay, k), Tick(ay, ax, k)));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            return crosshair = MakeSprite("Intro zamerovac", size, pixels);
        }
    }

    static float Tick(float across, float along, float k) =>
        Mathf.Clamp01((2.5f - across) * k + 0.5f) * Mathf.Clamp01((along - 88f) * k + 0.5f) * Mathf.Clamp01((160f - along) * k + 0.5f);

    static Sprite DotSprite
    {
        get
        {
            if (dot != null) return dot;
            const int size = 32;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = x + 0.5f - size * 0.5f, dy = y + 0.5f - size * 0.5f;
                    float a = Mathf.Clamp01(size * 0.5f - 0.5f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            return dot = MakeSprite("Intro tecka", size, pixels);
        }
    }

    // Tmave okraje obrazu (jako radial-gradient v nahledu): pruhledny stred, k rohum 55 % cerne.
    static Sprite VignetteSprite
    {
        get
        {
            if (vignetteSprite != null) return vignetteSprite;
            const int size = 64;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                    float e = Mathf.Sqrt(u * u + v * v) / Mathf.Sqrt(2f);
                    float a = 0.55f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 1f, e));
                    pixels[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(a * 255f));
                }
            return vignetteSprite = MakeSprite("Intro vineta", size, pixels);
        }
    }

    static Sprite MakeSprite(string name, int size, Color32[] pixels)
    {
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear,
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        var sprite = Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}

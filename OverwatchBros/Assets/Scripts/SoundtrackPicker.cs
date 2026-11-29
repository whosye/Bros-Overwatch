using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

internal sealed class SoundtrackPicker
{
    const float Width = 516f;
    const float CardHeight = 110f;
    const float RowHeight = 76f;
    const string Covers = "UI/MusicKits/";
    static readonly Vector2 TopRight = Vector2.one;
    static readonly Color Gold = new(.96f, .69f, .39f);
    static readonly Color Border = new(.45f, .34f, .22f);
    static readonly Color Plate = new(.09f, .105f, .088f, .99f);
    static readonly Color Row = new(.135f, .146f, .123f);
    static readonly Color SelectedRow = new(.13f, .23f, .15f);
    static Texture2D recordTexture;

    GameObject overlay;
    RectTransform card, record, arrow;
    TextMeshProUGUI kitName, status;
    readonly RectTransform[] meterBars = new RectTransform[29];
    float meterEnergy, nextMeterFrame;
    MusicCueLibrary.Soundtrack displayed;
    public bool IsOpen => overlay != null;

    internal static void PlaceTopRight(RectTransform rect, Vector2 offset)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = TopRight;
        rect.anchoredPosition = offset;
    }

    public Button BuildCard(Transform parent)
    {
        card = MenuStyle.Box(parent, "NowPlaying", Vector2.zero, new Vector2(Width, CardHeight),
            new Color(0, 0, 0, .42f)).rectTransform;
        PlaceTopRight(card, new Vector2(-36, -94));
        var trigger = MenuStyle.Button(card, "", Vector2.up * 4, new Vector2(Width, CardHeight), () =>
        {
            if (IsOpen) Close();
            else Open(parent, compact: true);
        });
        trigger.name = "SoundtrackDropdown";
        var face = Frame((Image)trigger.targetGraphic, Plate, Border);
        record = Artwork(trigger.transform, "Vinyl", new Vector2(-190, 0), 112, Record);

        status = MenuStyle.Text(face.transform, "PlaybackStatus", "", new Vector2(12, 32),
            new Vector2(242, 22), 16, Gold);
        status.characterSpacing = 2.4f;
        kitName = MenuStyle.Text(face.transform, "CurrentMusicKit", "", new Vector2(12, 3),
            new Vector2(242, 40), 34);
        SetTitleType(kitName, 23, 34);

        var meter = UiKit.MakeImage(face.transform, "Equalizer", Color.clear, MenuStyle.Center,
            new Vector2(3, -29), new Vector2(224, 18));
        for (int i = 0; i < meterBars.Length; i++)
        {
            float x = (i + .5f) * 224f / meterBars.Length - 112f;
            var tint = Color.Lerp(new Color(.60f, .34f, .19f), Gold,
                Mathf.Sin((i + 1f) * Mathf.PI / (meterBars.Length + 1f)));
            var bar = UiKit.MakeImage(meter.transform, "Bar", tint, MenuStyle.Center, new Vector2(x, 0), new Vector2(4, 18));
            meterBars[i] = bar.rectTransform;
            meterBars[i].localScale = new Vector3(1, .16f, 1);
        }

        var arrowBox = MenuStyle.Box(face.transform, "DropdownArrow", new Vector2(219, 0),
            new Vector2(46, 46), new Color(.22f, .20f, .15f));
        arrow = DrawMark(arrowBox.transform, "Chevron", Vector2.zero, MenuStyle.Cream, check: false);
        var mute = MainMenuUI.BuildMusicToggle(card, new Vector2(165, 4));
        Tick();
        return mute;
    }

    public void Tick()
    {
        var selected = MusicCueLibrary.Selection;
        if (displayed != selected)
        {
            displayed = selected;
            kitName.text = selected.label;
        }

        bool muted = !GameSettings.MusicEnabled || GameSettings.MusicVolume <= 0f || GameSettings.Volume <= 0f;
        bool playing = !muted && (AdaptiveMusic.MenuCueActive || MenuMusic.IsPlaying);
        string label = playing ? "PRÁVĚ HRAJE" : muted ? "HUDBA ZTIŠENÁ" : "MUSIC KIT";
        if (status.text != label) status.text = label;
        if (playing) record.Rotate(0, 0, -38f * Time.unscaledDeltaTime);
        AnimateMeter(playing);
    }

    void AnimateMeter(bool playing)
    {
        float now = Time.unscaledTime;
        if (now < nextMeterFrame || (!playing && meterEnergy <= 0f)) return;
        nextMeterFrame = now + 1f / 30;
        meterEnergy = Mathf.MoveTowards(meterEnergy, playing ? 1f : 0f, .13f);
        for (int i = 0; i < meterBars.Length; i++)
        {
            float wave = .5f + .27f * Mathf.Sin(now * 12f - i * .79f) +
                .20f * Mathf.Sin(now * 19f + i * 1.63f);
            float envelope = Mathf.Sin((i + 3f) * Mathf.PI / (meterBars.Length + 5f));
            float height = Mathf.Lerp(.16f, (.24f + .76f * wave) * envelope, meterEnergy);
            meterBars[i].localScale = new Vector3(1, height, 1);
        }
    }

    public void Open(Transform parent, bool compact = false)
    {
        Close();
        var choices = MusicCueLibrary.Options;
        var selected = MusicCueLibrary.Selection;
        overlay = new GameObject("MusicChoices", typeof(RectTransform));
        overlay.transform.SetParent(parent, false);
        UiKit.Stretch((RectTransform)overlay.transform);

        var dismiss = UiKit.MakeButton(overlay.transform, "", MenuStyle.Center, Vector2.zero, Vector2.zero, Close,
            new Color(.03f, .036f, .028f, compact ? .24f : .78f));
        dismiss.transition = Selectable.Transition.None;
        var navigation = dismiss.navigation;
        navigation.mode = Navigation.Mode.None;
        dismiss.navigation = navigation;
        UiKit.Stretch((RectTransform)dismiss.transform);

        int visibleRows = Mathf.Min(7, choices.Count);
        float height = visibleRows * RowHeight;
        float width = compact ? Width : 588f;
        var frame = MenuStyle.Box(overlay.transform, "MusicChoicesPanel", Vector2.zero,
            new Vector2(width, height + 78f), Border);
        frame.raycastTarget = true;
        if (compact)
        {
            PlaceTopRight(frame.rectTransform, new Vector2(-36, -216));
            card.SetAsLastSibling();
            arrow.localRotation = Quaternion.Euler(0, 0, 180f);
        }
        var panel = Frame(frame, Plate, Border);
        MenuStyle.Text(panel.transform, "Title", "Vyber music kit", new Vector2(-24, height / 2f + 12),
            new Vector2(width - 76, 44), 32, MenuStyle.Cream);
        var close = MenuStyle.Button(panel.transform, "×", new Vector2(width / 2f - 42, height / 2f + 12),
            new Vector2(42, 36), Close, false, 27);
        ((Image)close.targetGraphic).color = new Color(.22f, .20f, .15f);

        var viewport = UiKit.MakeImage(panel.transform, "MusicChoicesViewport", Color.clear, MenuStyle.Center,
            new Vector2(0, -24), new Vector2(width - 24, height));
        viewport.raycastTarget = true;
        viewport.gameObject.AddComponent<RectMask2D>();
        var content = new GameObject("MusicOptions", typeof(RectTransform)).GetComponent<RectTransform>();
        content.SetParent(viewport.transform, false);
        content.anchorMin = new Vector2(0, 1);
        content.anchorMax = Vector2.one;
        content.pivot = new Vector2(.5f, 1);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = new Vector2(0, choices.Count * RowHeight);

        var scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport.rectTransform;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.vertical = choices.Count > visibleRows;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 42;
        if (scroll.vertical) BuildScrollbar(panel.transform, scroll, width, height);

        int selectedIndex = 0;
        for (int i = 0; i < choices.Count; i++)
        {
            var choice = choices[i];
            bool isSelected = choice == selected;
            if (isSelected) selectedIndex = i;
            BuildRow(content, choice, i, width - (scroll.vertical ? 44 : 32), isSelected);
        }
        if (scroll.vertical)
        {
            Canvas.ForceUpdateCanvases();
            int firstRow = Mathf.Max(0, selectedIndex - visibleRows + 1);
            scroll.verticalNormalizedPosition = 1f - (float)firstRow / (choices.Count - visibleRows);
        }
    }

    void BuildRow(Transform content, MusicCueLibrary.Soundtrack choice, int index, float width, bool selected)
    {
        var button = MenuStyle.Button(content, "", Vector2.zero, new Vector2(width, RowHeight - 7), () =>
        {
            MusicCueLibrary.Select(choice.id);
            Close();
            if (card != null) Tick();
        });
        button.name = "MusicKit " + choice.id;
        var rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(.5f, 1);
        rect.anchoredPosition = new Vector2(-3, -(index + .5f) * RowHeight);
        var face = Frame((Image)button.targetGraphic, selected ? SelectedRow : Row, selected ? Gold : Border);
        float left = -width / 2f;
        Artwork(face.transform, "SleeveRecord", new Vector2(left + 66, 0), 59, Record);
        var sleeve = MenuStyle.Box(face.transform, "Sleeve", new Vector2(left + 39, 0),
            new Vector2(57, 57), Border);
        string stem = choice.id == MusicCueLibrary.Original ? "bros_overwatch_live_improv" : Path.GetFileNameWithoutExtension(choice.id);
        var texture = choice.cover;
        if (texture == null) texture = Resources.Load<Texture2D>(Covers + stem);
        if (texture != null) Artwork(sleeve.transform, "Cover", Vector2.zero, 53, texture);
        else BuildPlaceholder(sleeve.transform, choice.label);
        var title = MenuStyle.Text(face.transform, "MusicKitName", choice.label, new Vector2(30, 0),
            new Vector2(width - 168, 52), 30);
        SetTitleType(title, 20, 30);
        if (selected) DrawMark(face.transform, "Selected", new Vector2(width / 2f - 32, 1), Gold, check: true);
    }

    static Image Frame(Image border, Color fill, Color edge)
    {
        border.color = edge;
        var image = MenuStyle.Box(border.transform, "Surface", Vector2.zero, Vector2.zero, fill);
        UiKit.Stretch(image.rectTransform);
        image.rectTransform.offsetMin = Vector2.one;
        image.rectTransform.offsetMax = -Vector2.one;
        return image;
    }

    static void SetTitleType(TextMeshProUGUI title, float minimum, float maximum)
    {
        if (MenuStyle.DisplayFont != null) title.font = MenuStyle.DisplayFont;
        title.enableAutoSizing = true;
        title.fontSizeMin = minimum;
        title.fontSizeMax = maximum;
    }

    static void BuildPlaceholder(Transform parent, string label)
    {
        uint hash = 0;
        foreach (char letter in label) hash = unchecked(hash * 31 + letter);
        var inset = MenuStyle.Box(parent, "Placeholder", Vector2.zero, new Vector2(53, 53),
            Color.HSVToRGB(hash % 360 / 360f, .48f, .35f));
        var icon = new GameObject("Note", typeof(RectTransform), typeof(MenuMusicIcon));
        icon.transform.SetParent(inset.transform, false);
        icon.GetComponent<MenuMusicIcon>().raycastTarget = false;
        icon.GetComponent<MenuMusicIcon>().color = MenuStyle.Cream;
    }

    static RectTransform Artwork(Transform parent, string name, Vector2 position, float size, Texture2D texture)
    {
        var obj = new GameObject(name, typeof(RectTransform), typeof(RawImage));
        obj.transform.SetParent(parent, false);
        var rect = (RectTransform)obj.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = MenuStyle.Center;
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(size, size);
        var image = obj.GetComponent<RawImage>();
        image.texture = texture;
        image.raycastTarget = false;
        float aspect = (float)texture.width / texture.height;
        float w = Mathf.Min(1f, 1f / aspect), h = Mathf.Min(1f, aspect);
        image.uvRect = new Rect((1f - w) / 2f, (1f - h) / 2f, w, h);
        return rect;
    }

    static RectTransform DrawMark(Transform parent, string name, Vector2 position, Color color, bool check)
    {
        var mark = UiKit.MakeImage(parent, name, Color.clear, MenuStyle.Center, position, new Vector2(24, 24));
        var left = UiKit.MakeImage(mark.transform, "Left", color, MenuStyle.Center,
            new Vector2(-4, -1), new Vector2(11, 2.6f));
        var right = UiKit.MakeImage(mark.transform, "Right", color, MenuStyle.Center,
            new Vector2(check ? 4.5f : 3.5f, check ? 1.5f : -1), new Vector2(check ? 16 : 11, 2.6f));
        left.rectTransform.localRotation = Quaternion.Euler(0, 0, -42);
        right.rectTransform.localRotation = Quaternion.Euler(0, 0, 42);
        return mark.rectTransform;
    }

    static void BuildScrollbar(Transform parent, ScrollRect scroll, float width, float height)
    {
        var track = MenuStyle.Box(parent, "ScrollTrack", new Vector2(width / 2f - 13, -24),
            new Vector2(8, height - 10), Row);
        track.raycastTarget = true;
        var handle = MenuStyle.Box(track.transform, "ScrollHandle", Vector2.zero, Vector2.zero, Border);
        UiKit.Stretch(handle.rectTransform);
        var bar = track.gameObject.AddComponent<Scrollbar>();
        bar.targetGraphic = handle;
        bar.handleRect = handle.rectTransform;
        bar.direction = Scrollbar.Direction.BottomToTop;
        scroll.verticalScrollbar = bar;
    }

    // The highlight rotates with the grooves so movement stays visible at menu scale.
    static Texture2D Record
    {
        get
        {
            if (recordTexture != null) return recordTexture;
            const int size = 192;
            recordTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
                { name = "Music kit vinyl", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + .5f) / (size * .5f) - 1f, dy = (y + .5f) / (size * .5f) - 1f;
                float radius = Mathf.Sqrt(dx * dx + dy * dy);
                float angle = Mathf.Atan2(dy, dx);
                float groove = .024f * (1f + Mathf.Sin(radius * 310f + .25f * Mathf.Sin(angle * 3f)));
                float sheen = .19f * Mathf.Pow(Mathf.Abs(Mathf.Cos(angle + .8f)), 14f);
                float shade = .038f + groove + sheen;
                var pixel = new Color(shade, shade * 1.04f, shade * 1.12f);
                float rim = Mathf.Clamp01(1f - Mathf.Abs(radius - .944f) * 170f);
                pixel = Color.Lerp(pixel, Gold, rim * (.3f + .7f * Mathf.Max(0, Mathf.Sin(angle - .4f))));
                if (radius < .30f)
                {
                    float light = .74f + dy * .42f + dx * .22f;
                    pixel = Color.Lerp(new Color(.45f, .19f, .10f), Gold, light);
                    if (Mathf.Abs(radius - .235f) < .012f) pixel *= .70f;
                    if (radius < .035f) pixel = Plate;
                }
                pixel.a = Mathf.Clamp01((.965f - radius) * size * .5f);
                pixels[y * size + x] = pixel;
            }
            recordTexture.SetPixels32(pixels);
            recordTexture.Apply(false, true);
            return recordTexture;
        }
    }

    public void Close()
    {
        if (overlay == null) return;
        overlay.SetActive(false);
        if (Application.isPlaying) Object.Destroy(overlay);
        else Object.DestroyImmediate(overlay);
        overlay = null;
        if (arrow != null) arrow.localRotation = Quaternion.identity;
    }
}

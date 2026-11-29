using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public sealed class MusicCueLibrary : ScriptableObject
{
    public const string Original = "@original";
    public const string TrackPrefix = "Bros Overwatch Theme_";
    const string DefaultSoundtrack = TrackPrefix + "AI_Arcade.mp3";
    const string DuplicateOriginal = TrackPrefix + "Original.mp3";
    public const string ResourceName = "MusicCueLibrary";
    const string Preference = "settings.soundtrackVersion";

    [Serializable]
    public class Track
    {
        public string id;
        public string label;
        public AudioClip clip;
        public Texture2D cover;
    }

    public sealed class Soundtrack
    {
        public readonly string id, label;
        public readonly AudioClip main;
        public readonly Texture2D cover;
        internal readonly Dictionary<string, AudioClip> sources = new(StringComparer.OrdinalIgnoreCase);

        internal Soundtrack(string id, string label, AudioClip main = null, Texture2D cover = null)
        {
            this.id = id;
            this.label = label;
            this.main = main;
            this.cover = cover;
        }
    }

    public readonly struct Playback
    {
        public readonly AudioClip clip;
        public readonly Cue cue;

        public Playback(AudioClip clip, Cue cue)
        {
            this.clip = clip;
            this.cue = cue;
        }
    }

    [Serializable]
    public class Effect
    {
        public string kind;
        public float from, to, fadeIn, fadeOut, amount, delay, feedback;
    }

    [Serializable]
    public class Cue
    {
        public string id, source;
        public bool enabled, loop;
        public float start, end, fadeIn, fadeOut;
        public Effect[] effects;
    }

    [Serializable]
    class Version
    {
        public string id;
        public bool useShared;
        public Cue[] cues;
    }

    [Serializable]
    class Profile
    {
        public int schemaVersion;
        public Cue[] shared;
        public Version[] versions;
    }

    public TextAsset timing;
    public Texture2D originalCover;
    public Track[] tracks = Array.Empty<Track>();

    static MusicCueLibrary library;
    static bool loaded;
    static string selectedId;
    static Profile profile;
    static Soundtrack originalOption;
    static Soundtrack[] options;
    internal static int TimingRevision { get; private set; }
#if UNITY_EDITOR
    static string importedTiming;
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        library = null;
        loaded = false;
        selectedId = null;
        profile = null;
        originalOption = null;
        options = null;
        TimingRevision = 0;
#if UNITY_EDITOR
        importedTiming = null;
#endif
    }

    public static IReadOnlyList<Soundtrack> Options
    {
        get { EnsureLoaded(); return options; }
    }

    public static Soundtrack Selection
    {
        get
        {
            EnsureLoaded();
            selectedId ??= PlayerPrefs.GetString(Preference, DefaultSoundtrack);
            return FindSoundtrack(selectedId);
        }
    }

    public static Soundtrack FindSoundtrack(string id)
    {
        EnsureLoaded();
        return Array.Find(options, option => SameVersion(option.id, id)) ?? originalOption;
    }

    public static void Select(string id)
    {
        EnsureLoaded();
        if (Array.Find(options, item => item.id == id) == null) return;
        selectedId = id;
        PlayerPrefs.SetString(Preference, id);
        PlayerPrefs.Save();
    }

    public static Dictionary<string, Playback> Resolve(Soundtrack soundtrack, AudioClip original)
    {
        EnsureLoaded();
        var result = new Dictionary<string, Playback>(StringComparer.Ordinal);
        if (profile == null) return result;
        var main = soundtrack.id == Original ? original : soundtrack.main;
        var version = Array.Find(profile.versions ?? Array.Empty<Version>(), item => item != null && SameVersion(item.id, soundtrack.id));
        if (version?.useShared ?? soundtrack.id != Original) Add(profile.shared);
        Add(version?.cues);
        return result;

        void Add(Cue[] list)
        {
            if (list == null) return;
            foreach (var cue in list)
            {
                if (cue == null || string.IsNullOrEmpty(cue.id)) continue;
                var clip = main;
                if (!string.IsNullOrEmpty(cue.source)) soundtrack.sources.TryGetValue(cue.source, out clip);
                if (clip != null && Valid(cue, clip.length)) result[cue.id] = new Playback(clip, cue);
                else
                {
                    if (cue.enabled && cue.id == "menu")
                        Debug.LogWarning(clip == null
                            ? $"[Hudba] {soundtrack.label}: chybí stopa pro hlavní menu ({cue.source})."
                            : $"[Hudba] {soundtrack.label}: úsek menu {cue.start:0.###}–{cue.end:0.###} s neodpovídá délce stopy {clip.length:0.###} s.");
                    result.Remove(cue.id);
                }
            }
        }
    }

    // Browser and Unity MP3 decoders may differ by a few padding frames at the end.
    static bool Valid(Cue cue, float duration) => cue.enabled &&
        Finite(cue.start) && Finite(cue.end) && cue.start >= 0f &&
        Mathf.Min(cue.end, duration) - cue.start >= .0099f && cue.end <= duration + .1f;

    static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    static bool SameVersion(string a, string b) =>
        string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

    public static bool TryGetTrackParts(string filename, out string version, out string source)
    {
        version = null;
        source = null;
        if (string.IsNullOrEmpty(filename) || filename.Length > 120 || !filename.StartsWith(TrackPrefix, StringComparison.Ordinal) ||
            string.Equals(filename, DuplicateOriginal, StringComparison.OrdinalIgnoreCase))
            return false;
        var stem = Path.GetFileNameWithoutExtension(filename).Substring(TrackPrefix.Length);
        int separator = stem.IndexOf("__", StringComparison.Ordinal);
        version = separator < 0 ? stem : stem.Substring(0, separator);
        if (string.IsNullOrWhiteSpace(version.Replace('_', ' '))) return false;
        if (separator < 0) return !string.Equals(version, Original, StringComparison.OrdinalIgnoreCase);
        source = stem.Substring(separator + 2);
        return source.Length <= 100 && !string.IsNullOrWhiteSpace(source.Replace('_', ' ')) &&
            !source.Contains("__");
    }

    static void EnsureLoaded()
    {
        if (loaded) return;
        loaded = true;
        library = Resources.Load<MusicCueLibrary>(ResourceName);
        originalOption = new Soundtrack(Original, "Originál", cover: library != null ? library.originalCover : null);
        options = new[] { originalOption };
        if (library == null) return;

        var groups = new Dictionary<string, Soundtrack>(StringComparer.OrdinalIgnoreCase) { [Original] = originalOption };
        var tracks = (Track[])(library.tracks ?? Array.Empty<Track>()).Clone();
        Array.Sort(tracks, (a, b) => StringComparer.Ordinal.Compare(a?.id, b?.id));
        foreach (var track in tracks)
        {
            if (track?.clip == null || !TryGetTrackParts(track.id, out var version, out var source) || source != null ||
                groups.ContainsKey(version)) continue;
            groups.Add(version, new Soundtrack(track.id, track.label, track.clip, track.cover));
        }
        foreach (var track in tracks)
        {
            if (track?.clip == null || !TryGetTrackParts(track.id, out var version, out var source) ||
                source == null || !groups.TryGetValue(version, out var soundtrack)) continue;
            soundtrack.sources.TryAdd(source, track.clip);
        }
        var choices = new List<Soundtrack>(groups.Values);
        choices.Remove(originalOption);
        choices.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.label, b.label));
        choices.Insert(0, originalOption);
        options = choices.ToArray();
        if (library.timing == null) return;
        string timingText = library.timing.text;
        ReadTiming(timingText);
#if UNITY_EDITOR
        importedTiming = timingText;
#endif
    }

#if UNITY_EDITOR
    // Unity can reimport a cue sheet after entering Play Mode. Keep the kit and refresh its ranges.
    public static void ReloadEditorTiming(TextAsset timing)
    {
        if (!Application.isPlaying || !loaded || timing == null) return;
        string timingText = timing.text;
        if (timingText == importedTiming) return;
        importedTiming = timingText;
        ReadTiming(timingText);
    }
#endif

    static void ReadTiming(string text)
    {
        try
        {
            var parsed = JsonUtility.FromJson<Profile>(text);
            if (parsed?.schemaVersion == 1)
            {
                profile = parsed;
                TimingRevision++;
            }
            else Debug.LogWarning("[Hudba] Nepodporovaná verze cues.json.");
        }
        catch (ArgumentException error)
        {
            Debug.LogWarning("[Hudba] Časování se nepodařilo načíst. " + error.Message);
        }
    }
}

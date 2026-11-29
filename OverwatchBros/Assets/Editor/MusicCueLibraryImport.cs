using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

[InitializeOnLoad]
public sealed class MusicCueLibraryImport : AssetPostprocessor, IPreprocessBuildWithReport
{
    const string Folder = "Assets/Audio/Music/Bros Overwatch Theme";
    const string Timing = Folder + "/cues.json";
    const string Catalog = "Assets/Resources/MusicCueLibrary.asset";
    const string Menu = "BrosOverwatch/Hudba/Obnovit katalog skladeb";
    static readonly string[] Extensions = { ".mp3", ".ogg", ".wav", ".aif", ".aiff" };
    static readonly string[] CoverExtensions = { ".png", ".jpg", ".jpeg" };
    public int callbackOrder => -5;

    static MusicCueLibraryImport()
    {
        if (!AssetDatabase.IsAssetImportWorkerProcess()) QueueRefresh();
    }

    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
    {
        if (new[] { imported, deleted, moved, movedFrom }.Any(paths =>
            paths.Any(path => path == Folder || path.StartsWith(Folder + "/", StringComparison.Ordinal))))
            QueueRefresh();
    }

    static void QueueRefresh()
    {
        EditorApplication.delayCall -= Refresh;
        EditorApplication.delayCall += Refresh;
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        Refresh();
    }

    [MenuItem(Menu)]
    public static void Refresh()
    {
        if (!AssetDatabase.IsValidFolder(Folder)) return;
        var timing = AssetDatabase.LoadAssetAtPath<TextAsset>(Timing);
        MusicCueLibrary.ReloadEditorTiming(timing);
        var originalCover = LoadCover(Folder + "/" + MusicCueLibrary.TrackPrefix + "Original");
        var tracks = AssetDatabase.FindAssets("t:AudioClip", new[] { Folder })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(IsTrack)
            .Select(ImportTrack)
            .Where(track => track.clip != null)
            .OrderBy(track => track.label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(track => track.id, StringComparer.Ordinal)
            .ToArray();
        var catalog = AssetDatabase.LoadAssetAtPath<MusicCueLibrary>(Catalog);
        if (catalog == null)
        {
            catalog = ScriptableObject.CreateInstance<MusicCueLibrary>();
            AssetDatabase.CreateAsset(catalog, Catalog);
        }
        if (catalog.timing == timing && catalog.originalCover == originalCover && catalog.tracks.Length == tracks.Length &&
            catalog.tracks.Zip(tracks, (a, b) => a != null && a.id == b.id && a.label == b.label &&
                a.clip == b.clip && a.cover == b.cover).All(equal => equal))
            return;

        catalog.timing = timing;
        catalog.originalCover = originalCover;
        catalog.tracks = tracks;
        EditorUtility.SetDirty(catalog);
        AssetDatabase.SaveAssetIfDirty(catalog);
    }

    static MusicCueLibrary.Track ImportTrack(string path)
    {
        if (AssetImporter.GetAtPath(path) is AudioImporter audio)
        {
            var settings = audio.defaultSampleSettings;
            if (settings.loadType != AudioClipLoadType.DecompressOnLoad || settings.preloadAudioData || !audio.loadInBackground)
            {
                settings.loadType = AudioClipLoadType.DecompressOnLoad;
                settings.preloadAudioData = false;
                audio.defaultSampleSettings = settings;
                audio.loadInBackground = true;
                audio.SaveAndReimport();
            }
        }
        var id = Path.GetFileName(path);
        MusicCueLibrary.TryGetTrackParts(id, out _, out var source);
        return new MusicCueLibrary.Track
        {
            id = id,
            label = Path.GetFileNameWithoutExtension(path).Substring(MusicCueLibrary.TrackPrefix.Length).Replace('_', ' ').Trim(),
            clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path),
            cover = source == null ? LoadCover(Path.ChangeExtension(path, null)) : null,
        };
    }

    static Texture2D LoadCover(string pathWithoutExtension)
    {
        foreach (var extension in CoverExtensions)
        {
            var cover = AssetDatabase.LoadAssetAtPath<Texture2D>(pathWithoutExtension + extension);
            if (cover != null) return cover;
        }
        return null;
    }

    static bool IsTrack(string path)
    {
        if (!path.StartsWith(Folder + "/", StringComparison.Ordinal) || path.IndexOf('/', Folder.Length + 1) >= 0 ||
            !Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) return false;
        return MusicCueLibrary.TryGetTrackParts(Path.GetFileName(path), out _, out _);
    }
}

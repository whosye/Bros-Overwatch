using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Zvuky, ktere se nenacitaji predem (Preload Audio Data vypnuto - hlasky hrdinu, zvuky schopnosti...), se nactou az pri
// prvnim prehrani. Bez "Load In Background" se pri tom nacteni a rozbaleni zastavi hlavni vlakno (PerfLogger: zaseky
// 12-25 ms u schopnosti s hlaskou, Loading.ReadObject). S nim se klip nacte na pozadi a zahraje, jakmile je hotovy
// (HeroVoice.Preload je navic nacita uz pri vyberu hrdiny).
// Nastavi se samo: po nacteni skriptu u vsech takovych klipu (pak uz neni co menit) a u kazdeho nove importovaneho.
// Streamovane klipy (Streaming) a klipy nacitane predem se nemeni.
public class AudioBackgroundLoad : AssetPostprocessor
{
    [InitializeOnLoadMethod]
    static void Init() => EditorApplication.delayCall += FixAll;

    static void FixAll()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling || EditorApplication.isUpdating)
        {
            EditorApplication.delayCall += FixAll;
            return;
        }
        var paths = new List<string>();
        foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { "Assets" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (Needs(AssetImporter.GetAtPath(path) as AudioImporter)) paths.Add(path);
        }
        if (paths.Count == 0) return;
        Fix(paths);
        Debug.Log($"[Zvuky] Nacitani na pozadi (Load In Background) zapnuto u {paths.Count} zvuku - pri prvnim prehrani uz nezastavi hru.");
    }

    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
    {
        List<string> fix = null;
        foreach (var path in imported)
            if (Needs(AssetImporter.GetAtPath(path) as AudioImporter))
                (fix ??= new List<string>()).Add(path);
        if (fix != null) EditorApplication.delayCall += () => Fix(fix);
    }

    static bool Needs(AudioImporter importer)
    {
        if (importer == null || importer.loadInBackground) return false;
        var settings = importer.ContainsSampleSettingsOverride("Standalone")
            ? importer.GetOverrideSampleSettings("Standalone") : importer.defaultSampleSettings;
        return !settings.preloadAudioData && settings.loadType != AudioClipLoadType.Streaming;
    }

    static void Fix(List<string> paths)
    {
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var path in paths)
            {
                var importer = AssetImporter.GetAtPath(path) as AudioImporter;
                if (!Needs(importer)) continue;
                importer.loadInBackground = true;
                importer.SaveAndReimport();
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
    }
}

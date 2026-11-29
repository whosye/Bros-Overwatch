using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

// Shared by the batch launcher and Unity's Build and Run.
public sealed class GameBuildContent : IPreprocessBuildWithReport, IProcessSceneWithReport, IPostprocessBuildWithReport
{
    internal const string MainScene = "Assets/Scenes/SampleScene.unity";
    const string LightingFolder = "Assets/Scenes/SampleScene";
    const string LightingData = LightingFolder + "/LightingData.asset";
    const string Timing = "Assets/Audio/Music/Bros Overwatch Theme/cues.json";
    const string Catalog = "Assets/Resources/MusicCueLibrary.asset";
    const string VerifiedSceneCache = "Library/BrosOverwatch.SampleScene.Windows64.verified";
    const ImportAssetOptions Sync = ImportAssetOptions.ForceSynchronousImport;
    public int callbackOrder => -100;

    static string[] lightmaps;
    static string[] tracks;
    static string[] covers;
    static bool checkedScene;
    static string sceneHash, cuesHash, sceneFingerprint;

    [InitializeOnLoadMethod]
    static void RegisterBuildHandler() => BuildPlayerWindow.RegisterBuildPlayerHandler(BuildFromWindow);

    static void BuildFromWindow(BuildPlayerOptions options) =>
        BuildPlayerWindow.DefaultBuildMethods.BuildPlayer(PrepareWindowOptions(options));

    internal static BuildPlayerOptions PrepareWindowOptions(BuildPlayerOptions options)
    {
        if (options.target != BuildTarget.StandaloneWindows64) return options;
        if (options.scenes == null || !options.scenes.Contains(MainScene))
            throw new BuildFailedException("V seznamu scén build profilu povol SampleScene.");
        if (!WasSceneVerified(SceneFingerprint()))
            options.options |= BuildOptions.CleanBuildCache;
        return options;
    }

    public void OnPreprocessBuild(BuildReport report)
    {
        checkedScene = false;
        AssetDatabase.Refresh(Sync);
        AssetDatabase.ImportAsset(Timing, Sync | ImportAssetOptions.ForceUpdate);
        MusicCueLibraryImport.Refresh();
        var catalog = AssetDatabase.LoadAssetAtPath<MusicCueLibrary>(Catalog);
        if (catalog == null || catalog.timing == null || catalog.timing.text != File.ReadAllText(Timing))
            throw new BuildFailedException("Hudební katalog v Unity neodpovídá uloženému cues.json.");
        tracks = catalog.tracks.Select(track => AssetDatabase.GetAssetPath(track.clip)).ToArray();
        covers = catalog.tracks.Select(track => track.cover).Append(catalog.originalCover)
            .Where(cover => cover != null).Select(cover => AssetDatabase.GetAssetPath(cover)).ToArray();

        bool hasBake = File.ReadLines(MainScene)
            .Any(line => line.StartsWith("  m_LightingDataAsset: {fileID: 112000000", StringComparison.Ordinal));
        lightmaps = hasBake
            ? Directory.GetFiles(LightingFolder, "Lightmap-*_comp_light.exr").Select(path => path.Replace('\\', '/'))
                .OrderBy(path => path, StringComparer.Ordinal).ToArray()
            : Array.Empty<string>();
        if (hasBake)
        {
            foreach (var texture in Directory.GetFiles(LightingFolder, "Lightmap-*").Where(path => !path.EndsWith(".meta", StringComparison.Ordinal)))
                AssetDatabase.ImportAsset(texture.Replace('\\', '/'), Sync | ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(LightingData, Sync | ImportAssetOptions.ForceUpdate);
            AssetDatabase.ImportAsset(MainScene, Sync | ImportAssetOptions.ForceUpdate);
            if (lightmaps.Length == 0 || AssetDatabase.LoadAssetAtPath<LightingDataAsset>(LightingData) == null)
                throw new BuildFailedException("SampleScene odkazuje na bake, ale Unity nemá importované lightmapy.");
        }
        sceneHash = Hash(MainScene);
        cuesHash = Hash(Timing);
        sceneFingerprint = SceneFingerprint();
        Debug.Log($"[Build] Připraveno {lightmaps.Length} lightmap, {tracks.Length} hudebních stop a {covers.Length} obalů.");
    }

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null || scene.path != MainScene || lightmaps == null) return;
        if (lightmaps.Length == 0)
        {
            checkedScene = true;
            return;
        }
        var imported = LightmapSettings.lightmaps.Select(map => AssetDatabase.GetAssetPath(map.lightmapColor)).ToArray();
        var missing = lightmaps.Except(imported, StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
            throw new BuildFailedException("Ve scéně pro build chybí lightmapy: " + string.Join(", ", missing.Select(Path.GetFileName)));
        foreach (var name in new[] { "Map-Domasov", "Map_DomasovPush" })
        {
            var map = scene.GetRootGameObjects().FirstOrDefault(root => root.name == name);
            if (map == null || !map.GetComponentsInChildren<MeshRenderer>(true)
                .Any(renderer => renderer.lightmapIndex >= 0 && renderer.lightmapIndex < imported.Length))
                throw new BuildFailedException($"Ve scéně pro build nemá {name} přiřazenou žádnou lightmapu.");
        }
        checkedScene = true;
    }

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.platform != BuildTarget.StandaloneWindows64 || report.summary.result == BuildResult.Failed ||
            report.summary.result == BuildResult.Cancelled)
            return;
        if (sceneHash != Hash(MainScene) || cuesHash != Hash(Timing))
            throw new BuildFailedException("SampleScene nebo cues.json se změnily během buildu. Spusť build znovu.");
        if (sceneFingerprint != SceneFingerprint())
            throw new BuildFailedException("Závislosti SampleScene se změnily během buildu. Spusť build znovu.");
        bool cleanBuild = (report.summary.options & BuildOptions.CleanBuildCache) != 0;
        if (!checkedScene && (cleanBuild || !WasSceneVerified(sceneFingerprint)))
            throw new BuildFailedException("Build nemá ověřenou SampleScene. Zkontroluj seznam scén nebo použij Clean Build.");
        var packed = report.packedAssets.SelectMany(file => file.contents)
            .Select(asset => asset.sourceAssetPath).ToHashSet(StringComparer.Ordinal);
        if (packed.Count > 0)
        {
            var missing = lightmaps.Concat(tracks).Concat(covers).Append(Timing).Append(Catalog)
                .Where(path => !packed.Contains(path)).Select(Path.GetFileName).ToArray();
            if (missing.Length > 0)
                throw new BuildFailedException("Ve výsledném buildu chybí: " + string.Join(", ", missing));
        }
        string stamp = JsonUtility.ToJson(new Stamp
        {
            builtUtc = DateTime.UtcNow.ToString("O"),
            unity = Application.unityVersion,
            sceneSha256 = sceneHash,
            cuesSha256 = cuesHash,
            lightmaps = lightmaps.Select(Path.GetFileName).ToArray(),
            audio = tracks.Select(Path.GetFileName).ToArray(),
            musicKitCovers = covers.Select(Path.GetFileName).ToArray(),
            checkedPackedAssets = packed.Count > 0,
        }, true);
        File.WriteAllText(report.summary.outputPath + ".build.json", stamp);
        // Unity skips OnProcessScene when it reuses Player data for an unchanged scene.
        if (checkedScene)
            File.WriteAllText(VerifiedSceneCache, sceneFingerprint);
        else
            Debug.Log("[Build] Použita dříve ověřená SampleScene z cache.");
        Debug.Log($"[Build] Ověřený build: {report.summary.outputPath}");
    }

    static string SceneFingerprint() =>
        $"1:{Application.unityVersion}:{AssetDatabase.GetAssetDependencyHash(MainScene)}";

    static bool WasSceneVerified(string fingerprint) =>
        !string.IsNullOrEmpty(fingerprint) && File.Exists(VerifiedSceneCache) &&
        File.ReadAllText(VerifiedSceneCache) == fingerprint;

    static string Hash(string path)
    {
        using var sha = SHA256.Create();
        using var stream = File.OpenRead(path);
        return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
    }

    [Serializable]
    sealed class Stamp
    {
        public string builtUtc, unity, sceneSha256, cuesSha256;
        public string[] lightmaps, audio, musicKitCovers;
        public bool checkedPackedAssets;
    }
}

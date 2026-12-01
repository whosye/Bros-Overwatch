using System.IO;
using UnityEditor;
using UnityEngine;

// Prevzeti zaznamu grafickych stavu z vyvojoveho buildu (PsoWarmup) do projektu: z <persistentData>/PsoTrace
// (LocalLow/DefaultCompany/OverwatchBros/PsoTrace) do Assets/StreamingAssets/Pso - dalsi build je hned po spusteni
// pripravi na pozadi. Prevzate zaznamy se v PsoTrace presunou do podslozky "prevzato" (podruhe se neprevezmou).
// Po velke zmene shaderu / materialu: Smazat zaznam shaderu, zahrat si dev build a prevzit znovu.
public static class PsoWarmupImport
{
    static string Source => Path.Combine(Application.persistentDataPath, "PsoTrace");
    static string Target => Path.Combine(Application.dataPath, "StreamingAssets", PsoWarmup.WarmFolder);

    [MenuItem("BrosOverwatch/Vykon/Prevzit zaznam shaderu z dev buildu (PSO)")]
    static void Import()
    {
        if (!Directory.Exists(Source))
        {
            Debug.LogWarning($"[Shadery] Zadny zaznam: {Source} neexistuje. Zahraj si vyvojovy build (Development Build) a hru normalne ukonci.");
            return;
        }
        var files = Directory.GetFiles(Source, "*.graphicsstate");
        if (files.Length == 0)
        {
            Debug.LogWarning($"[Shadery] V {Source} neni zadny novy zaznam (*.graphicsstate).");
            return;
        }
        Directory.CreateDirectory(Target);
        string done = Path.Combine(Source, "prevzato");
        Directory.CreateDirectory(done);
        long bytes = 0;
        foreach (var file in files)
        {
            string name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(Target, name), true);
            bytes += new FileInfo(file).Length;
            string moved = Path.Combine(done, name);
            if (File.Exists(moved)) File.Delete(moved);
            File.Move(file, moved);
        }
        AssetDatabase.Refresh();
        Debug.Log($"[Shadery] Prevzato {files.Length} zaznamu ({bytes / 1024} kB) do Assets/StreamingAssets/{PsoWarmup.WarmFolder}. "
            + "Pristi build je pripravi hned po spusteni.");
    }

    [MenuItem("BrosOverwatch/Vykon/Smazat zaznam shaderu (PSO)")]
    static void Clear()
    {
        if (!Directory.Exists(Target))
        {
            Debug.Log("[Shadery] Zadny prevzaty zaznam neni.");
            return;
        }
        if (!EditorUtility.DisplayDialog("Smazat zaznam shaderu",
            $"Smazat vsechny prevzate zaznamy v Assets/StreamingAssets/{PsoWarmup.WarmFolder}? (Po velke zmene shaderu je pak zaznamenej znovu dev buildem.)",
            "Smazat", "Zrusit"))
            return;
        FileUtil.DeleteFileOrDirectory(Target);
        FileUtil.DeleteFileOrDirectory(Target + ".meta");
        AssetDatabase.Refresh();
        Debug.Log("[Shadery] Prevzate zaznamy smazany.");
    }
}

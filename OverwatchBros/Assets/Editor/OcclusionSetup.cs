using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Occlusion culling (Umbra) pro Domasov a jeho kopii pro tlacenici. Bez nej se kreslilo vse v zaberu i za zdmi a pod
// zemi (PerfLogger VIEW: tunel, workshop a galerie pod zemi, interier chaty zvenku - 1 800-4 500 objektu na snimek).
// Prikaz:
//  1. nastavi staticke znacky jen pro occlusion (Occluder Static / Occludee Static; ostatni znacky - osvetleni,
//     batching - nemeni):
//     - zakryva (Occluder): velke nepruhledne objekty (zdi, podlahy, strechy, zem; nejdelsi strana 2+ m, druha 1+ m),
//       bez pruhlednych / vyrezavanych materialu (okna, listi, ploty), ktere se za hry nehybou ani nezapinaji;
//     - zakryvany (Occludee): vse, co se za hry nehybe. Co se hybe nebo zapina (brany, skladaci podlaha, Rolba, tajna
//       chodba, Yarisy, balicky, ... - MovingTypes), zustava dynamicke (Unity ho zakryva za behu podle zdi).
//  2. vytvori v kazde mape _OcclusionArea (prostor, kde muze byt kamera = obal kolizi) - pece se jen tam;
//  3. zapece occlusion na pozadi (obe mapy docasne zapnute, pak se vrati, jak byly). Pak ulozit scenu (Ctrl+S).
// Po zmene mapy je potreba zapect znovu (jinak by mohly mizet veci za presunutymi zdmi).
public static class OcclusionSetup
{
    static readonly string[] Maps = { "Map-Domasov", "Map_DomasovPush" };

    // komponenty, se kterymi se objekt (a vse pod nim) za hry hybe, zapina / vypina nebo nici
    static readonly HashSet<string> MovingTypes = new HashSet<string>
    {
        "ZoneGate", "FoldingFloor", "FloorCutscene", "RolbaGate", "SecretPassage", "YarisTraffic", "TunnelWorkshop",
        "PickupSpot", "Boiler", "RoofHoles", "WaterFlow", "WaterCurrent", "PushRobot", "PushRouteMarks", "PushRoute",
        "PushRouteDraft", "Tractor", "PelletFeeder", "WorkshopServerActivity", "CapturePointArea", "SpawnBarn",
        "HangingFigure", "FlagWave", "Rigidbody", "Animator", "Animation", "ParticleSystem", "NetworkObject",
    };

    const float OccluderMinLongest = 2f, OccluderMinMiddle = 1f;

    [MenuItem("BrosOverwatch/Vykon/Occlusion culling - nastavit a zapect (Domasov + Tlacenice)")]
    static void SetupAndBake()
    {
        if (EditorApplication.isPlaying) { Debug.LogWarning("[Occlusion] Nejdriv ukonci Play."); return; }
        if (StaticOcclusionCulling.isRunning) { Debug.LogWarning("[Occlusion] Peceni uz bezi."); return; }

        var roots = new List<GameObject>();
        var wasActive = new List<bool>();
        foreach (var name in Maps)
        {
            var root = FindRoot(name);
            if (root == null) { Debug.LogWarning($"[Occlusion] Ve scene neni {name}."); continue; }
            roots.Add(root);
            wasActive.Add(root.activeSelf);
        }
        if (roots.Count == 0) return;

        // obe mapy zapnout (pece se jen aktivni), po upeceni vratit
        foreach (var root in roots) if (!root.activeSelf) root.SetActive(true);

        Undo.IncrementCurrentGroup();
        int undo = Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Occlusion culling");
        int occluders = 0, occludees = 0, dynamicCount = 0, changed = 0;
        foreach (var root in roots)
        {
            var moving = new Dictionary<Transform, bool>();
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var go = renderer.gameObject;
                if (go.CompareTag("EditorOnly") || UnderEditorOnly(renderer.transform, root.transform)) continue;
                bool dynamicObject = IsMoving(renderer.transform, root.transform, moving);
                bool occluder = !dynamicObject && renderer is MeshRenderer && IsOccluder(renderer);
                bool occludee = !dynamicObject;
                var flags = GameObjectUtility.GetStaticEditorFlags(go);
                var want = flags;
                want = occluder ? want | StaticEditorFlags.OccluderStatic : want & ~StaticEditorFlags.OccluderStatic;
                want = occludee ? want | StaticEditorFlags.OccludeeStatic : want & ~StaticEditorFlags.OccludeeStatic;
                if (want != flags)
                {
                    Undo.RecordObject(go, "Occlusion culling");
                    GameObjectUtility.SetStaticEditorFlags(go, want);
                    changed++;
                }
                if (occluder) occluders++;
                if (occludee) occludees++;
                else dynamicCount++;
            }
            PlaceArea(root);
        }
        Undo.CollapseUndoOperations(undo);
        EditorSceneManager.MarkSceneDirty(roots[0].scene);
        Debug.Log($"[Occlusion] Znacky: zakryva {occluders}, zakryvany staticky {occludees}, dynamicky {dynamicCount} (zmeneno {changed} objektu). Peku na pozadi…");

        StaticOcclusionCulling.smallestOccluder = 2.5f;
        StaticOcclusionCulling.smallestHole = 0.25f;
        StaticOcclusionCulling.backfaceThreshold = 100f;
        double started = EditorApplication.timeSinceStartup;
        if (!StaticOcclusionCulling.GenerateInBackground())
        {
            Restore(roots, wasActive);
            Debug.LogError("[Occlusion] Peceni nejde spustit.");
            return;
        }

        void Poll()
        {
            if (StaticOcclusionCulling.isRunning) return;
            EditorApplication.update -= Poll;
            Restore(roots, wasActive);
            if (roots[0] != null) EditorSceneManager.MarkSceneDirty(roots[0].scene);
            Debug.Log($"[Occlusion] Upeceno za {EditorApplication.timeSinceStartup - started:0} s, data {StaticOcclusionCulling.umbraDataSize / 1024} kB. "
                + "Uloz scenu (Ctrl+S). Po zmene mapy zapect znovu.");
        }
        EditorApplication.update += Poll;
    }

    [MenuItem("BrosOverwatch/Vykon/Occlusion culling - smazat zapecena data")]
    static void Clear()
    {
        if (StaticOcclusionCulling.isRunning) StaticOcclusionCulling.Cancel();
        StaticOcclusionCulling.Clear();
        var root = FindRoot(Maps[0]);
        if (root != null) EditorSceneManager.MarkSceneDirty(root.scene);
        Debug.Log("[Occlusion] Zapecena data smazana (kresli se zase vse v zaberu). Uloz scenu (Ctrl+S).");
    }

    static void Restore(List<GameObject> roots, List<bool> wasActive)
    {
        for (int i = 0; i < roots.Count; i++)
            if (roots[i] != null && roots[i].activeSelf != wasActive[i]) roots[i].SetActive(wasActive[i]);
    }

    static GameObject FindRoot(string name)
    {
        for (int s = 0; s < UnityEngine.SceneManagement.SceneManager.sceneCount; s++)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(s);
            if (!scene.isLoaded) continue;
            foreach (var root in scene.GetRootGameObjects())
                if (root.name == name) return root;
        }
        return null;
    }

    static bool UnderEditorOnly(Transform t, Transform root)
    {
        for (; t != null && t != root; t = t.parent)
            if (t.CompareTag("EditorOnly")) return true;
        return false;
    }

    // Hybe se objekt (nebo nektery jeho rodic pod korenem mapy) za hry? (MovingTypes)
    static bool IsMoving(Transform t, Transform root, Dictionary<Transform, bool> cache)
    {
        if (t == null || t == root) return false;
        if (cache.TryGetValue(t, out bool known)) return known;
        bool result = false;
        foreach (var component in t.GetComponents<Component>())
            if (component != null && MovingTypes.Contains(component.GetType().Name)) { result = true; break; }
        if (!result) result = IsMoving(t.parent, root, cache);
        cache[t] = result;
        return result;
    }

    static bool IsOccluder(Renderer renderer)
    {
        if (!renderer.enabled || renderer.forceRenderingOff) return false;
        if (renderer.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly) return false;
        if (!renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null) return false;
        // velikost: zed / podlaha / strecha, ne drobnost
        var size = renderer.bounds.size;
        float a = size.x, b = size.y, c = size.z;
        float longest = Mathf.Max(a, Mathf.Max(b, c));
        float shortest = Mathf.Min(a, Mathf.Min(b, c));
        float middle = a + b + c - longest - shortest;
        if (longest < OccluderMinLongest || middle < OccluderMinMiddle) return false;
        // jen nepruhledne materialy (okna, listi, ploty s vyrezem by schovaly, co je za nimi videt)
        var materials = renderer.sharedMaterials;
        if (materials.Length == 0) return false;
        foreach (var m in materials)
        {
            if (m == null || m.shader == null) return false;
            if (m.renderQueue >= 2450) return false;
            if (m.IsKeywordEnabled("_ALPHATEST_ON") || m.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT")) return false;
            if (m.HasProperty("_AlphaClip") && m.GetFloat("_AlphaClip") > 0.5f) return false;
            if (m.HasProperty("_Surface") && m.GetFloat("_Surface") > 0.5f) return false;
        }
        return true;
    }

    // Prostor, kde muze byt kamera: obal pevnych kolizi mapy (vyskove -20 az 35 m), s rezervou.
    static void PlaceArea(GameObject root)
    {
        Bounds bounds = default;
        bool any = false;
        foreach (var collider in root.GetComponentsInChildren<Collider>(false))
        {
            if (collider.isTrigger || !collider.enabled) continue;
            if (!any) { bounds = collider.bounds; any = true; }
            else bounds.Encapsulate(collider.bounds);
        }
        if (!any) return;
        bounds.Expand(new Vector3(6f, 0f, 6f));
        float minY = Mathf.Max(bounds.min.y, root.transform.position.y - 20f);
        float maxY = Mathf.Min(bounds.max.y + 4f, root.transform.position.y + 35f);
        bounds.SetMinMax(new Vector3(bounds.min.x, minY, bounds.min.z), new Vector3(bounds.max.x, maxY, bounds.max.z));

        var areaTransform = root.transform.Find("_OcclusionArea");
        GameObject areaObject;
        if (areaTransform == null)
        {
            areaObject = new GameObject("_OcclusionArea");
            Undo.RegisterCreatedObjectUndo(areaObject, "Occlusion culling");
            areaObject.transform.SetParent(root.transform, false);
        }
        else areaObject = areaTransform.gameObject;
        areaObject.transform.localPosition = Vector3.zero;
        areaObject.transform.localRotation = Quaternion.identity;
        areaObject.transform.localScale = Vector3.one;
        var area = areaObject.GetComponent<OcclusionArea>();
        if (area == null) area = Undo.AddComponent<OcclusionArea>(areaObject);
        else Undo.RecordObject(area, "Occlusion culling");
        area.center = areaObject.transform.InverseTransformPoint(bounds.center);
        area.size = bounds.size;
    }
}

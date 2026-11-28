using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ProBuilder;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.ProBuilder;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class DomasovLightingBake
{
    const string ScenePath = "Assets/Scenes/SampleScene.unity";
    const string SettingsPath = "Assets/Settings/DomasovLighting.lighting";
    const string Menu = "BrosOverwatch/Mapa/Osvetleni/Bake Lights (Domasov)";

    static readonly string[] BakeAreas =
    {
        "HlavniChata/PRIZEMI",
        "HlavniChata/PRVNIPATRO/poschodi_stenyskelet",
        "HlavniChata/PRVNIPATRO/strop",
        "HlavniChata/PRVNIPATRO/strop2",
        "HlavniChata/Interier",
        "Tunel/Corridors",
        "Tunel/Walls",
        "Tunel/Ramps",
    };

    static readonly Vector3[] GroundFloorFill =
    {
        new(-4.5f, 1.9f, 2.46f), new(3.5f, 1.9f, 2.46f),
        new(-7.3f, 1.9f, -6.8f), new(-4.5f, 1.9f, 8.0f), new(3f, 1.9f, -7f),
    };

    static readonly Vector3[] UpperFloorFill =
    {
        new(2.5f, 1.8f, -14f), new(8.5f, 1.8f, -11f), new(9.5f, 1.8f, -15.5f),
        new(3f, 1.8f, -3f), new(3.5f, 1.8f, 4f), new(2.3f, 1.8f, 8.4f),
        new(-4.2f, 1.8f, 6.1f),
    };

    static readonly Vector3[] StairwellFill =
    {
        new(-3.2f, 1.9f, -2.55f),
        new(-4.6f, 3.55f, -2.55f),
        new(-5.75f, 4.9f, -2.55f),
    };

    [MenuItem(Menu, true)]
    static bool CanBake() => !EditorApplication.isPlayingOrWillChangePlaymode && !Lightmapping.isRunning
        && SceneManager.sceneCount == 1 && SceneManager.GetActiveScene().path == ScenePath;

    [MenuItem(Menu)]
    public static void Bake()
    {
        if (!CanBake())
            throw new InvalidOperationException("Pro bake otevři samotnou SampleScene mimo režim Play.");

        var scene = SceneManager.GetActiveScene();
        var roots = scene.GetRootGameObjects();
        var domasov = roots.Single(o => o.name == "Map-Domasov");
        var push = roots.Single(o => o.name == "Map_DomasovPush");
        var colliderMeshes = domasov.GetComponentsInChildren<MeshCollider>(true)
            .Concat(push.GetComponentsInChildren<MeshCollider>(true))
            .ToDictionary(collider => collider, collider => collider.sharedMesh);
        var targets = new HashSet<MeshRenderer>();
        var previousFlags = new Dictionary<GameObject, StaticEditorFlags>();
        var mapStates = roots.Where(o => o.name.StartsWith("Map_", StringComparison.Ordinal) || o == domasov)
            .ToDictionary(o => o, o => o.activeSelf);

        // Bake both copies in one pass so they share the same lighting data asset.
        // The game still selects the correct root for each match.
        try
        {
            foreach (var map in mapStates.Keys)
                map.SetActive(map == domasov || map == push);

            AddCottageFill(domasov.transform);
            AddCottageFill(push.transform);
            AddTargets(domasov.transform, targets);
            AddTargets(push.transform, targets);
            var targetObjects = new HashSet<GameObject>(targets.Select(r => r.gameObject));
            if (targets.Count == 0)
                throw new InvalidOperationException("V Domašově nebyly nalezeny povrchy pro lightmapy.");

            // Exclude the rest of the scene from this bake, preserving its static flags.
            foreach (var root in roots.Where(o => o.activeInHierarchy))
            {
                foreach (var renderer in root.GetComponentsInChildren<Renderer>())
                {
                    if (targetObjects.Contains(renderer.gameObject))
                        continue;
                    ExcludeFromBake(renderer.gameObject, previousFlags);
                }
                foreach (var terrain in root.GetComponentsInChildren<Terrain>())
                    ExcludeFromBake(terrain.gameObject, previousFlags);
            }

            var settings = AssetDatabase.LoadAssetAtPath<LightingSettings>(SettingsPath);
            if (settings == null)
            {
                settings = new LightingSettings
                {
                    bakedGI = true,
                    realtimeGI = false,
                    mixedBakeMode = MixedLightingMode.Shadowmask,
                    lightmapResolution = 16,
                    lightmapMaxSize = 1024,
                    directSampleCount = 32,
                    indirectSampleCount = 128,
                    environmentSampleCount = 64,
                    maxBounces = 2,
                };
                AssetDatabase.CreateAsset(settings, SettingsPath);
            }

            Lightmapping.lightingSettings = settings;
            Lightmapping.bakeOnSceneLoad = Lightmapping.BakeOnSceneLoadMode.Never;
            Debug.Log($"[Domašov] Bake pro {targets.Count} mesh rendererů.");
            if (!Lightmapping.Bake() || !HasLightmaps(domasov.transform) || !HasLightmaps(push.transform))
                throw new InvalidOperationException("Unity nevytvořilo lightmapy Domašova. Podrobnosti jsou v konzoli.");

            bool HasLightmaps(Transform map)
            {
                int count = LightmapSettings.lightmaps.Length;
                return targets.Any(r => r.transform.IsChildOf(map) && r.lightmapIndex >= 0 && r.lightmapIndex < count);
            }
        }
        finally
        {
            foreach (var pair in previousFlags)
                GameObjectUtility.SetStaticEditorFlags(pair.Key, pair.Value);
            foreach (var pair in mapStates)
                pair.Key.SetActive(pair.Value);

            // ProBuilder can reassign a MeshCollider when the inactive map is enabled for baking.
            foreach (var pair in colliderMeshes)
                if (pair.Key.sharedMesh != pair.Value)
                    pair.Key.sharedMesh = pair.Value;
        }

        if (!EditorSceneManager.SaveScene(scene))
            throw new InvalidOperationException("Lightmapy vznikly, ale SampleScene se nepodařilo uložit.");
        AssetDatabase.SaveAssets();
        Debug.Log($"[Domašov] Uloženo {LightmapSettings.lightmaps.Length} lightmap pro obě varianty mapy.");
    }

    static void AddCottageFill(Transform map)
    {
        AddBakedPoints(map.Find("HlavniChata/PRIZEMI"), GroundFloorFill, 1.15f);
        AddBakedPoints(map.Find("HlavniChata/PRVNIPATRO"), UpperFloorFill, 1.5f);
        AddBakedPoints(map.Find("HlavniChata/PRIZEMI/schodiste_spodek"), StairwellFill, 1.2f);
    }

    static void AddBakedPoints(Transform floor, Vector3[] positions, float intensity)
    {
        const string groupName = "NeutralniInterierBake";
        if (floor == null || floor.Find(groupName) != null) return;
        var group = new GameObject(groupName).transform;
        group.SetParent(floor, false);
        for (int i = 0; i < positions.Length; i++)
        {
            var point = new GameObject($"Vnitrni vypln {i + 1}");
            point.transform.SetParent(group, false);
            point.transform.localPosition = positions[i];
            var light = point.AddComponent<Light>();
            light.type = LightType.Point;
            light.lightmapBakeType = LightmapBakeType.Baked;
            light.color = new Color(0.94f, 0.97f, 1f);
            light.intensity = intensity;
            light.range = 6.2f;
            light.shadows = LightShadows.Soft;
            light.shapeRadius = 0.55f;
        }
    }

    static void AddTargets(Transform map, HashSet<MeshRenderer> targets)
    {
        int missingUVs = 0;
        foreach (var path in BakeAreas)
        {
            var area = map.Find(path);
            if (area == null)
                continue;

            foreach (var renderer in area.GetComponentsInChildren<MeshRenderer>())
            {
                if (!renderer.enabled ||
                    (renderer.shadowCastingMode == ShadowCastingMode.Off &&
                        !renderer.name.StartsWith("Dlazba", StringComparison.Ordinal)) ||
                    !renderer.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null ||
                    !renderer.sharedMaterials.Any(m => m != null && m.renderQueue < 3000 &&
                        (m.shader.name == "Universal Render Pipeline/Lit" ||
                         m.shader.name == "Universal Render Pipeline/Simple Lit")))
                    continue;

                if (!EnsureLightmapUVs(filter))
                {
                    missingUVs++;
                    continue;
                }

                var flags = GameObjectUtility.GetStaticEditorFlags(renderer.gameObject);
                if ((flags & StaticEditorFlags.ContributeGI) == 0)
                    GameObjectUtility.SetStaticEditorFlags(renderer.gameObject, flags | StaticEditorFlags.ContributeGI);
                renderer.receiveGI = ReceiveGI.Lightmaps;
                targets.Add(renderer);
            }
        }
        if (missingUVs > 0)
            Debug.Log($"[Domašov] {map.name}: {missingUVs} meshů bez lightmap UV zůstalo v realtime.");
    }

    static bool EnsureLightmapUVs(MeshFilter filter)
    {
        var mesh = filter.sharedMesh;
        if (mesh.HasVertexAttribute(VertexAttribute.TexCoord1))
            return true;

        if (filter.TryGetComponent<ProBuilderMesh>(out var proBuilder))
        {
            proBuilder.Optimize(generateLightmapUVs: true);
        }
        else
        {
            // Room builders generate these meshes in the scene. Imported UVs belong to the model importer.
            string path = AssetDatabase.GetAssetPath(mesh);
            if (path.Length == 0 || path == filter.gameObject.scene.path)
            {
                Unwrapping.GenerateSecondaryUVSet(mesh);
                UnityEditor.EditorUtility.SetDirty(mesh);
            }
        }
        return mesh.HasVertexAttribute(VertexAttribute.TexCoord1);
    }

    static void ExcludeFromBake(GameObject obj, Dictionary<GameObject, StaticEditorFlags> previousFlags)
    {
        var flags = GameObjectUtility.GetStaticEditorFlags(obj);
        if ((flags & StaticEditorFlags.ContributeGI) == 0)
            return;

        previousFlags.TryAdd(obj, flags);
        GameObjectUtility.SetStaticEditorFlags(obj, flags & ~StaticEditorFlags.ContributeGI);
    }
}

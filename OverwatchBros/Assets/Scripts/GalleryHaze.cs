using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

static class GalleryHaze
{
    const string VolumeName = "GTD_Opar";
    const string MaterialPath = "Fx/GalleryHaze";
    static readonly int SpotPositionRange = Shader.PropertyToID("_SpotPositionRange");
    static readonly int SpotDirectionOuter = Shader.PropertyToID("_SpotDirectionOuter");
    static readonly int SpotColorInner = Shader.PropertyToID("_SpotColorInner");
    static readonly string[] LightNames =
    {
        "Svetlo_Pruchod", "Svetlo_Galerie_1", "Svetlo_Galerie_2", "Neon_Ruzova",
    };

    static Mesh proxyMesh;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        SceneManager.sceneLoaded -= AddToScene;
        SceneManager.sceneLoaded += AddToScene;
        AddToScene(SceneManager.GetActiveScene(), LoadSceneMode.Single);
    }

    static void AddToScene(Scene scene, LoadSceneMode mode)
    {
        if (!scene.IsValid() || !scene.isLoaded ||
            GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset { supportsCameraDepthTexture: true })
            return;

        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name != "Map-Domasov" && root.name != "Map_DomasovPush") continue;
            var gallery = root.transform.Find("GrandTheftDomasov");
            if (gallery == null || gallery.Find(VolumeName) != null) continue;
            var material = Resources.Load<Material>(MaterialPath);
            if (material != null) AddVolume(gallery, material);
        }
    }

    static void AddVolume(Transform gallery, Material material)
    {
        var volume = new GameObject(VolumeName);
        volume.layer = gallery.gameObject.layer;
        volume.transform.SetParent(gallery, false);
        // Inside the walls, floor and ceiling of the gallery. The entrance corridor is outside this box.
        volume.transform.localPosition = new Vector3(9.8f, -2.25f, 12.75f);
        volume.transform.localScale = new Vector3(9.84f, 3.34f, 10.84f);
        volume.AddComponent<MeshFilter>().sharedMesh = GetProxyMesh();
        var renderer = volume.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        renderer.lightProbeUsage = LightProbeUsage.Off;
        renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;

        var positions = new Vector4[LightNames.Length];
        var directions = new Vector4[LightNames.Length];
        var colors = new Vector4[LightNames.Length];
        for (int i = 0; i < LightNames.Length; i++)
        {
            var light = gallery.Find("Svetla/" + LightNames[i])?.GetComponent<Light>();
            if (light == null || !light.enabled || !light.gameObject.activeSelf || light.type != LightType.Spot) continue;
            Vector3 position = light.transform.position;
            Vector3 forward = light.transform.forward;
            var color = QualitySettings.activeColorSpace == ColorSpace.Linear ? light.color.linear : light.color;
            color *= light.intensity;
            positions[i] = new Vector4(position.x, position.y, position.z, light.range);
            directions[i] = new Vector4(forward.x, forward.y, forward.z,
                Mathf.Cos(light.spotAngle * Mathf.Deg2Rad * .5f));
            colors[i] = new Vector4(color.r, color.g, color.b, Mathf.Cos(light.innerSpotAngle * Mathf.Deg2Rad * .5f));
        }

        var properties = new MaterialPropertyBlock();
        properties.SetVectorArray(SpotPositionRange, positions);
        properties.SetVectorArray(SpotDirectionOuter, directions);
        properties.SetVectorArray(SpotColorInner, colors);
        renderer.SetPropertyBlock(properties);
    }

    static Mesh GetProxyMesh()
    {
        if (proxyMesh != null) return proxyMesh;
        proxyMesh = new Mesh { name = "GTD haze bounds" };
        proxyMesh.vertices = new[]
        {
            new Vector3(-.5f, -.5f, -.5f), new Vector3(.5f, -.5f, -.5f),
            new Vector3(.5f, .5f, -.5f), new Vector3(-.5f, .5f, -.5f),
            new Vector3(-.5f, -.5f, .5f), new Vector3(.5f, -.5f, .5f),
            new Vector3(.5f, .5f, .5f), new Vector3(-.5f, .5f, .5f),
        };
        proxyMesh.triangles = new[]
        {
            0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
            0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
            0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2,
        };
        return proxyMesh;
    }
}

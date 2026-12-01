using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// Lampy se stiny (bodova svetla a reflektory v realnem case nebo smisene) na druhe strane povrchu nez kamera se vypinaji.
// Unity bere lampu jako viditelnou, kdyz jeji dosah zasahuje do zorneho pole - teren mezi tim neresi. Nahore u chaty se tak
// kreslily stinove mapy vsech lamp tunelu, jeskyne a workshopu pod zemi (bodova lampa 6 map, celkem az ~90 za snimek),
// i kdyz jejich svetlo nahoru nedosvitilo (zem ho zastinila). Kazda stinova mapa kresli okolni scenu znovu - to byla
// vetsina prace hlavniho vlakna na nejpomalejsich mistech. Pod zemi totez pro lampy v chate.
//  - Lampa zustava, kdyz je kamera bliz nez jeji dosah + Margin (napr. nahore u vstupu do tunelu nad lampou).
//  - Kamera v prechodu (rampa, schody: mezi AboveY a BelowY) nevypina nic.
//  - Zapina zpet jen lampy, ktere sama vypnula. Plne zapecena svetla (Baked) se za hry nepouzivaji - nehlida je.
public class LampZoneCulling : MonoBehaviour
{
    const float SurfaceY = -0.3f;   // povrch Domasova (dlazdice do -0,3); tunel, workshop a jeskyne jsou pod nim
    const float AboveY = 0.8f;      // oci hrace nahore ~1,6 (v drepu ~1,0)
    const float BelowY = -1.2f;     // oci v tunelu ~-2,4, v jeskyni niz
    const float Margin = 4f;
    const float Interval = 0.1f;

    static LampZoneCulling instance;
    readonly List<Light> lamps = new List<Light>();
    readonly HashSet<Light> culled = new HashSet<Light>();
    bool scanNeeded = true;
    float nextTick;

    public static int Tracked => instance != null ? instance.lamps.Count : 0;
    public static int Culled => instance != null ? instance.culled.Count : 0;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (instance != null) return;
        var go = new GameObject("LampZoneCulling") { hideFlags = HideFlags.HideAndDontSave };
        DontDestroyOnLoad(go);
        instance = go.AddComponent<LampZoneCulling>();
    }

    void OnEnable() => SceneManager.sceneLoaded += OnSceneLoaded;
    void OnDisable() => SceneManager.sceneLoaded -= OnSceneLoaded;
    void OnSceneLoaded(Scene scene, LoadSceneMode mode) => scanNeeded = true;

    // (az v Update - GraphicsQuality si pri spusteni zapamatuje puvodni stiny lamp, i kdyz je pak na nizke kvalite vypne)
    void Scan()
    {
        scanNeeded = false;
        Restore();
        lamps.Clear();
        foreach (var light in FindObjectsByType<Light>(FindObjectsInactive.Include))
        {
            if (light.type != LightType.Point && light.type != LightType.Spot) continue;
            if (light.shadows == LightShadows.None && !GraphicsQuality.WasShadowLamp(light)) continue;
            var baking = light.bakingOutput;
            if (baking.isBaked && baking.lightmapBakeType == LightmapBakeType.Baked) continue;
            lamps.Add(light);
        }
    }

    void Restore()
    {
        foreach (var lamp in culled)
            if (lamp != null && !lamp.enabled) lamp.enabled = true;
        culled.Clear();
    }

    void Update()
    {
        if (scanNeeded) Scan();
        if (Time.unscaledTime < nextTick) return;
        nextTick = Time.unscaledTime + Interval;

        var cam = Camera.main;
        if (cam == null) return;   // (bez kamery nic nemenit)
        Vector3 eye = cam.transform.position;
        int eyeSide = eye.y > AboveY ? 1 : eye.y < BelowY ? -1 : 0;

        for (int i = lamps.Count - 1; i >= 0; i--)
        {
            var lamp = lamps[i];
            if (lamp == null) { lamps.RemoveAt(i); continue; }
            Vector3 p = lamp.transform.position;
            int lampSide = p.y < SurfaceY ? -1 : 1;
            float keep = lamp.range + Margin;
            bool cull = eyeSide != 0 && eyeSide != lampSide && (p - eye).sqrMagnitude > keep * keep;
            if (cull)
            {
                if (lamp.enabled)
                {
                    lamp.enabled = false;
                    culled.Add(lamp);
                }
            }
            else if (culled.Remove(lamp) && !lamp.enabled)
                lamp.enabled = true;
        }
    }

    void OnDestroy()
    {
        Restore();
        if (instance == this) instance = null;
    }
}

using System.Collections.Generic;
using System.IO;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

// Predehrati shaderu (PSO). Na DX12 se graficky stav kazdeho materialu pripravuje az pri jeho prvnim vykresleni -
// zacatek zapasu se pak zasekne (0,3-0,8 s, PerfLogger: RenderLoop.DrawSRPBatcher). Unity 6 umi pouzite stavy
// zaznamenat (GraphicsStateCollection) a v dalsim buildu je pripravit predem na pozadi.
//  - Zaznam: vyvojovy build (nebo parametr -psotrace) zaznamenava stavy, ktere se pri hrani nove pripravily, a uklada
//    je na konci kazdeho zapasu a pri ukonceni hry do <persistentData>/PsoTrace/<API>_<cas>_<cislo>.graphicsstate.
//  - Prevzeti: v editoru BrosOverwatch > Vykon > Prevzit zaznam shaderu (PsoWarmupImport) - zkopiruje zaznamy do
//    Assets/StreamingAssets/Pso (jsou soucasti buildu).
//  - Predehrati: kazdy build hned po spusteni nacte z StreamingAssets/Pso zaznamy pro svoje graficke API a pripravi
//    je na pozadi (WarmUp bezi jako uloha na vlaknech, hra mezitim bezi dal - typicky jeste v menu).
// V editoru se nedela nic (jine API a jine shadery nez v buildu).
public class PsoWarmup : MonoBehaviour
{
    const string TraceFolder = "PsoTrace";
    public const string WarmFolder = "Pso";

    static PsoWarmup instance;
    readonly List<GraphicsStateCollection> warm = new List<GraphicsStateCollection>();
    JobHandle warmJob;
    bool warming;
    float warmStarted;
    int warmStates;

    GraphicsStateCollection trace;
    string traceRun;
    int traceSegment;
    bool wasOver;
    bool traceWanted;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
#if !UNITY_EDITOR
        if (instance != null) return;
        var go = new GameObject("PsoWarmup");
        DontDestroyOnLoad(go);
        instance = go.AddComponent<PsoWarmup>();
#endif
    }

    static string DeviceName => SystemInfo.graphicsDeviceType.ToString();

    void Start()
    {
        using (PerfMarkers.PsoWarmup.Auto())
            StartWarmup();
        traceWanted = Debug.isDebugBuild || System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-psotrace") >= 0;
        // (zaznam az po predehrati - jinak by se do noveho zaznamu znovu ulozily uz zname stavy)
        if (traceWanted && !warming) BeginTrace();
    }

    // ---------------- predehrati ----------------

    void StartWarmup()
    {
        string folder = Path.Combine(Application.streamingAssetsPath, WarmFolder);
        if (!Directory.Exists(folder))
        {
            Debug.Log("[Shadery] Zadny zaznam k predehrati (StreamingAssets/Pso) - shadery se pripravi az pri prvnim vykresleni.");
            return;
        }
        JobHandle handle = default;
        foreach (var file in Directory.GetFiles(folder, DeviceName + "_*.graphicsstate"))
        {
            var collection = new GraphicsStateCollection();
            if (!collection.LoadFromFile(file))
            {
                Debug.LogWarning($"[Shadery] Zaznam {Path.GetFileName(file)} nejde nacist.");
                continue;
            }
            if (collection.graphicsDeviceType != SystemInfo.graphicsDeviceType) continue;   // (zaznam z jineho API)
            warmStates += collection.totalGraphicsStateCount;
            handle = collection.WarmUp(handle);
            warm.Add(collection);
        }
        if (warm.Count == 0)
        {
            Debug.Log($"[Shadery] Zadny zaznam pro {DeviceName} - shadery se pripravi az pri prvnim vykresleni.");
            return;
        }
        warmJob = handle;
        warming = true;
        warmStarted = Time.realtimeSinceStartup;
        Debug.Log($"[Shadery] Predehrivam {warmStates} grafickych stavu z {warm.Count} zaznamu ({DeviceName}) na pozadi.");
    }

    void Update()
    {
        if (warming && warmJob.IsCompleted)
        {
            warming = false;
            warmJob.Complete();
            Debug.Log($"[Shadery] Predehrati hotovo: {warmStates} stavu za {Time.realtimeSinceStartup - warmStarted:0.0} s.");
            if (traceWanted && traceRun == null) BeginTrace();
        }

        // zaznam: na konci kazdeho zapasu ulozit (kdyby hra pozdeji spadla, neztrati se)
        if (trace == null && traceRun == null) return;
        var match = MatchManager.Instance;
        bool over = match != null && match.IsSpawned && match.IsOver;
        if (over && !wasOver)
        {
            SaveTraceSegment("konec zapasu");
            StartTraceSegment();
        }
        wasOver = over;
    }

    // ---------------- zaznam ----------------

    void BeginTrace()
    {
        traceRun = System.DateTime.Now.ToString("yyyyMMdd_HHmmss");
        StartTraceSegment();
        if (trace != null) Debug.Log($"[Shadery] Zaznamenavam pouzite graficke stavy ({DeviceName}) - ukladaji se na konci zapasu a hry.");
    }

    void StartTraceSegment()
    {
        trace = new GraphicsStateCollection();
        if (trace.BeginTrace()) return;
        Debug.LogWarning("[Shadery] Zaznam grafickych stavu nejde spustit.");
        trace = null;
    }

    void SaveTraceSegment(string why)
    {
        if (trace == null) return;
        var segment = trace;
        trace = null;
        segment.EndTrace();
        int count = segment.totalGraphicsStateCount;
        if (count <= 0) return;
        string dir = Path.Combine(Application.persistentDataPath, TraceFolder);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, $"{DeviceName}_{traceRun}_{++traceSegment:00}.graphicsstate");
        bool saved = segment.SaveToFile(file);
        Debug.Log($"[Shadery] Zaznam {count} grafickych stavu ({why}) -> {file}: {(saved ? "ulozeno" : "NEULOZENO")}");
    }

    void OnApplicationQuit() => SaveTraceSegment("konec hry");
}

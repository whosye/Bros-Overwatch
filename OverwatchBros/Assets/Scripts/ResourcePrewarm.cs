using System.Collections.Generic;
using UnityEngine;

// Prefaby, ktere schopnosti a zbrane nacitaji z Resources az pri prvnim pouziti, se po spusteni hry nactou na pozadi
// (Resources.LoadAsync - i s modelem a texturami). Prvni mina Honzy jinak zastavila hru na ~150 ms (mine.glb 2 MB
// i s texturami, PerfLogger: Loading.ReadObject + Texture.WaitForAsyncUpload v Bros.Schopnosti). Pozdejsi
// Resources.Load uz jen vrati nacteny asset. Nactene se drzi po celou hru.
public static class ResourcePrewarm
{
    static readonly string[] Paths =
    {
        "Weapons/HonzaMine",        // MineAbility
        "Weapons/HonzaTrap",        // TrapAbility
        "Weapons/HonzaDetonator",   // HeldWeapons (rozbuska)
        "Weapons/DartPistol",       // HeldWeapons (David)
    };

    static readonly List<Object> kept = new List<Object>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset() => kept.Clear();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
        foreach (var path in Paths)
        {
            var request = Resources.LoadAsync<GameObject>(path);
            request.completed += _ => { if (request.asset != null) kept.Add(request.asset); };
        }
    }
}

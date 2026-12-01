using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

// Nahled navrhu nove trasy Tlacenice (PushRouteDraft): objekt Map_DomasovPush/Tlacenice/NavrhTrasy s tagem EditorOnly.
// Vytvori se jen jednou - kdyz uz existuje, jen se vybere a vypise zprava (rucni upravy bodu a spawnu zustanou).
// Skutecna trasa ani spawny se nemeni; do buildu se nahled nedostane.
public static class PushRouteDraftMenu
{
    const string CopyName = "Map_DomasovPush";
    const string DraftName = "NavrhTrasy";

    // Navrh (x, z v souradnicich Domasova = vuci Map_DomasovPush): oba konce a jizni ulicka (Bod_0 -> Bod_1) zustavaji
    // ze soucasne trasy. Na sever ulickou jen k z = 4 (prostredni vstup do tunelu u x -10..-1, z 35..37 zustava
    // volny, trasa k nemu nejde blize nez ~20 m), pak S-krivka stredem mapy mezi budovou bodu A a stodolou u diry,
    // od x = -44 rovne na zapad dirou v plotu (z jako soucasna trasa) az ke konci u statku.
    const float NorthUntilZ = 4f;
    static readonly Vector2[] Middle = { new Vector2(-17f, 17f), new Vector2(-34f, 33f) };
    const float HoleApproachX = -44f;

    [MenuItem("BrosOverwatch/Tlacenice/Nahled navrhu trasy (zobrazit)")]
    static void ShowDraft()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) { Debug.LogWarning("[Tlacenice] Nejdriv ukonci Play."); return; }
        var copy = FindRoot(CopyName);
        var group = copy != null ? copy.transform.Find("Tlacenice") : null;
        var routeTransform = group != null ? group.Find("Trasa") : null;
        var route = routeTransform != null ? routeTransform.GetComponent<PushRoute>() : null;
        if (route == null) { Debug.LogWarning("[Tlacenice] Nenasel jsem Map_DomasovPush/Tlacenice/Trasa."); return; }

        if (!copy.activeSelf)
        {
            Undo.RecordObject(copy, "Nahled trasy");
            copy.SetActive(true);
            Debug.Log("[Tlacenice] Map_DomasovPush zapnuta kvuli nahledu - pred ulozenim sceny ji zase vypni.");
        }
        Physics.SyncTransforms();

        var draft = group.Find(DraftName);
        if (draft == null) draft = CreateDraft(copy.transform, group, route);
        else Debug.Log("[Tlacenice] Nahled navrhu uz existuje - jen ho vybiram (rucni upravy zustaly).");

        Selection.activeGameObject = draft.gameObject;
        Frame(draft);
        var component = draft.GetComponent<PushRouteDraft>();
        if (component != null) component.Report();
    }

    [MenuItem("BrosOverwatch/Tlacenice/Nahled navrhu trasy (smazat)")]
    static void DeleteDraft()
    {
        var copy = FindRoot(CopyName);
        var draft = copy != null ? copy.transform.Find("Tlacenice/" + DraftName) : null;
        if (draft == null) { Debug.Log("[Tlacenice] Nahled navrhu trasy ve scene neni."); return; }
        Undo.DestroyObjectImmediate(draft.gameObject);
        Debug.Log("[Tlacenice] Nahled navrhu trasy smazan (Ctrl+Z ho vrati).");
    }

    static Transform CreateDraft(Transform map, Transform group, PushRoute route)
    {
        var go = new GameObject(DraftName);
        Undo.RegisterCreatedObjectUndo(go, "Nahled trasy");
        go.transform.SetParent(group, false);
        go.tag = "EditorOnly";
        var draft = go.AddComponent<PushRouteDraft>();
        draft.current = route;

        Vector3 W(float x, float z) => map.TransformPoint(new Vector3(x, 0f, z));
        float baseY = map.position.y;

        // rohy navrhu
        var nodes = new List<Transform>();
        foreach (Transform child in route.transform)
            if (child.name.StartsWith("Bod_")) nodes.Add(child);
        nodes.Sort((a, b) => Index(a).CompareTo(Index(b)));
        Vector3 end0 = nodes.Count >= 2 ? nodes[0].position : W(23.5f, -23f);
        Vector3 corner = nodes.Count >= 2 ? nodes[1].position : W(-8.5f, -23f);
        Vector3 end1 = nodes.Count >= 2 ? nodes[nodes.Count - 1].position : W(-97f, 48.3f);
        var points = new List<Vector3> { end0, corner, PushRouteDraft.Ground(new Vector3(corner.x, baseY, W(0f, NorthUntilZ).z), baseY) };
        foreach (var m in Middle) points.Add(PushRouteDraft.Ground(W(m.x, m.y), baseY));
        points.Add(PushRouteDraft.Ground(new Vector3(W(HoleApproachX, 0f).x, baseY, end1.z), baseY));
        points.Add(end1);
        for (int i = 0; i < points.Count; i++)
        {
            var node = new GameObject($"Bod_{i}");
            node.transform.SetParent(go.transform, false);
            node.transform.position = points[i];
        }

        // zakladny (jine spawny se nehraji): dnesni znacky - kdyz zakladnu posunes v nahledu, uvidis vzdalenost ke startu
        var spawns = new GameObject("Spawny").transform;
        spawns.SetParent(go.transform, false);
        var old = route.spawns;
        Place(spawns, "Spawn_T0_0", Child(old, "Spawn_T0_0"), W(33.6f, -33.2f), baseY);      // JV stodola
        Place(spawns, "Spawn_T1_0", Child(old, "Spawn_T1_0"), W(-129.3f, 86.6f), baseY);     // stodola statku (SZ)

        Debug.Log($"[Tlacenice] Nahled navrhu trasy vytvoren: {DraftName} ({points.Count} rohu, 2 zakladny). Body i zakladny jde tahat, vse se prepocita.");
        return go.transform;
    }

    static Transform Child(Transform parent, string name) => parent != null ? parent.Find(name) : null;

    static void Place(Transform parent, string name, Transform source, Vector3 fallback, float baseY)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        go.transform.position = source != null ? source.position : PushRouteDraft.Ground(fallback, baseY) + Vector3.up * 0.1f;
    }

    static void Frame(Transform draft)
    {
        var view = SceneView.lastActiveSceneView;
        if (view == null) return;
        var bounds = new Bounds(draft.position, Vector3.one);
        foreach (var t in draft.GetComponentsInChildren<Transform>()) bounds.Encapsulate(t.position);
        view.Frame(bounds, false);
    }

    static int Index(Transform node) => int.TryParse(node.name.Substring(4), out int index) ? index : 0;

    static GameObject FindRoot(string name)
    {
        foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
            if (root.name == name) return root;
        return null;
    }
}

using System.Collections.Generic;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

// Navrh nove trasy Tlacenice - JEN nahled v editoru. Objekt ma tag EditorOnly (do buildu se nedostane), ve hre nic nedela
// a skutecnou trasu (Tlacenice/Trasa) ani spawny nemeni.
//  - deti Bod_0..Bod_N = rohy navrhu (Bod_0 = konec u zakladny strany 0), skupina Spawny = zakladny Spawn_T0_0 a
//    Spawn_T1_0 (jine spawny se nepouzivaji - kazdy tym hraje jedno kolo z kazde zakladny),
//  - oranzova cara po zemi, START Honzy (stred delky), Yarisy, checkpointy a konce - pocitane stejne jako skutecna trasa,
//  - u zakladen vzdalenost ke startu Honzy (vzdusne) a jestli jsou ve stodole,
//  - cervene ramecky = co stoji v ceste Yarisu nebo Honzovi (stejna kontrola jako QA audit).
// Body i spawny jde tahat mysi, vse se hned prepocita. Vytvori BrosOverwatch > Tlacenice > Nahled navrhu trasy,
// do skutecne trasy prepise BrosOverwatch > Tlacenice > Pouzit navrh trasy.
public class PushRouteDraft : MonoBehaviour
{
    [Tooltip("Soucasna trasa - pro porovnani delky; zaobleni rohu, checkpointy a odstup Yarisu se berou z ni.")]
    public PushRoute current;

#if UNITY_EDITOR
    const float GiantRadius = 0.85f, GiantHeight = 5.4f;
    static readonly Color Orange = new Color(1f, 0.55f, 0.1f);
    static readonly Color Team0 = new Color(0.3f, 0.64f, 1f), Team1 = new Color(1f, 0.35f, 0.3f);
    static readonly Color StartColor = new Color(1f, 0.85f, 0.1f), Good = new Color(0.35f, 1f, 0.45f), Bad = new Color(1f, 0.3f, 0.25f);

    struct SpawnInfo
    {
        public Transform marker;
        public int team, level;
        public Vector3 honza;
        public float distance;
        public bool barn;
    }

    readonly List<Vector3> path = new List<Vector3>();     // vzorky trasy na zemi
    readonly List<(Collider collider, float s, bool giant)> blockers = new List<(Collider, float, bool)>();
    readonly List<SpawnInfo> spawnInfo = new List<SpawnInfo>();
    Vector3[] line, left, right;
    float length, step = 0.25f;
    double signature = double.NaN;
    Vector3 carSize = new Vector3(1.8f, 1.5f, 4.2f);
    HashSet<Collider> ignore = new HashSet<Collider>();

    float Radius => current != null ? current.cornerRadius : 7f;
    float Offset => current != null ? current.robotOffset : 5.1f;
    float HalfWidth => current != null ? current.halfWidth : 3f;
    float[] Checkpoints => current != null && current.checkpoints != null && current.checkpoints.Length > 0 ? current.checkpoints : new[] { 35f, 65f };
    float Center => length * 0.5f;

    // Honza na urovni 'level' tymu 'team' (0 = START, 1.. = Yaris tymu na checkpointu).
    float HonzaAt(int team, int level)
    {
        if (level <= 0) return Center;
        var cps = Checkpoints;
        return Center + (team == 0 ? 1f : -1f) * cps[Mathf.Min(level, cps.Length) - 1];
    }

    Vector3 Point(float s)
    {
        if (path.Count == 0) return transform.position;
        if (path.Count == 1) return path[0];
        float f = Mathf.Clamp(s, 0f, length) / step;
        int i = Mathf.Clamp((int)f, 0, path.Count - 2);
        return Vector3.Lerp(path[i], path[i + 1], f - i);
    }

    Vector3 Forward(float s)
    {
        Vector3 d = Point(s + 0.75f) - Point(s - 0.75f);
        d.y = 0f;
        return d.sqrMagnitude > 1e-6f ? d.normalized : Vector3.forward;
    }

    Vector3 Right(float s) => Vector3.Cross(Vector3.up, Forward(s));

    List<Transform> Nodes()
    {
        var nodes = new List<Transform>();
        foreach (Transform child in transform)
            if (child.name.StartsWith("Bod_")) nodes.Add(child);
        nodes.Sort((a, b) => Index(a).CompareTo(Index(b)));
        return nodes;
    }

    static int Index(Transform node) => int.TryParse(node.name.Substring(4), out int index) ? index : 0;

    static bool TryParseSpawn(string name, out int team, out int level)
    {
        team = level = 0;
        // Spawn_T{tym}_{uroven}
        if (!name.StartsWith("Spawn_T") || name.Length < 10) return false;
        var parts = name.Substring(7).Split('_');
        return parts.Length == 2 && int.TryParse(parts[0], out team) && int.TryParse(parts[1], out level) && team >= 0 && team <= 1;
    }

    // Zmenilo se neco (body, spawny, nastaveni soucasne trasy)?
    double Signature()
    {
        double sum = Radius * 1000.0 + Offset * 17.0;
        foreach (float cp in Checkpoints) sum += cp * 3.1;
        int k = 1;
        foreach (var t in GetComponentsInChildren<Transform>(true))
        {
            Vector3 p = t.position;
            sum += (p.x * 1.0 + p.y * 1.7 + p.z * 2.3) * k + t.name.GetHashCode() % 1000 * 1e-3 * k;
            k++;
        }
        return sum + k * 1e6;
    }

    void Refresh()
    {
        double now = Signature();
        if (now == signature) return;
        signature = now;
        Physics.SyncTransforms();

        var corners = new List<Vector3>();
        foreach (var node in Nodes()) corners.Add(node.position);
        var flat = new List<Vector3>();
        length = PushRoute.Sample(corners, Radius, flat);
        step = flat.Count > 1 ? length / (flat.Count - 1) : 0.25f;
        float baseY = transform.root.position.y;
        path.Clear();
        foreach (var p in flat) path.Add(Ground(p, baseY));

        int count = path.Count;
        line = new Vector3[count];
        for (int i = 0; i < count; i++) line[i] = path[i] + Vector3.up * 0.3f;
        int edges = Mathf.Max(2, Mathf.CeilToInt(length) + 1);
        left = new Vector3[edges];
        right = new Vector3[edges];
        for (int i = 0; i < edges; i++)
        {
            float s = length * i / (edges - 1);
            Vector3 p = Point(s) + Vector3.up * 0.2f, r = Right(s) * HalfWidth;
            left[i] = p - r;
            right[i] = p + r;
        }

        MeasureCar();
        FindBlockers();
        MeasureSpawns();
    }

    // Rozmery Yarisu a kolize robota (ten se ve hre presune na trasu, nepocita se jako prekazka).
    void MeasureCar()
    {
        ignore = new HashSet<Collider>();
        var group = current != null ? current.transform.parent : transform.parent;
        var robot = group != null ? group.GetComponentInChildren<PushRobot>(true) : null;
        if (robot == null) return;
        foreach (var c in robot.GetComponentsInChildren<Collider>(true)) ignore.Add(c);
        var box = robot.cargo != null ? robot.cargo.GetComponentInChildren<BoxCollider>(true) : null;
        if (box != null)
        {
            Vector3 scale = box.transform.lossyScale;
            carSize = Vector3.Scale(box.size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
        }
    }

    static bool Ignored(Collider c) => c == null || c.isTrigger || !c.enabled || c.GetComponentInParent<ZoneGate>() != null;

    bool Blocks(Collider c, float minTop) => !ignore.Contains(c) && !Ignored(c) && c.bounds.max.y > minTop;

    void FindBlockers()
    {
        blockers.Clear();
        var seen = new HashSet<Collider>();
        float carHeight = Mathf.Max(0.2f, carSize.y - 0.3f);
        Vector3 half = new Vector3(carSize.x * 0.5f + 0.05f, carHeight * 0.5f, carSize.z * 0.5f + 0.05f);
        for (float s = 0f; s <= length + 0.001f; s += 0.5f)
        {
            Vector3 p = Point(s);
            var rotation = Quaternion.LookRotation(Forward(s), Vector3.up);
            foreach (var c in Physics.OverlapBox(p + Vector3.up * (0.3f + carHeight * 0.5f), half, rotation, ~0, QueryTriggerInteraction.Ignore))
                if (Blocks(c, p.y + 0.3f) && seen.Add(c)) blockers.Add((c, s, false));
            foreach (var c in Physics.OverlapCapsule(p + Vector3.up * (GiantRadius + 0.35f), p + Vector3.up * (GiantHeight - GiantRadius), GiantRadius, ~0, QueryTriggerInteraction.Ignore))
                if (Blocks(c, p.y + 0.35f) && seen.Add(c)) blockers.Add((c, s, true));
        }
    }

    void MeasureSpawns()
    {
        spawnInfo.Clear();
        var group = transform.Find("Spawny");
        if (group == null) return;
        var barns = Barns();
        foreach (Transform marker in group)
        {
            // jen zakladny (spawny po checkpointech se nepouzivaji)
            if (!TryParseSpawn(marker.name, out int team, out int level) || level != 0) continue;
            Vector3 honza = Point(HonzaAt(team, level));
            bool barn = false;
            foreach (var (floor, bounds) in barns)
                if (InBarn(floor, bounds, marker.position)) { barn = true; break; }
            spawnInfo.Add(new SpawnInfo { marker = marker, team = team, level = level, honza = honza, distance = Flat(marker.position, honza), barn = barn });
        }
    }

    static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

    // Stodoly mapy (jako SpawnBarn: objekt "Stodola..." s podlahou "Podlaha").
    List<(Transform floor, Bounds bounds)> Barns()
    {
        var list = new List<(Transform, Bounds)>();
        foreach (var t in transform.root.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.StartsWith("Stodola")) continue;
            var floor = t.Find("Podlaha");
            var filter = floor != null ? floor.GetComponent<MeshFilter>() : null;
            if (filter != null && filter.sharedMesh != null) list.Add((floor, filter.sharedMesh.bounds));
        }
        return list;
    }

    // Stejne jako SpawnBarn.AtSpawn (spawn tesne pred stodolou se pocita taky).
    static bool InBarn(Transform floor, Bounds bounds, Vector3 world)
    {
        const float Margin = 2.5f, Below = 2f, InsideHeight = 4.5f;
        Vector3 p = floor.InverseTransformPoint(world);
        Vector3 c = bounds.center, e = bounds.extents;
        float top = c.y + e.y;
        return Mathf.Abs(p.x - c.x) <= e.x + Margin && Mathf.Abs(p.z - c.z) <= e.z + Margin && p.y >= top - Below && p.y <= top + InsideHeight;
    }

    // Zem pod bodem (jako PushSetup.RouteGround): nejvyssi velka plocha - teren, dlazba, poklop; ne bedna, seno ani tunel.
    public static Vector3 Ground(Vector3 at, float baseY)
    {
        Vector3 best = at;
        float bestY = float.MinValue;
        foreach (var hit in Physics.RaycastAll(new Vector3(at.x, baseY + 6f, at.z), Vector3.down, 12f, ~0, QueryTriggerInteraction.Ignore))
        {
            var c = hit.collider;
            if (Ignored(c) || hit.normal.y < 0.7f) continue;
            if (c.name == "Ramp" || hit.point.y < baseY - 1f) continue;
            Bounds b = c.bounds;
            bool ground = b.size.x >= 6f || b.size.z >= 6f || c.name == "PoklopTunelu";
            if (!ground || b.size.y > 6f && c.name != "Teren") continue;
            if (hit.point.y > bestY) { bestY = hit.point.y; best = hit.point; }
        }
        return best;
    }

    float BaseDistance(int team)
    {
        foreach (var info in spawnInfo)
            if (info.team == team && info.level == 0) return info.distance;
        return -1f;
    }

    static Color SpawnColor(SpawnInfo info)
    {
        bool ok = info.distance >= 50f && info.distance <= 90f;
        return ok ? Good : (info.distance < 30f || info.distance > 120f ? Bad : Orange);
    }

    string Where(Vector3 world)
    {
        Vector3 local = transform.root.InverseTransformPoint(world);
        return $"({local.x:0}, {local.z:0})";
    }

    static string PathOf(Transform t)
    {
        string p = t.name;
        for (var parent = t.parent; parent != null && parent.parent != null; parent = parent.parent) p = parent.name + "/" + p;
        return p;
    }

    string SpawnText(SpawnInfo info) =>
        $"{info.marker.name} (základna strany {info.team}): {info.distance:0} m od startu Honzy" + (info.barn ? ", ve stodole" : ", mimo stodolu");

    // Zprava do Console a Temp/PushRouteDraft.txt (vola menu; jde i z kontextoveho menu komponenty).
    [ContextMenu("Vypsat zprávu do Console")]
    public void Report()
    {
        signature = double.NaN;
        Refresh();
        var sb = new StringBuilder();
        float now = current != null ? current.Length : 0f;
        sb.AppendLine($"Délka {length:0} m (dnešní trasa {now:0} m), START {Where(Point(Center))} v souřadnicích Domašova.");
        sb.AppendLine($"Od START k základně: strana 0 {BaseDistance(0):0} m, strana 1 {BaseDistance(1):0} m (vzdušně).");
        for (int i = 0; i < Checkpoints.Length; i++)
            sb.AppendLine($"CP{i + 1}: tým 0 Honza {Where(Point(HonzaAt(0, i + 1)))}, tým 1 Honza {Where(Point(HonzaAt(1, i + 1)))}");
        sb.AppendLine("Základny (každý tým hraje jedno kolo z každé; zelená = 50–90 m od startu):");
        foreach (var info in spawnInfo)
            sb.AppendLine("  " + SpawnText(info) + (SpawnColor(info) == Good ? "" : "  <- zkontrolovat"));
        if (blockers.Count == 0) sb.AppendLine("V cestě nic nestojí (Yaris ani Honza do ničeho nenarazí).");
        else
        {
            sb.AppendLine($"V cestě stojí ({blockers.Count}) - po přesunutí trasy je odklidí úklid koridoru, budovy jen nahlásí:");
            foreach (var (collider, s, giant) in blockers)
                sb.AppendLine($"  {s:0} m: {PathOf(collider.transform)}{(giant ? " (jen Honza)" : "")}");
        }
        System.IO.File.WriteAllText("Temp/PushRouteDraft.txt", sb.ToString());
        Debug.Log($"[Tlacenice] Náhled návrhu trasy (Temp/PushRouteDraft.txt):\n{sb}", this);
    }

    // ---------------- kresleni ----------------

    static GUIStyle style;

    static GUIStyle Style(Color color)
    {
        if (style == null || style.normal.background == null)
        {
            var background = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            background.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.65f));
            background.Apply();
            style = new GUIStyle(EditorStyles.boldLabel) { padding = new RectOffset(5, 5, 2, 2) };
            style.normal.background = background;
        }
        style.normal.textColor = color;
        return style;
    }

    void OnDrawGizmos()
    {
        if (Application.isPlaying) return;
        Refresh();
        if (path.Count < 2) return;

        // cara po zemi a koridor, ktery musi byt volny
        Handles.color = Orange;
        Handles.DrawAAPolyLine(7f, line);
        Handles.color = new Color(Orange.r, Orange.g, Orange.b, 0.45f);
        Handles.DrawAAPolyLine(2f, left);
        Handles.DrawAAPolyLine(2f, right);

        // START, Yarisy, checkpointy, konce
        float now = current != null ? current.Length : 0f;
        Marker(Center, StartColor, 1.3f, $"NÁVRH: START Honzy\ndélka {length:0} m (dnes {now:0} m)\nzákladna strany 0: {BaseDistance(0):0} m, strany 1: {BaseDistance(1):0} m\nv cestě: {blockers.Count}");
        Car(Center + Offset, Team0);
        Car(Center - Offset, Team1);
        for (int i = 0; i < Checkpoints.Length; i++)
        {
            Marker(Center + Offset + Checkpoints[i], Team0, 0.9f, $"CP tým 0 #{i + 1}");
            Marker(Center - Offset - Checkpoints[i], Team1, 0.9f, $"CP tým 1 #{i + 1}");
        }
        Marker(0f, Team0, 1.5f, "KONEC u základny týmu 0");
        Marker(length, Team1, 1.5f, "KONEC u základny týmu 1");

        // spawny: kostka, tecky k Honzovi na jejich urovni, popisek
        foreach (var info in spawnInfo)
        {
            Color team = info.team == 0 ? Team0 : Team1;
            Gizmos.color = team;
            Gizmos.DrawWireCube(info.marker.position + Vector3.up, new Vector3(1.2f, 2f, 1.2f));
            Handles.color = new Color(team.r, team.g, team.b, 0.7f);
            Handles.DrawDottedLine(info.marker.position + Vector3.up * 0.5f, info.honza + Vector3.up * 0.5f, 4f);
            Handles.Label(info.marker.position + Vector3.up * 3f, SpawnText(info), Style(SpawnColor(info)));
        }

        // co stoji v ceste
        foreach (var (collider, s, giant) in blockers)
        {
            if (collider == null) continue;
            Bounds b = collider.bounds;
            Gizmos.color = Bad;
            Gizmos.DrawWireCube(b.center, b.size);
            Handles.Label(new Vector3(b.center.x, b.max.y + 0.4f, b.center.z), collider.name, Style(Bad));
        }
    }

    void Marker(float s, Color color, float size, string label)
    {
        Vector3 p = Point(s);
        Gizmos.color = color;
        Gizmos.DrawWireSphere(p + Vector3.up * size, size);
        Vector3 r = Right(s) * (HalfWidth + 0.5f);
        Handles.color = color;
        Handles.DrawAAPolyLine(4f, p - r + Vector3.up * 0.3f, p + r + Vector3.up * 0.3f);
        Handles.Label(p + Vector3.up * (size * 2f + 0.6f), label, Style(color));
    }

    void Car(float s, Color color)
    {
        Vector3 p = Point(s);
        var old = Gizmos.matrix;
        Gizmos.matrix = Matrix4x4.TRS(p + Vector3.up * (carSize.y * 0.5f), Quaternion.LookRotation(Forward(s), Vector3.up), Vector3.one);
        Gizmos.color = color;
        Gizmos.DrawWireCube(Vector3.zero, carSize);
        Gizmos.matrix = old;
    }
#endif
}

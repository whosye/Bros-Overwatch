using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Horni lista rezimu Tlacenice (misto TopBarUI): cas zapasu, pruh trasy s obema Yarisy a stav Honzy.
// Pruh: vlevo zakladna tymu 0, vpravo zakladna tymu 1, uprostred start. Yaris tymu 0 (modry) jede doprava,
// Yaris tymu 1 (cerveny) doleva - barevne vyplneni = jak daleko ho tym dotlacil. Oranzova znacka = Honza.
// Kosoctverce = checkpointy (plne = dosazene). Pod pruhem: kdo tlaci / sporny / Honza bezi k Yarisu, metry obou tymu.
// 2. kolo (jako u dobyvani): na pruhu pruhledne vyplneni a carka = kam tym dotlacil v 1. kole, pod pruhem cil
// (kolik chybi na vedeni za obe kola / o kolik se vede). Zacatek prodlouzeni ohlasi banner.
public class PushUI
{
    const float BarWidth = 640f, BarHeight = 14f, CenterWidth = 180f;
    static readonly Color Dark = new Color(0.05f, 0.07f, 0.1f, 0.88f);
    static readonly Color Overtime = new Color(1f, 0.62f, 0.12f);
    static readonly Color Contested = new Color(1f, 0.62f, 0.12f);
    static readonly Color GoalColor = new Color(1f, 0.82f, 0.15f);   // jako cil 2. kola u dobyvani (CaptureUI)

    GameObject root;
    Image centerEdge, fill0, fill1, car0, car1, robot;
    Image ghost0, ghost1, ghostLine0, ghostLine1;   // 1. kolo (ve 2. kole)
    TextMeshProUGUI clock, phase, status, distances, base0, base1, target;
    Image overtimePlate;
    int lastPhase = -1;
    readonly Image[] marks0 = new Image[4], marks1 = new Image[4];
    readonly Image[] markFill0 = new Image[4], markFill1 = new Image[4];

    public void Build(Transform canvas)
    {
        var top = new Vector2(0.5f, 1f);
        root = UiKit.MakeImage(canvas, "TlaceniceLista", Color.clear, top, new Vector2(0f, -40f), new Vector2(900f, 80f)).gameObject;
        var mid = new Vector2(0.5f, 0.5f);

        var centerBox = UiKit.MakeImage(root.transform, "Stred", Dark, mid, Vector2.zero, new Vector2(CenterWidth, 70f));
        centerEdge = UiKit.MakeImage(centerBox.transform, "Hrana", UiKit.Accent, new Vector2(0.5f, 0f), new Vector2(0f, 2f), new Vector2(CenterWidth, 4f));
        clock = UiKit.MakeText(centerBox.transform, "Cas", "", 38, TextAlignmentOptions.Center, mid, new Vector2(0f, 8f), new Vector2(CenterWidth, 44f));
        clock.fontStyle = FontStyles.Bold | FontStyles.Italic;
        phase = UiKit.MakeText(centerBox.transform, "Faze", "", 16, TextAlignmentOptions.Center, mid, new Vector2(0f, -22f), new Vector2(CenterWidth, 20f),
            new Color(0.8f, 0.83f, 0.9f));
        phase.fontStyle = FontStyles.Bold;

        // pruh trasy
        var bar = UiKit.MakeImage(root.transform, "Pruh", Dark, mid, new Vector2(0f, -56f), new Vector2(BarWidth + 8f, BarHeight + 8f));
        var back = UiKit.MakeImage(bar.transform, "Podklad", new Color(1f, 1f, 1f, 0.08f), mid, Vector2.zero, new Vector2(BarWidth, BarHeight));
        // 1. kolo (vidi se jen ve 2. kole): pod soucasnym postupem, ten ho prekryje, az ho tym prekona
        ghost0 = UiKit.MakeImage(back.transform, "Kolo1_0", Ghost(UiKit.Team0), mid, Vector2.zero, new Vector2(0f, BarHeight));
        ghost0.rectTransform.pivot = new Vector2(0f, 0.5f);
        ghost1 = UiKit.MakeImage(back.transform, "Kolo1_1", Ghost(UiKit.Team1), mid, Vector2.zero, new Vector2(0f, BarHeight));
        ghost1.rectTransform.pivot = new Vector2(1f, 0.5f);
        fill0 = UiKit.MakeImage(back.transform, "Postup0", UiKit.Team0, mid, Vector2.zero, new Vector2(0f, BarHeight));
        fill0.rectTransform.pivot = new Vector2(0f, 0.5f);   // od startu doprava
        fill1 = UiKit.MakeImage(back.transform, "Postup1", UiKit.Team1, mid, Vector2.zero, new Vector2(0f, BarHeight));
        fill1.rectTransform.pivot = new Vector2(1f, 0.5f);   // od startu doleva
        UiKit.MakeImage(back.transform, "Start", new Color(1f, 1f, 1f, 0.7f), mid, Vector2.zero, new Vector2(2f, BarHeight + 8f));
        ghostLine0 = UiKit.MakeImage(back.transform, "Kolo1Carka0", Color.white, mid, Vector2.zero, new Vector2(3f, BarHeight + 10f));
        ghostLine1 = UiKit.MakeImage(back.transform, "Kolo1Carka1", Color.white, mid, Vector2.zero, new Vector2(3f, BarHeight + 10f));

        for (int i = 0; i < marks0.Length; i++)
        {
            MakeMark(back.transform, out marks0[i], out markFill0[i]);
            MakeMark(back.transform, out marks1[i], out markFill1[i]);
        }
        car0 = MakeCar(back.transform, UiKit.Team0);
        car1 = MakeCar(back.transform, UiKit.Team1);
        robot = UiKit.MakeImage(back.transform, "Honza", UiKit.Accent, mid, new Vector2(0f, BarHeight * 0.5f + 7f), new Vector2(12f, 12f));
        robot.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);

        base0 = UiKit.MakeText(bar.transform, "Zakladna0", "", 15, TextAlignmentOptions.Right, mid, new Vector2(-BarWidth * 0.5f - 76f, 0f), new Vector2(140f, 22f), UiKit.Team0);
        base0.fontStyle = FontStyles.Bold;
        base1 = UiKit.MakeText(bar.transform, "Zakladna1", "", 15, TextAlignmentOptions.Left, mid, new Vector2(BarWidth * 0.5f + 76f, 0f), new Vector2(140f, 22f), UiKit.Team1);
        base1.fontStyle = FontStyles.Bold;

        status = UiKit.MakeText(root.transform, "Stav", "", 20, TextAlignmentOptions.Center, mid, new Vector2(0f, -82f), new Vector2(700f, 26f));
        status.fontStyle = FontStyles.Bold | FontStyles.Italic;
        distances = UiKit.MakeText(root.transform, "Metry", "", 15, TextAlignmentOptions.Center, mid, new Vector2(0f, -102f), new Vector2(700f, 20f),
            new Color(0.82f, 0.85f, 0.92f));
        target = UiKit.MakeText(root.transform, "Cil", "", 17, TextAlignmentOptions.Center, mid, new Vector2(0f, -124f), new Vector2(760f, 22f), GoalColor);
        target.fontStyle = FontStyles.Bold;

        overtimePlate = UiKit.MakeImage(root.transform, "Prodlouzeni", Overtime, mid, new Vector2(0f, -164f), new Vector2(260f, 30f));
        var overtimeText = UiKit.MakeText(overtimePlate.transform, "Text", "»  PRODLOUŽENÍ  «", 22, TextAlignmentOptions.Center, mid, Vector2.zero, new Vector2(260f, 30f),
            new Color(0.08f, 0.05f, 0.02f));
        overtimeText.fontStyle = FontStyles.Bold | FontStyles.Italic;

        root.SetActive(false);
    }

    static Color Ghost(Color team) => new Color(team.r, team.g, team.b, 0.32f);

    static void MakeMark(Transform parent, out Image mark, out Image fill)
    {
        mark = UiKit.MakeImage(parent, "Checkpoint", new Color(1f, 1f, 1f, 0.6f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(14f, 14f));
        mark.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
        fill = UiKit.MakeImage(mark.transform, "Plne", Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(9f, 9f));
    }

    // Yaris na pruhu: bily ramecek s vnitrkem v barve tymu.
    static Image MakeCar(Transform parent, Color color)
    {
        var frame = UiKit.MakeImage(parent, "Yaris", Color.white, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(12f, BarHeight + 12f));
        UiKit.MakeImage(frame.transform, "Barva", color, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(8f, BarHeight + 8f));
        return frame;
    }

    public void Tick(PlayerHero local, bool playing, MatchManager match)
    {
        if (root == null) return;
        var route = PushRoute.Active;
        bool show = playing && match != null && match.IsPushMode && !match.IsOver && route != null;
        if (root.activeSelf != show) root.SetActive(show);
        if (!show)
        {
            lastPhase = -1;
            return;
        }

        var localTeam = local != null ? local.GetComponent<PlayerTeam>() : null;
        int mine = localTeam != null ? localTeam.teamId.Value : -1;

        // cas a faze (jako horni lista dobyvani: behem hry cislo kola)
        int seconds = Mathf.Max(0, match.secondsLeft.Value);
        int roundPhase = match.roundPhase.Value;
        bool overtime = roundPhase == MatchManager.RoundOvertime;
        bool second = match.round.Value >= 2;
        phase.text = roundPhase == MatchManager.RoundIntermission ? "VÝMĚNA STRAN"
            : roundPhase == MatchManager.RoundSetup ? "PŘÍPRAVA" : overtime ? "PRODLOUŽENÍ" : $"{match.round.Value}. KOLO";

        // prodlouzeni prave zacalo: banner (jako u dobyvani)
        if (lastPhase >= 0 && overtime && lastPhase != MatchManager.RoundOvertime)
        {
            float lead0 = match.PushTotal(0) - match.PushTotal(1);
            int leader = Mathf.Abs(lead0) < 0.1f ? -1 : lead0 > 0f ? 0 : 1;
            string hint = mine < 0 ? "" : leader < 0 ? "Tlačte - kdo dotlačí dál, vede!" : leader == mine ? "Vyžeňte soupeře od Honzy!" : "Držte se u Honzy a tlačte!";
            CaptureUI.Headline("PRODLOUŽENÍ", hint, Overtime, 2.8f);
            var listener = Camera.main != null ? Camera.main.transform.position : Vector3.zero;
            ProceduralSfx.Play(ProceduralSfx.CaptureUnlock, listener, 0.6f);
        }
        lastPhase = roundPhase;
        clock.text = overtime ? "0:00" : $"{seconds / 60}:{seconds % 60:00}";
        bool hurry = roundPhase == MatchManager.RoundAttack && seconds <= 30;
        clock.color = overtime ? Overtime : hurry
            ? Color.Lerp(new Color(1f, 0.35f, 0.3f), Color.white, Mathf.PingPong(Time.unscaledTime * 2f, 1f) * (seconds <= 10 ? 1f : 0.3f))
            : Color.white;
        int owner = match.PushOwner;
        centerEdge.color = overtime ? Overtime : owner >= 0 ? UiKit.TeamColor(owner) : UiKit.Accent;
        if (overtimePlate.gameObject.activeSelf != overtime) overtimePlate.gameObject.SetActive(overtime);
        if (overtime) overtimePlate.color = Color.Lerp(Overtime, Color.white, Mathf.PingPong(Time.unscaledTime * 2.5f, 1f) * 0.35f);

        // pruh: Yarisy, postup, Honza
        float center = route.Center;
        float s0 = PushRobot.DisplayCars[0] >= 0f ? PushRobot.DisplayCars[0] : match.PushCarOf(route, 0);
        float s1 = PushRobot.DisplayCars[1] >= 0f ? PushRobot.DisplayCars[1] : match.PushCarOf(route, 1);
        float sRobot = PushRobot.DisplayRobot >= 0f ? PushRobot.DisplayRobot : match.PushRobotOf(route);
        fill0.rectTransform.sizeDelta = new Vector2(Mathf.Max(0f, BarX(route, s0)), BarHeight);
        fill1.rectTransform.sizeDelta = new Vector2(Mathf.Max(0f, -BarX(route, s1)), BarHeight);
        car0.rectTransform.anchoredPosition = new Vector2(BarX(route, s0), 0f);
        car1.rectTransform.anchoredPosition = new Vector2(BarX(route, s1), 0f);
        robot.rectTransform.anchoredPosition = new Vector2(BarX(route, sRobot), BarHeight * 0.5f + 7f);
        int state = match.pushState.Value;
        robot.color = state == MatchManager.PushContested ? Contested : owner >= 0 ? Color.Lerp(UiKit.Accent, UiKit.TeamColor(owner), 0.6f) : UiKit.Accent;

        // 2. kolo: kam tym dotlacil v 1. kole (pruh je zrcadlovy, takze na stejnem miste jako tehdy)
        bool chasing = ShowsGoal(match);
        SetGhost(ghost0, ghostLine0, chasing, route, match, 0);
        SetGhost(ghost1, ghostLine1, chasing, route, match, 1);

        for (int i = 0; i < marks0.Length; i++)
        {
            bool on = i < route.CheckpointCount;
            SetMark(marks0[i], markFill0[i], on, BarX(route, route.Checkpoint(MatchManager.PushSide(0), i)), i < match.pushCheckpoints0.Value, UiKit.Team0);
            SetMark(marks1[i], markFill1[i], on, BarX(route, route.Checkpoint(MatchManager.PushSide(1), i)), i < match.pushCheckpoints1.Value, UiKit.Team1);
        }

        base0.text = mine == 0 ? "VY  «" : $"{MatchManager.TeamName(0)}  «";
        base1.text = mine == 1 ? "»  VY" : $"»  {MatchManager.TeamName(1)}";

        // stav Honzy
        int pushers0 = match.PushersOf(0), pushers1 = match.PushersOf(1);
        switch (state)
        {
            case MatchManager.PushLocked:
                status.text = "Honza se probouzí…";
                status.color = UiKit.Accent;
                break;
            case MatchManager.PushContested:
                status.text = $"SPORNÝ  ·  u Honzy jsou oba týmy ({pushers0} : {pushers1})";
                status.color = Contested;
                break;
            case MatchManager.PushWalking:
                status.text = $"HONZA BĚŽÍ K YARISU: {MatchManager.TeamName(owner)}{(owner == mine ? " (VÁŠ)" : "")}";
                status.color = UiKit.TeamColor(owner);
                break;
            case MatchManager.PushPushing:
                int count = owner == 0 ? pushers0 : pushers1;
                status.text = $"TLAČÍ {MatchManager.TeamName(owner)}{(owner == mine ? " (VY)" : "")}  ·  {new string('»', Mathf.Clamp(count, 1, 3))}";
                status.color = UiKit.TeamColor(owner);
                break;
            default:
                status.text = owner < 0 ? "HONZA ČEKÁ UPROSTŘED  ·  dojdi k němu" : "HONZA STOJÍ  ·  nikdo u něj není";
                status.color = new Color(0.85f, 0.88f, 0.95f);
                break;
        }
        // dotlaceno: v 1. kole metry kola, ve 2. kole soucet (a kolik z toho bylo v 1. kole)
        string Meters(int team) => second
            ? $"{MatchManager.TeamName(team)}: {match.PushTotal(team):0} m  <size=80%>({match.PushFirst(team):0} + {match.PushBest(team):0})</size>"
            : $"{MatchManager.TeamName(team)}: {match.PushBest(team):0} m";
        distances.text = (second ? "CELKEM      " : "")
            + $"<color=#{ColorUtility.ToHtmlStringRGB(UiKit.Team0)}>{Meters(0)}</color>      "
            + $"<color=#{ColorUtility.ToHtmlStringRGB(UiKit.Team1)}>{Meters(1)}</color>";

        // cil 2. kola (jako "Cil: ..." u dobyvani): rozhoduje soucet za obe kola
        string goal = "";
        Color goalColor = GoalColor;
        if (chasing)
        {
            float lead0 = match.PushTotal(0) - match.PushTotal(1);
            if (mine >= 0)
            {
                float lead = mine == 0 ? lead0 : -lead0;
                if (lead >= 0.5f)
                {
                    goal = $"VEDETE o {lead:0} m za obě kola  ·  udržte to";
                    goalColor = new Color(0.55f, 1f, 0.65f);
                }
                else if (lead <= -0.5f)
                    goal = $"Cíl: na vedení chybí {-lead:0} m  ·  dotlačte Yaris dál než soupeř";
                else
                    goal = "Za obě kola nerozhodně  ·  kdo teď dotlačí dál, vede";
            }
            else
                goal = Mathf.Abs(lead0) < 0.5f ? "Za obě kola nerozhodně"
                    : $"Vede {MatchManager.TeamName(lead0 > 0f ? 0 : 1)} o {Mathf.Abs(lead0):0} m za obě kola";
        }
        target.text = goal;
        target.color = goalColor;
    }

    // Ukazuje se pod pruhem radek s cilem 2. kola? (ObjectiveHintUI pak da ukol o radek niz)
    public static bool ShowsGoal(MatchManager match) => match != null && match.IsPushMode && match.round.Value >= 2
        && match.roundPhase.Value != MatchManager.RoundIntermission;

    // Pruhledne vyplneni a carka: kam tym dotlacil v 1. kole. Az ho prekona, carka zbledne (prekryje ji postup).
    static void SetGhost(Image fill, Image line, bool on, PushRoute route, MatchManager match, int team)
    {
        if (fill.gameObject.activeSelf != on)
        {
            fill.gameObject.SetActive(on);
            line.gameObject.SetActive(on);
        }
        if (!on) return;
        float x = BarX(route, MatchManager.PushCarStart(route, team) + MatchManager.PushDirection(team) * match.PushFirst(team));
        fill.rectTransform.sizeDelta = new Vector2(Mathf.Abs(x), BarHeight);
        line.rectTransform.anchoredPosition = new Vector2(x, 0f);
        bool beaten = match.PushBest(team) > match.PushFirst(team) + 0.1f;
        line.color = beaten ? new Color(1f, 1f, 1f, 0.45f) : Color.Lerp(UiKit.TeamColor(team), Color.white, 0.5f);
    }

    // s na trase -> x na pruhu (stred trasy uprostred). Zakladna tymu 0 je na pruhu vzdy vlevo:
    // v 1. kole s = 0 vlevo, ve 2. kole (vymena stran) je pruh zrcadlovy.
    static float BarX(PushRoute route, float s)
    {
        float f = Mathf.Clamp01(s / Mathf.Max(1f, route.Length));
        if (MatchManager.PushSwapped) f = 1f - f;
        return (f - 0.5f) * BarWidth;
    }

    static void SetMark(Image mark, Image fill, bool on, float x, bool reached, Color color)
    {
        if (mark.gameObject.activeSelf != on) mark.gameObject.SetActive(on);
        if (!on) return;
        mark.rectTransform.anchoredPosition = new Vector2(x, 0f);
        mark.color = reached ? color : new Color(color.r, color.g, color.b, 0.75f);
        fill.color = reached ? color : new Color(0.05f, 0.07f, 0.1f, 1f);
    }
}

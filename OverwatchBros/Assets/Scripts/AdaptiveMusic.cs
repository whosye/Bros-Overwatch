using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public sealed class AdaptiveMusic : MonoBehaviour
{
    const float MenuMusicGain = .22f;
    const float MatchMusicGain = 1f;
    const float CaptureMinGain = .35f;
    const float CaptureMinCutoff = 450f;
    const float CaptureCurvePower = 3f;
    const float CaptureFadeInSeconds = .35f;
    const float CaptureFadeOutSeconds = .45f;
    const string CaptureCue = "attack.capture";
    float captureMusicProgress, captureFade;
    double? capturePosition;
    (MatchManager match, int round, int point) capturePoint;
    MusicCueLibrary.Playback captureTrack;
    bool capturePlaying, captureOwnsPoint;
    static AdaptiveMusic instance;
    MusicCuePlayer player, capturePlayer;
    MusicCueLibrary.Soundtrack soundtrack;
    AudioClip original;
    Dictionary<string, MusicCueLibrary.Playback> cues;
    int timingRevision;
    readonly HashSet<AudioClip> usedClips = new();
    string bed, sting, playing;
    MatchManager previousMatch;
    int previousMode, previousRound, previousCheckpointCount;
    bool previousInMatch, previousOver;

    public static bool OwnsMenu(bool lobby) => instance != null &&
        (instance.soundtrack?.id != MusicCueLibrary.Original || instance.Has("menu") || lobby && instance.Has("lobby"));

    internal static bool MenuCueActive => instance != null && (instance.playing is "menu" or "lobby") &&
        !instance.player.Finished;

    public static bool BeginPotg()
    {
        if (instance == null) return false;
        instance.RefreshSoundtrack();
        instance.player.Stop();
        instance.playing = null;
        instance.sting = null;
        return instance.Has("potg");
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics() => instance = null;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        if (instance != null) return;
        instance = new GameObject("Adaptive Music").AddComponent<AdaptiveMusic>();
        DontDestroyOnLoad(instance.gameObject);
        instance.player = new MusicCuePlayer(instance.transform);
        instance.capturePlayer = new MusicCuePlayer(instance.transform);
        var library = Resources.Load<GameAudioLibrary>("GameAudioLibrary");
        instance.original = library != null ? library.menuMusic : null;
        instance.RefreshSoundtrack();
    }

    void RefreshSoundtrack()
    {
        var selection = PotgUI.SoundtrackId is string winnerKit
            ? MusicCueLibrary.FindSoundtrack(winnerKit) : MusicCueLibrary.Selection;
        if (soundtrack == selection)
        {
            if (timingRevision != MusicCueLibrary.TimingRevision) ResolveCues();
            return;
        }
        player.Stop();
        ResetCapture();
        playing = null;
        sting = null;
        foreach (var clip in usedClips)
            if (clip != null && clip != original) clip.UnloadAudioData();
        usedClips.Clear();
        soundtrack = selection;
        ResolveCues();
        string menuClip = Has("menu") ? cues["menu"].clip.name : original != null ? original.name : "(žádná)";
        string lobbyClip = Has("lobby") ? cues["lobby"].clip.name : menuClip;
        Debug.Log($"[Hudba] {soundtrack.label}, menu: {menuClip}, lobby: {lobbyClip}, zapnuto: {GameSettings.MusicEnabled}.");
    }

    void ResolveCues()
    {
        timingRevision = MusicCueLibrary.TimingRevision;
        cues = MusicCueLibrary.Resolve(soundtrack, original);
        var main = soundtrack.main;
        if (main != null && !Has("menu"))
            cues["menu"] = new MusicCueLibrary.Playback(main,
                new MusicCueLibrary.Cue { id = "menu", enabled = true, end = main.length, loop = true });
    }

    bool Has(string id) => id != null && cues != null && cues.ContainsKey(id);

    void Update()
    {
        using var perfScope = PerfMarkers.Music.Auto();
        RefreshSoundtrack();
        var match = MatchManager.Instance;
        var network = NetworkManager.Singleton;
        bool connected = network != null && network.IsListening && network.IsClient && match != null && match.IsSpawned;
        var hero = connected && network.LocalClient?.PlayerObject != null
            ? network.LocalClient.PlayerObject.GetComponent<PlayerHero>() : null;
        bool inMatch = connected && !match.IsLobby && (hero == null || !hero.IsJoining);
        int mode = inMatch ? match.gameMode.Value : -1;
        int round = inMatch ? match.roundPhase.Value : -1;
        bool over = inMatch && match.IsOver;
        // Bod D uz existuje, ale jeho odemykani zacina az po filmove scence.
        bool attackFilm = inMatch && !over && match.IsAttackMode && match.capturePauseUntil.Value > 0 &&
            match.capturePresentation.Value.kind != CapturePresentationState.NextPoint;
        int checkpointCount = inMatch && match.IsPushMode ? match.pushCheckpoints0.Value + match.pushCheckpoints1.Value : 0;
        bool sameMatch = match == previousMatch && mode == previousMode && previousInMatch;
        bool starting = !sameMatch || previousOver;
        string eventCue = null;
        string stateCue = null;

        if (PotgUI.IsShowing)
            stateCue = "potg";
        else if (PotgIntro.Active || GameIntroUI.HoldsMusic || network != null && network.IsListening && !network.IsClient)
            stateCue = null;
        else if (!inMatch)
        {
            if (connected && Has("lobby")) stateCue = "lobby";
            else if (Has("menu")) stateCue = "menu";
        }
        else
        {
            string prefix = match.IsAttackMode ? "attack" : match.IsPushMode ? "push" : "deathmatch";
            if (over)
                stateCue = match.PotgPending ? null : prefix + ".results";
            else if (match.IsDeathmatchMode)
            {
                int highScore = Mathf.Max(match.team0Score.Value, match.team1Score.Value);
                int target = match.scoreToWinSynced.Value;
                if (highScore > 0 && target - highScore <= Mathf.Clamp(Mathf.CeilToInt(target / 4f), 1, 3))
                    stateCue = "deathmatch.near_end";
                if (starting && highScore == 0) eventCue = "deathmatch.start";
            }
            else
            {
                if (match.IsAttackMode && round == MatchManager.RoundIntermission)
                    stateCue = "attack.intermission";
                else if (match.IsPushMode && round == MatchManager.RoundIntermission)
                    stateCue = Has("push.intermission") ? "push.intermission" : "attack.intermission";
                else if (round == MatchManager.RoundSetup)
                    stateCue = match.IsAttackMode && match.round.Value > 1 && Has("attack.setup_next")
                        ? "attack.setup_next" : prefix + ".setup";
                else if (match.IsAttackMode)
                    stateCue = attackFilm ? null : AttackBed(match, round);
                else if (round == MatchManager.RoundOvertime && Has("push.overtime"))
                    stateCue = "push.overtime";
                else if (PushNearEnd(match))
                    stateCue = "push.near_end";

                if (sameMatch && !previousOver && previousRound == MatchManager.RoundSetup && round == MatchManager.RoundAttack)
                {
                    eventCue = match.IsAttackMode && match.round.Value > 1 ? "attack.start_next" : prefix + ".start";
#if UNITY_EDITOR
                    if (eventCue == "attack.start_next" && !Has(eventCue))
                        Debug.Log($"[Hudba] {soundtrack.label}: pro otevření útoku po výměně stran chybí platný úsek.");
#endif
                }
                if (sameMatch && match.IsPushMode && checkpointCount > previousCheckpointCount)
                    eventCue = "push.checkpoint";
            }
        }

        previousMatch = match;
        previousMode = mode;
        previousInMatch = inMatch;
        previousRound = round;
        previousOver = over;
        previousCheckpointCount = checkpointCount;

        if (bed != stateCue || inMatch && starting)
        {
            bed = stateCue;
            sting = null;
        }
        if (sting != null && (over || attackFilm || player.Finished)) sting = null;
        if (Has(eventCue) && !attackFilm)
        {
            sting = eventCue;
            playing = null;
        }

        string desired = sting ?? (Has(bed) ? bed : null);
        bool capturing = desired == CaptureCue;
        if (capturing) desired = null;
        bool changingCue = desired != playing;
        if (changingCue)
        {
            bool menuTransition = (playing == "menu" && desired == "lobby") ||
                (playing == "lobby" && desired == "menu");
            playing = desired;
            if (desired == null) player.Stop();
            else
            {
                var playback = cues[desired];
                usedClips.Add(playback.clip);
                if (!menuTransition || !player.TryContinue(playback.clip, playback.cue))
                {
                    bool afterFilm = desired == "attack.point" &&
                        match.capturePresentation.Value.kind == CapturePresentationState.NextPoint;
                    player.Start(playback.clip, playback.cue, allowLoop: !afterFilm);
                }
            }
        }
        float gain = inMatch ? MatchMusicGain : MenuMusicGain;
        float volume = desired == "potg" ? 1f : GameSettings.MusicVolume * gain;
        if (!GameSettings.MusicEnabled) volume = 0f;
        player.Tick(volume);
        UpdateCaptureMusic(inMatch && !over && match.IsAttackMode ? match : null, starting, capturing);
    }

    void UpdateCaptureMusic(MatchManager match, bool starting, bool capturing)
    {
        var point = match != null ? (match, match.round.Value, match.pointIndex.Value) : default;
        if (starting || point != capturePoint)
        {
            capturePoint = point;
            captureOwnsPoint = false;
            capturePosition = null;
        }

        if (capturing)
        {
            var playback = cues[CaptureCue];
            float progress = Mathf.Clamp01(match.progress.Value);
            if (!capturePlaying || !captureOwnsPoint)
            {
                bool sameRange = captureTrack.cue != null && captureTrack.clip == playback.clip &&
                    captureTrack.cue.start == playback.cue.start && captureTrack.cue.end == playback.cue.end;
                capturePlayer.Start(playback.clip, playback.cue, position: sameRange ? capturePosition : null);
                usedClips.Add(playback.clip);
                captureTrack = playback;
                capturePlaying = captureOwnsPoint = true;
                captureMusicProgress = progress;
                captureFade = 0f;
            }
            else
                captureMusicProgress = Mathf.Lerp(captureMusicProgress, progress, 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime));

            if (capturePlayer.HasBegun)
                captureFade = Mathf.MoveTowards(captureFade, 1f, Time.unscaledDeltaTime / CaptureFadeInSeconds);
        }
        else if (capturePlaying)
        {
            captureFade = Mathf.MoveTowards(captureFade, 0f, Time.unscaledDeltaTime / CaptureFadeOutSeconds);
            if (captureFade <= 0f || capturePlayer.Finished)
            {
                if (captureOwnsPoint) capturePosition = capturePlayer.PositionSeconds;
                capturePlayer.Stop();
                capturePlaying = false;
            }
        }

        if (!capturePlaying) return;
        float intensity = Mathf.Pow(captureMusicProgress, CaptureCurvePower);
        float volume = GameSettings.MusicEnabled ? GameSettings.MusicVolume * MatchMusicGain * captureFade : 0f;
        float cutoff = CaptureMinCutoff * Mathf.Pow(MusicCuePlayer.LowPassBypass / CaptureMinCutoff, intensity);
        capturePlayer.Tick(volume * Mathf.Lerp(CaptureMinGain, 1f, intensity), cutoff);
    }

    void ResetCapture()
    {
        capturePlayer.Stop();
        capturePoint = default;
        captureTrack = default;
        capturePosition = null;
        capturePlaying = captureOwnsPoint = false;
    }

    static string AttackBed(MatchManager match, int round)
    {
        if (round != MatchManager.RoundAttack && round != MatchManager.RoundOvertime) return null;
        var presentation = match.capturePresentation.Value;
        double clock = match.CaptureClock;
        if (match.lockSecondsLeft.Value > 0 ||
            presentation.Active(clock) && (presentation.kind == CapturePresentationState.NextPoint ||
                presentation.kind == CapturePresentationState.Taken && presentation.next >= 0))
            return "attack.point";
        if (round == MatchManager.RoundOvertime) return "attack.overtime";
        if (match.pointState.Value is MatchManager.StateTeam0 or MatchManager.StateTeam1) return CaptureCue;
        return null;
    }

    // Od jake casti cesty Yarisu do cile kola hraje "vozik blizko cile" (cte i hudebni editor).
    const float PushNearEndFraction = .85f;

    static bool PushNearEnd(MatchManager match)
    {
        var route = PushRoute.Active;
        return route != null && route.Length > 0f &&
            (match.PushProgress(route, 0) >= PushNearEndFraction || match.PushProgress(route, 1) >= PushNearEndFraction);
    }

    void OnDestroy()
    {
        player?.Stop();
        capturePlayer?.Stop();
        if (instance == this) instance = null;
    }
}

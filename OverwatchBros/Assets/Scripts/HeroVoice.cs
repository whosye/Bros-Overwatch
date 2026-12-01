using System.Collections.Generic;
using UnityEngine;

public enum VoiceKind
{
    Spawn,     // vyber hrdiny / oziveni
    Kill,      // zabil protihrace
    Death,     // zemrel
    Hurt,      // dostal poskozeni
    Idle,      // nahodna hlaska pri chozeni
    Ability,   // pouzil schopnost (kazda schopnost ma vlastni hlasky)
    Snare,     // nekdo ho znehybnil nebo zpomalil (past apod.)
    Attack,    // strili po nepriteli a trefuje ho (obcas, ne pri kazde rane)
    Heal,      // vylecil spoluhrace zbrani (obcas)
    Headshot,  // trefil nepritele zbrani do hlavy (obcas)
    Miss,      // schopnost minula (David: uspavaci sipka nikoho netrefila)
    Scope,     // priblizil zamerovacem (obcas)
    Healed     // nekdo ho vylecil (obcas)
}

// Hlasove hlasky hrdiny. Nahravky se berou z HeroDefinition (spawn / kill / death / hurt / idle) a z AbilityDefinition
// (voiceLines, pro kazdou schopnost zvlast). Kdyz je v seznamu vic nahravek, vybere se nahodne jedna.
// Prazdny seznam = nic se neprehraje. Spousti je PlayerHero.Say, ktery hlasku rozesle vsem hracum.
public class HeroVoice : MonoBehaviour
{
    public float volume = 1f;

    AudioSource source;
    int playingPriority = -1;
    bool playingUlt;
    bool playingRide;   // hraje hudba jizdy z toboganu - prerusi ji jen ultimatka

    // Vsichni hrdinove na tomto klientovi - aby nemluvilo prilis mnoho postav naraz.
    static readonly List<HeroVoice> all = new List<HeroVoice>();
    static AudioListener listener;

    void OnEnable() => all.Add(this);

    void OnDisable()
    {
        all.Remove(this);
        if (all.Count == 0 && duck < 1f)
        {
            duck = 1f;
            GameSettings.Duck = 1f;
            GameSettings.ApplyVolume();
        }
    }

    // ---------------- ztlumeni pri ultimatce (ducking) ----------------
    // Dokud nekdo rika hlasku k ultimatce, vsechny ostatni zvuky se plynule ztlumi (celkova hlasitost dolu)
    // a hlas ultimatky se o tolik zesili zpet (VoiceGain) - zni stejne nahlas, jen vsechno kolem utichne.
    // Lehci ztlumeni: mluvi vlastni postava hrace (jen u nej - at ji dobre slysi; ostatnim se nic nemeni).
    const float DuckLevel = 0.45f;      // ultimatka (kohokoli), ~ -7 dB
    const float OwnDuckLevel = 0.72f;   // vlastni postava, ~ -3 dB
    static float duck = 1f;
    static int duckFrame = -1;
    VoiceGain gain;
    AudioEchoFilter echo;
    VoiceSpatialProfile spatialProfile;
    bool playingOwn;   // hraje hlas postavy, za kterou tento hrac hraje (v zaznamu: postava, z jejiz pohledu se prehrava)

    float normalPitchFrom = -1f;   // zrychlena ultimatka: od tohoto mista v nahravce zase normalni rychlost

    void Update()
    {
        using var perfScope = PerfMarkers.PlayerVoice.Auto();
        if (normalPitchFrom >= 0f && source != null)
        {
            if (!source.isPlaying || source.clip == null) normalPitchFrom = -1f;
            else if (source.time >= normalPitchFrom) { source.pitch = 1f; normalPitchFrom = -1f; }
        }
        if (duckFrame == Time.frameCount) return;   // (jednou za snimek pro vsechny hlasy)
        duckFrame = Time.frameCount;

        bool ultSpeaking = false, ownSpeaking = false;
        foreach (var voice in all)
        {
            if (!voice.IsSpeaking) continue;
            ultSpeaking |= voice.playingUlt;
            ownSpeaking |= voice.playingOwn && !voice.playingRide;
        }

        float target = ultSpeaking ? DuckLevel : ownSpeaking ? OwnDuckLevel : 1f;
        float next = Mathf.MoveTowards(duck, target, Time.unscaledDeltaTime * (target < duck ? 4f : 1.5f));
        if (next != duck)
        {
            duck = next;
            GameSettings.Duck = duck;
            GameSettings.ApplyVolume();
        }

        foreach (var voice in all)
            if (voice.gain != null)
                voice.gain.gain = (voice.playingUlt || voice.playingOwn) && !voice.playingRide && voice.IsSpeaking ? 1f / duck : 1f;
    }

    bool IsSpeaking => source != null && source.isPlaying;

    // Zacatek "play of the game": vsechny hlasky ze hry (i ultimatky a hudba z toboganu) hned utichnou.
    public static void SilenceAll()
    {
        foreach (var voice in all)
        {
            if (voice.source != null) voice.source.Stop();
            voice.playingUlt = false;
            voice.playingRide = false;
            voice.playingOwn = false;
        }
    }

    // Kolik jinych hrdinu prave mluvi tak, ze je tento hrac slysi (ultimatky pres celou mapu, ostatni do dosahu hlasu).
    int OthersAudible()
    {
        if (listener == null)
            listener = FindAnyObjectByType<AudioListener>();
        Vector3 ear = listener != null ? listener.transform.position : transform.position;

        int count = 0;
        foreach (var other in all)
        {
            if (other == this || !other.IsSpeaking) continue;
            bool global = other.source.spatialBlend < 0.5f;
            if (global || Vector3.Distance(other.source.transform.position, ear) <= other.source.maxDistance)
                count++;
        }
        return count;
    }

    // Dulezitejsi hlaska prerusi mene dulezitou; opacne se mene dulezita preskoci.
    // Nejvyssi priorita konkretni nahravky (Honza: nekdo sklapl jeho past) - neprerusi ji smrt ani zabiti,
    // jen zacatek ultimatky (ta se nesmi ztratit).
    public const int TopLinePriority = 7;

    static int Priority(VoiceKind kind)
    {
        switch (kind)
        {
            case VoiceKind.Death: return 6;
            case VoiceKind.Kill: return 5;
            case VoiceKind.Ability: return 4;
            case VoiceKind.Miss: return 4;   // (prerusi hlasku k vystrelu sipky)
            case VoiceKind.Snare: return 3;
            case VoiceKind.Headshot: return 3;
            case VoiceKind.Spawn: return 2;
            case VoiceKind.Attack: return 2;
            case VoiceKind.Heal: return 2;
            case VoiceKind.Healed: return 2;
            case VoiceKind.Scope: return 1;
            case VoiceKind.Hurt: return 1;
            default: return 0;
        }
    }

    // Hlasky hrdiny nacist dopredu na pozadi (pri vyberu hrdiny, PlayerHero) - prvni hlaska pak neceka na nacteni.
    // Jen klipy s "Load In Background" (AudioBackgroundLoad): u ostatnich by se nacitalo na hlavnim vlakne.
    static readonly HashSet<HeroDefinition> preloaded = new HashSet<HeroDefinition>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetPreloaded() => preloaded.Clear();

    public static void Preload(HeroDefinition hero)
    {
        if (hero == null || !preloaded.Add(hero)) return;
        foreach (VoiceKind kind in System.Enum.GetValues(typeof(VoiceKind)))
            for (int slot = 0; slot < (kind == VoiceKind.Ability ? 5 : 1); slot++)
            {
                var lines = Lines(hero, kind, slot);
                if (lines == null) continue;
                foreach (var clip in lines)
                    if (clip != null && clip.loadInBackground && clip.loadState == AudioDataLoadState.Unloaded)
                        clip.LoadAudioData();
            }
    }

    // slot: 0 = schopnost na Q, 1 = Shift, 2 = blok, 3 = treti schopnost (E), 4 = ctvrta schopnost (prave tlacitko)
    public static AudioClip[] Lines(HeroDefinition hero, VoiceKind kind, int slot)
    {
        if (hero == null) return null;

        switch (kind)
        {
            case VoiceKind.Spawn: return hero.spawnLines;
            case VoiceKind.Kill: return hero.killLines;
            case VoiceKind.Death: return hero.deathLines;
            case VoiceKind.Hurt: return hero.hurtLines;
            case VoiceKind.Idle: return hero.idleLines;
            case VoiceKind.Snare: return hero.snareLines;
            case VoiceKind.Attack: return hero.attackLines;
            case VoiceKind.Heal: return hero.healLines;
            case VoiceKind.Headshot: return hero.headshotLines;
            case VoiceKind.Miss: return hero.missLines;
            case VoiceKind.Scope: return hero.scopeLines;
            case VoiceKind.Healed: return hero.healedLines;
            case VoiceKind.Ability:
                var ability = AbilityInSlot(hero, slot);
                return ability != null ? ability.voiceLines : null;
        }

        return null;
    }

    public static bool HasLines(HeroDefinition hero, VoiceKind kind, int slot)
    {
        var lines = Lines(hero, kind, slot);
        return lines != null && lines.Length > 0;
    }

    public static AbilityDefinition AbilityInSlot(HeroDefinition hero, int slot)
    {
        switch (slot)
        {
            case 0: return hero.ability;
            case 1: return hero.secondaryAbility;
            case 2: return hero.blockAbility;
            case 3: return hero.altAbility;
            case 4: return hero.rmbAbility;
        }

        return null;
    }

    public static int SlotOf(HeroDefinition hero, AbilityDefinition ability)
    {
        if (hero == null || ability == null) return -1;

        for (int slot = 0; slot < 5; slot++)
            if (AbilityInSlot(hero, slot) == ability) return slot;

        return -1;
    }

    // Pocet beznych hlasek (bez fazi step_N), mezi kterymi se nahodne vybira.
    public static int NormalLineCount(HeroDefinition hero, VoiceKind kind, int slot)
    {
        var lines = Lines(hero, kind, slot);
        return lines == null ? 0 : System.Array.FindAll(lines, c => c != null && !c.name.ToLowerInvariant().StartsWith("step_")).Length;
    }

    // Nahravky pojmenovane step_1, step_2, ... jsou faze schopnosti (napr. Ayranuv skok: vzlet / dopad).
    // pick < 0 = konkretni faze; jinak nahodny vyber z ostatnich nahravek (kdyz zadne nejsou, hraje faze 1).
    static AudioClip Pick(AudioClip[] lines, int pick)
    {
        if (pick < 0)
            return System.Array.Find(lines, c => c != null && c.name.ToLowerInvariant() == "step_" + (-pick));

        var normal = System.Array.FindAll(lines, c => c != null && !c.name.ToLowerInvariant().StartsWith("step_"));
        if (normal.Length > 0)
            return normal[pick % normal.Length];

        return System.Array.Find(lines, c => c != null && c.name.ToLowerInvariant() == "step_1") ?? lines[pick % lines.Length];
    }

    // 'pick' je nahodne cislo od serveru, aby vsichni hraci slyseli stejnou nahravku.
    public void Play(HeroDefinition hero, VoiceKind kind, int slot, int pick)
    {
        if (PotgUI.IsShowing) return;   // behem POTG mluvi jen zaznam
        ReplayLog.Voice(this, kind, slot, pick);
        var lines = Lines(hero, kind, slot);
        if (lines == null || lines.Length == 0) return;

        var clip = Pick(lines, pick);
        if (clip == null) return;

        int priority = Priority(kind);
        bool busy = source != null && source.isPlaying;
        bool ult = kind == VoiceKind.Ability && slot == 0;
        bool ultOverTop = ult && playingPriority == TopLinePriority;
        if (busy && !ultOverTop && (priority < playingPriority || (priority == playingPriority && priority < 4))) return;
        // Hlasku k ultimatce neprerusi jina schopnost ani zabiti; jen dalsi faze ultimatky nebo smrt.
        if (busy && playingUlt && !ult && kind != VoiceKind.Death) return;
        // Hudbu jizdy z toboganu prebije jen ultimatka.
        if (busy && playingRide && !ult) return;

        // Mene dulezite hlasky cekaji, kdyz nekdo mluvi. Odpoved na zasah ale musi
        // smet zaznit pres bolest obeti: Combat ji spousti az po TakeDamage.
        // Jinak bolest odpoved zahodi, i kdyz uz utocnik dostal dlouhy cooldown.
        // Odpovedi, schopnosti a zabiti hraji nejvys dve naraz. Ultimatka a smrt vzdy.
        if (!ult && kind != VoiceKind.Death)
        {
            int others = OthersAudible();
            int limit = kind == VoiceKind.Attack || priority >= 4 ? 2 : 1;
            if (others >= limit) return;
        }

        EnsureSource();
        source.Stop();
        source.clip = clip;
        source.pitch = 1f;
        normalPitchFrom = -1f;
        source.volume = volume * GameSettings.VoiceVolume;
        // Own voice stays centered; remote ultimates keep global audibility and a world direction.
        spatialProfile.Configure(ProceduralSfx.IsLocalPlayer(this),ult);
        SetEcho(ult && hero.ultVoiceEcho);
        StartAt(ult ? hero : null, clip, 0f);
        source.Play();
        playingPriority = priority;
        playingUlt = ult;
        playingRide = false;
        playingOwn = ProceduralSfx.IsLocalPlayer(this);
    }

    // Konkretni nahravka (veta z rozhovoru hrdinu): prerusi jen mene dulezitou hlasku, ultimatku nikdy.
    public void PlayLine(AudioClip clip, int priority)
    {
        if (clip == null || PotgUI.IsShowing) return;
        bool busy = source != null && source.isPlaying;
        if (busy && (playingUlt || priority < playingPriority)) return;
        EnsureSource();
        source.Stop();
        source.clip = clip;
        source.pitch = 1f;
        normalPitchFrom = -1f;
        source.volume = volume * GameSettings.VoiceVolume;
        spatialProfile.Configure(ProceduralSfx.IsLocalPlayer(this),false);
        SetEcho(false);
        source.Play();
        playingPriority = priority;
        playingUlt = false;
        playingRide = false;
        playingOwn = ProceduralSfx.IsLocalPlayer(this);
    }

    // Prehrani v zaznamu (POTG, killcam): hlaska presne jak zaznela, bez pravidel proti zvukovemu chaosu.
    // 'offset' = kolik sekund uz hlaska hrala pred zacatkem klipu. Hlas hrace, z jehoz pohledu se prehrava, je vystredeny.
    public void PlayReplay(HeroDefinition hero, VoiceKind kind, int slot, int pick, float offset, bool pov)
    {
        var lines = Lines(hero, kind, slot);
        if (lines == null || lines.Length == 0) return;
        var clip = Pick(lines, pick);
        bool ult = kind == VoiceKind.Ability && slot == 0;
        if (clip == null || offset >= (ult ? hero.UltVoiceDuration(clip) : clip.length) - 0.05f) return;

        EnsureSource();
        source.Stop();
        source.clip = clip;
        source.pitch = 1f;
        normalPitchFrom = -1f;
        source.volume = volume * GameSettings.VoiceVolume;
        spatialProfile.Configure(pov,ult);
        SetEcho(ult && hero.ultVoiceEcho);
        StartAt(ult ? hero : null, clip, offset);
        source.Play();
        playingPriority = Priority(kind);
        playingUlt = ult;
        playingRide = false;
        playingOwn = pov;
    }

    // Hudba jizdy z toboganu (stejny "hlas" hrace - mezitim nemluvi, jen ultimatka ji prerusi).
    public void PlayRide(AudioClip clip)
    {
        if (clip == null || PotgUI.IsShowing) return;
        if (source != null && source.isPlaying && playingUlt) return;
        EnsureSource();
        source.Stop();
        source.clip = clip;
        source.pitch = 1f;
        normalPitchFrom = -1f;
        source.volume = 1f;
        spatialProfile.Configure(ProceduralSfx.IsLocalPlayer(this),false,true);
        SetEcho(false);
        source.Play();
        playingPriority = 99;
        playingUlt = false;
        playingRide = true;
        playingOwn = false;   // (hudba, ne rec)
    }

    public void StopRide()
    {
        if (playingRide && source != null && source.isPlaying)
            source.Stop();
        playingRide = false;
    }

    // Ozvena hlasky k ultimatce (zni "vic epicky"); ostatni hlasky bez ni.
    void SetEcho(bool on)
    {
        if (echo != null) echo.enabled = on;
    }

    // Nastavi misto a rychlost prehravani: ultimatka muze byt zkracena/zrychlena (HeroDefinition), ostatni normalne.
    void StartAt(HeroDefinition ultHero, AudioClip clip, float seconds)
    {
        normalPitchFrom = -1f;
        if (ultHero == null)
        {
            source.pitch = 1f;
            source.time = Mathf.Min(seconds, Mathf.Max(0f, clip.length - 0.05f));
            return;
        }
        ultHero.UltVoiceAt(clip, seconds, out float clipTime, out float pitch);
        source.pitch = pitch;
        source.time = Mathf.Min(clipTime, Mathf.Max(0f, clip.length - 0.05f));
        if (pitch != 1f) normalPitchFrom = ultHero.UltVoiceNormalFrom(clip);
    }

    void EnsureSource()
    {
        if (source == null)
        {
            var go = new GameObject("Voice");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 1.6f, 0f);

            source = go.AddComponent<AudioSource>();
            source.panStereo = 0f;
            source.dopplerLevel = 0f;
            source.spatialBlend = 1f;
            source.playOnAwake = false;
            spatialProfile = go.AddComponent<VoiceSpatialProfile>();
            gain = go.AddComponent<VoiceGain>();   // (ultimatka nad ztlumenym zbytkem)
            echo = go.AddComponent<AudioEchoFilter>();
            echo.delay = 230f;
            echo.decayRatio = 0.35f;
            echo.wetMix = 0.35f;
            echo.dryMix = 1f;
            echo.enabled = false;
        }
    }
}

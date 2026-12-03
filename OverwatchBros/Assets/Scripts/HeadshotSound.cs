using UnityEngine;

// Zvuk zasahu do hlavy (Resources/Audio/headshot): slysi ho jen trefeny hrac a ten, kdo ho trefil. Pousti ho
// PlayerHero na pokyn serveru (Combat.DamagePlayer -> ServerPlayHeadshotSound, poslane jen vlastnikovi postavy).
// Ostatni hraci ani boti ho neslysi a nejde do zaznamu (POTG / killcam). Vic zasahu rychle za sebou se neprekryva:
// dalsi zazni az po dohrani predchoziho.
public static class HeadshotSound
{
    const string ClipPath = "Audio/headshot";
    const float Volume = 1f;

    static AudioClip clip;
    static bool loaded;
    static AudioSource source;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset()
    {
        clip = null;
        loaded = false;
        source = null;
    }

    // Nacist predem (vlastni hrac po spawnu), at prvni zasah nezdrzi.
    public static void Preload()
    {
        if (loaded) return;
        loaded = true;
        clip = Resources.Load<AudioClip>(ClipPath);
        if (clip != null && clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
    }

    public static void Play()
    {
        Preload();
        if (clip == null) { Debug.LogWarning("[Headshot] Chybi zvuk Resources/" + ClipPath); return; }
        if (GameAudioLock.Locked) return;
        if (source == null)
        {
            var go = new GameObject("SFX_Headshot");
            Object.DontDestroyOnLoad(go);
            source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.priority = 16;
        }
        if (source.isPlaying) { Debug.Log("[Headshot] Zvuk preskocen (jeste hraje predchozi)"); return; }
        source.clip = clip;
        source.volume = Volume * GameSettings.EffectsVolume;
        source.Play();
        Debug.Log($"[Headshot] Zvuk ({clip.loadState}, hlasitost {source.volume:0.00})");
    }
}

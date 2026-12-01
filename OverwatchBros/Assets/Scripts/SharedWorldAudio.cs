using System;
using Unity.Netcode;
using UnityEngine;

// Each client reads the same timeline; spatial volume and filtering remain local.
// Rozjeti se spolecnym casem se meri hodinami zvuku (dspTime od naplanovaneho startu), NE pres source.timeSamples:
// hudba jeskyne, prstenu i galerie se streamuje z disku a posun streamu chvili trva - oprava o 0,16 s ji tak znovu
// opozdila a hudba preskakovala kazde 2 s. Hodiny zvuku a spolecny cas se rozchazeji jen velmi pomalu (opravi se
// jednim novym naplanovanim, vetsinou nikdy).
sealed class SharedWorldAudio
{
    const double Lead = 0.15;
    const double StreamLead = 0.4;   // stream se musi pred startem nacist z disku
    const double CheckInterval = 2.0;
    const double MaxDrift = 0.35;
    AudioClip activeClip;
    NetworkManager activeNetwork;
    double scheduledAt, scheduledServer, nextCheck;

    public static double TimeNow => ReadTime(out _);

    static double ReadTime(out NetworkManager clock)
    {
        var network = NetworkManager.Singleton;
        clock = network != null && network.IsListening && network.IsConnectedClient && !network.ShutdownInProgress
            ? network : null;
        return clock != null ? clock.ServerTime.Time : Time.unscaledTimeAsDouble;
    }

    public static double Phase(double time, double length)
    {
        if (length <= 0) return 0;
        double phase = time % length;
        return phase < 0 ? phase + length : phase;
    }

    public void Update(AudioSource source, bool wanted, AudioSource paired = null)
    {
        if (source == null) return;
        var clip = source.clip;
        if (!wanted || clip == null)
        {
            if (activeClip != null) Stop(source, paired);
            return;
        }
        if (clip.loadState == AudioDataLoadState.Unloaded) clip.LoadAudioData();
        if (clip.loadState != AudioDataLoadState.Loaded || clip.samples <= 0 || clip.frequency <= 0) return;

        double now = AudioSettings.dspTime;
        double serverTime = ReadTime(out var network);
        bool afterStart = now >= scheduledAt + 0.5;   // (stream muze chvili po startu jeste nacitat)
        bool restart = activeClip != clip || activeNetwork != network ||
            (afterStart && (!source.isPlaying || (paired != null && !paired.isPlaying)));
        if (!restart && network != null && now >= nextCheck)
        {
            nextCheck = now + CheckInterval;
            // kolik zvuk od startu odehral (hodiny zvuku) proti tomu, kolik mezitim ubehlo spolecneho casu
            double drift = (now - scheduledAt) - (serverTime - scheduledServer);
            restart = Math.Abs(drift) > MaxDrift;
        }
        if (!restart) return;

        source.Stop();
        if (paired != null) paired.Stop();
        double lead = clip.loadType == AudioClipLoadType.Streaming ? StreamLead : Lead;
        activeClip = clip;
        activeNetwork = network;
        scheduledAt = now + lead;
        scheduledServer = serverTime + lead;
        nextCheck = scheduledAt + CheckInterval;
        int sample = SampleAt(clip, scheduledServer);
        source.timeSamples = sample;
        if (paired != null) paired.timeSamples = sample;
        source.PlayScheduled(scheduledAt);
        if (paired != null) paired.PlayScheduled(scheduledAt);
    }

    static int SampleAt(AudioClip clip, double time) =>
        (int)Phase(time * clip.frequency, clip.samples);

    public void Stop(AudioSource source, AudioSource paired = null)
    {
        if (source != null) source.Stop();
        if (paired != null) paired.Stop();
        activeClip = null;
        activeNetwork = null;
    }
}

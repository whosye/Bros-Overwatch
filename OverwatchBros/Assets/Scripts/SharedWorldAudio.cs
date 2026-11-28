using System;
using Unity.Netcode;
using UnityEngine;

// Each client reads the same timeline; spatial volume and filtering remain local.
sealed class SharedWorldAudio
{
    const double Lead = 0.15;
    const double CheckInterval = 2.0;
    const double MaxDrift = 0.16;
    AudioClip activeClip;
    NetworkManager activeNetwork;
    double scheduledAt, nextCheck;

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
        bool afterStart = now >= scheduledAt + Lead;
        if (activeClip != clip || activeNetwork != network ||
            (afterStart && (!source.isPlaying || (paired != null && !paired.isPlaying))))
        {
            source.Stop();
            if (paired != null) paired.Stop();
            activeClip = clip;
            activeNetwork = network;
            scheduledAt = now + Lead;
            nextCheck = scheduledAt + CheckInterval;
            int sample = SampleAt(clip, serverTime + Lead);
            source.timeSamples = sample;
            if (paired != null) paired.timeSamples = sample;
            source.PlayScheduled(scheduledAt);
            if (paired != null) paired.PlayScheduled(scheduledAt);
            return;
        }
        if (network == null || now < nextCheck) return;
        nextCheck = now + CheckInterval;
        int expected = SampleAt(clip, serverTime);
        if (Drift(source, expected, clip) <= MaxDrift &&
            (paired == null || Drift(paired, expected, clip) <= MaxDrift)) return;
        source.timeSamples = expected;
        if (paired != null) paired.timeSamples = expected;
    }

    static int SampleAt(AudioClip clip, double time) =>
        (int)Phase(time * clip.frequency, clip.samples);

    static double Drift(AudioSource source, int expected, AudioClip clip)
    {
        int distance = Math.Abs(source.timeSamples - expected);
        return (double)Math.Min(distance, clip.samples - distance) / clip.frequency;
    }

    public void Stop(AudioSource source, AudioSource paired = null)
    {
        if (source != null) source.Stop();
        if (paired != null) paired.Stop();
        activeClip = null;
        activeNetwork = null;
    }
}

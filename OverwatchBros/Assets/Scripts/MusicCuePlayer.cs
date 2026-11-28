using UnityEngine;

// Schedule the source range on Unity's audio clock. Two voices meet at loop boundaries.
sealed class MusicCuePlayer
{
    sealed class Voice
    {
        public readonly AudioSource source;
        public readonly AudioLowPassFilter lowpass;
        public readonly AudioEchoFilter echo;
        public double start, end, offset;

        public Voice(Transform parent, string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(parent, false);
            source = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.priority = 32;
            source.spatialBlend = 0f;
            lowpass = child.AddComponent<AudioLowPassFilter>();
            lowpass.enabled = false;
            echo = child.AddComponent<AudioEchoFilter>();
            echo.dryMix = 1f;
            echo.enabled = false;
        }
    }

    readonly Voice[] voices;
    MusicCueLibrary.Cue cue;
    MusicCueLibrary.Effect filter, delay;
    AudioClip clip;
    int startSample, endSample, nextVoice;
    double length, nextStart, firstStart;
    double? pendingPosition;
    float fadeIn, fadeOut;
    bool scheduled, loop;

    public MusicCuePlayer(Transform parent)
    {
        voices = new[] { new Voice(parent, "Music Cue A"), new Voice(parent, "Music Cue B") };
    }

    public bool Finished => cue == null || scheduled && !loop && AudioSettings.dspTime >= nextStart;
    public bool HasBegun => scheduled && AudioSettings.dspTime >= firstStart;
    public static float LowPassBypass => Mathf.Min(22000f, AudioSettings.outputSampleRate / 2f);

    public double? PositionSeconds
    {
        get
        {
            if (!scheduled) return pendingPosition;
            double now = AudioSettings.dspTime;
            foreach (var voice in voices)
                if (voice.start <= now && now < voice.end)
                    return (double)startSample / clip.frequency + voice.offset + now - voice.start;
            if (now < firstStart)
                return (double)startSample / clip.frequency + voices[0].offset;
            return loop ? (double)startSample / clip.frequency : null;
        }
    }

    public void Start(AudioClip nextClip, MusicCueLibrary.Cue nextCue, bool allowLoop = true, double? position = null)
    {
        Stop();
        if (nextClip == null || nextCue == null) return;
        clip = nextClip;
        SetCue(nextCue);
        loop = allowLoop && nextCue.loop;
        pendingPosition = position;
        if (clip.loadState == AudioDataLoadState.Unloaded && !clip.LoadAudioData()) Fail();
    }

    public bool TryContinue(AudioClip nextClip, MusicCueLibrary.Cue nextCue)
    {
        if (nextClip == null || nextCue == null || Finished) return false;
        if (nextClip != clip || cue.start != nextCue.start || cue.end != nextCue.end || loop != nextCue.loop)
        {
            double now = AudioSettings.dspTime;
            foreach (var voice in voices)
            {
                if (now < voice.start || now >= voice.end || !voice.source.isPlaying) continue;
                double position = (double)voice.source.timeSamples / clip.frequency;
                Start(nextClip, nextCue, position: position);
                return true;
            }
            return false;
        }
        SetCue(nextCue);
        if (scheduled)
        {
            SetFades();
            foreach (var voice in voices) ConfigureEffects(voice);
        }
        return true;
    }

    void SetCue(MusicCueLibrary.Cue nextCue)
    {
        cue = nextCue;
        filter = delay = null;
        if (cue.effects != null)
            foreach (var effect in cue.effects)
            {
                if (effect == null) continue;
                if (effect.kind == "lowpass") filter = effect;
                if (effect.kind == "echo") delay = effect;
            }
    }

    public void Tick(float volume, float cutoffLimit = float.PositiveInfinity)
    {
        if (cue == null) return;
        if (clip.loadState == AudioDataLoadState.Failed) { Fail(); return; }
        if (clip.loadState != AudioDataLoadState.Loaded) return;

        double now = AudioSettings.dspTime;
        if (!scheduled)
        {
            if (clip.samples < 2 || clip.frequency <= 0) { Fail(); return; }
            startSample = Mathf.Clamp(Mathf.RoundToInt(cue.start * clip.frequency), 0, clip.samples - 1);
            endSample = Mathf.Clamp(Mathf.RoundToInt(cue.end * clip.frequency), startSample + 1, clip.samples);
            length = (double)(endSample - startSample) / clip.frequency;
            SetFades();
            firstStart = nextStart = now + .06;
            int firstSample = startSample;
            if (pendingPosition.HasValue)
            {
                int position = Mathf.RoundToInt((float)(pendingPosition.Value * clip.frequency));
                if (position >= startSample && position < endSample)
                    firstSample = position;
            }
            pendingPosition = null;
            Schedule(nextStart, volume, firstSample, cutoffLimit);
            scheduled = true;
        }
        if (loop && nextStart < now + .08 && voices[nextVoice].end <= now)
            Schedule(System.Math.Max(nextStart, now + .008), volume, startSample, cutoffLimit);

        foreach (var voice in voices)
            if (voice.end > now) Apply(voice, (float)(voice.offset + System.Math.Max(0, now - voice.start)), volume, cutoffLimit);
    }

    void SetFades()
    {
        fadeIn = Mathf.Clamp(cue.fadeIn, 0f, (float)length);
        fadeOut = Mathf.Clamp(cue.fadeOut, 0f, (float)length - fadeIn);
    }

    void Fail()
    {
        Debug.LogWarning($"[Hudba] Nepodařilo se načíst {clip.name} pro úsek {cue.id}.");
        Stop();
    }

    void Schedule(double at, float volume, int firstSample, float cutoffLimit)
    {
        var voice = voices[nextVoice];
        voice.source.Stop();
        voice.source.clip = clip;
        voice.source.timeSamples = firstSample;
        voice.start = at;
        voice.offset = (double)(firstSample - startSample) / clip.frequency;
        nextStart = voice.end = at + (double)(endSample - firstSample) / clip.frequency;
        voice.echo.enabled = false;
        ConfigureEffects(voice);
        Apply(voice, (float)voice.offset, volume, cutoffLimit);
        voice.source.PlayScheduled(at);
        voice.source.SetScheduledEndTime(voice.end);
        nextVoice = 1 - nextVoice;
    }

    void ConfigureEffects(Voice voice)
    {
        voice.lowpass.enabled = filter != null;
        voice.echo.enabled = delay != null;
        if (delay != null)
        {
            voice.echo.delay = Mathf.Clamp(delay.delay * 1000f, 20f, 1000f);
            voice.echo.decayRatio = Mathf.Clamp(delay.feedback, 0f, .7f);
            voice.echo.wetMix = 0f;
        }
    }

    void Apply(Voice voice, float elapsed, float volume, float cutoffLimit)
    {
        float attack = fadeIn > 0f ? Mathf.Clamp01(elapsed / fadeIn) : 1f;
        float release = fadeOut > 0f ? Mathf.Clamp01((float)(length - elapsed) / fadeOut) : 1f;
        voice.source.volume = Mathf.Min(attack, release) * volume;
        float bypass = LowPassBypass;
        bool useLowPass = filter != null || cutoffLimit < bypass;
        if (voice.lowpass.enabled != useLowPass) voice.lowpass.enabled = useLowPass;
        if (useLowPass)
        {
            float cutoff = bypass;
            if (filter != null)
            {
                float authored = Mathf.Clamp(filter.amount, 100f, Mathf.Min(16000f, bypass));
                cutoff = bypass * Mathf.Pow(authored / bypass, EffectStrength(filter, elapsed));
            }
            voice.lowpass.cutoffFrequency = Mathf.Min(cutoff, cutoffLimit);
        }
        if (delay != null) voice.echo.wetMix = Mathf.Clamp(delay.amount, 0f, .8f) * EffectStrength(delay, elapsed);
    }

    static float EffectStrength(MusicCueLibrary.Effect effect, float elapsed)
    {
        if (elapsed < effect.from || elapsed >= effect.to) return 0f;
        float attack = effect.fadeIn > 0f ? Mathf.Clamp01((elapsed - effect.from) / effect.fadeIn) : 1f;
        float release = effect.fadeOut > 0f ? Mathf.Clamp01((effect.to - elapsed) / effect.fadeOut) : 1f;
        return Mathf.Min(attack, release);
    }

    public void Stop()
    {
        foreach (var voice in voices)
        {
            voice.source.Stop();
            voice.source.clip = null;
            voice.lowpass.enabled = false;
            voice.echo.enabled = false;
            voice.end = 0;
        }
        cue = null;
        clip = null;
        pendingPosition = null;
        filter = delay = null;
        scheduled = false;
        nextVoice = 0;
    }
}

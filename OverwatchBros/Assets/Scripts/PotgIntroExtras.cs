using UnityEngine;

// Prevod casu scenky vcetne zpomaleni na spolecnou delku uvodu POTG.
public partial class PotgIntro
{
    const float SlowMin = 0.28f;                  // rychlost casu ve zpomaleni
    const float SlowLead = 0.06f;                 // nejpomaleji uz kousek pred vrcholem
    const float SlowHold = 0.15f;                 // jak dlouho (cas scenky) drzi nejpomaleji
    const float SlowIn = 0.04f, SlowOut = 0.1f;   // nabeh a dojezd
    const int ClockSamples = 512;

    readonly float[] sceneClock = new float[ClockSamples + 1];
    float sceneStart;
    float stepDt;          // krok casu scenky v tomto snimku (ve zpomaleni mensi)
    float climax = -1f;    // vrchol scenky (cas scenky), -1 = bez zpomaleni
    float slowAmount;      // 0..1 jak moc je zrovna zpomaleno
    bool slowHit, timeScaled;

    // Cas scenky (PotgUI podle nej casuje kartu a konec uvodu), -1 = scenka nebezi.
    public static float Clock => instance != null && instance.running ? instance.time : -1f;
    // 0..1 jak moc je scenka zrovna zpomalena (PotgUI ztlumi znelku).
    public static float SlowMo => instance != null && instance.running ? instance.slowAmount : 0f;
    // Delka choreografie v case scenky.
    public static float Length => instance != null && instance.running ? instance.sceneLength : 5f;

    float SlowRate(float t)
    {
        if (climax < 0f) return 1f;
        float start = climax - SlowLead, end = start + SlowHold;
        if (t < start - SlowIn || t > end + SlowOut) return 1f;
        float k = t < start ? Smooth(Mathf.Clamp01((t - (start - SlowIn)) / SlowIn))
            : t <= end ? 1f : 1f - Smooth(Mathf.Clamp01((t - end) / SlowOut));
        return Mathf.Lerp(1f, SlowMin, k);
    }

    void BuildSceneClock()
    {
        // Integruj realny cas potrebny pro kazdy usek choreografie a pak ho znormalizuj.
        float tick = sceneLength / ClockSamples;
        sceneClock[0] = 0f;
        for (int i = 1; i <= ClockSamples; i++)
            sceneClock[i] = sceneClock[i - 1] + tick / SlowRate(tick * (i - 0.5f));
        sceneStart = Time.unscaledTime;
    }

    void StepClock()
    {
        float elapsed = Time.unscaledTime - sceneStart;
        float target = Mathf.Clamp01(elapsed / PotgUI.IntroSeconds) * sceneClock[ClockSamples];
        int low = 0, high = ClockSamples;
        while (high - low > 1)
        {
            int mid = (low + high) / 2;
            if (sceneClock[mid] <= target) low = mid;
            else high = mid;
        }
        float fraction = Mathf.InverseLerp(sceneClock[low], sceneClock[high], target);
        float next = sceneLength * ((low + fraction) / ClockSamples);
        stepDt = next - time;
        time = next;
        float rate = SlowRate(next);
        slowAmount = (1f - rate) / (1f - SlowMin);
        if (rate < 0.999f)
        {
            Time.timeScale = rate;
            timeScaled = true;
        }
        else RestoreTimeScale();

        if (!slowHit && climax >= 0f && time >= climax - SlowLead - SlowIn)
        {
            slowHit = true;
            Fx.PlayGlobal(ProceduralSfx.PotgSlowHit, 0.75f);
        }
    }

    void RestoreTimeScale()
    {
        if (!timeScaled) return;
        timeScaled = false;
        Time.timeScale = 1f;
    }
}

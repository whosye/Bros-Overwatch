using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

// The existing prefab slot and asset GUID are shared with older serialized heroes.
public class SmokeCapsuleAbility : NetworkBehaviour
{
    public AbilityDefinition ability;
    const float ThrowDelay = 0.19f;
    readonly NetworkVariable<double> smokeAt = new NetworkVariable<double>(-1000);
    readonly Dictionary<Renderer, Material[]> originalMaterials = new Dictionary<Renderer, Material[]>();
    readonly Dictionary<Material, Material> smokeMaterials = new Dictionary<Material, Material>();
    FirstPersonController fpc;
    CharacterVisual visual;
    float nextUseTime;
    public float CooldownRemaining => Mathf.Max(0f, nextUseTime - Time.time);
    float SmokeAge => IsSpawned && ability != null && !fpc.IsDead
        ? (float)(NetworkManager.ServerTime.Time - smokeAt.Value) : -1f;

    public float Visibility
    {
        get
        {
            float age = SmokeAge;
            if (age < 0f || age >= ability.duration) return 1f;
            float reveal = Mathf.InverseLerp(ability.duration * 0.88f, ability.duration, age);
            return (Mathf.Pow(2f, 5f * reveal) - 1f) / 31f;
        }
    }

    public float FootstepVolume
    {
        get
        {
            float age = SmokeAge;
            return age < 0f ? 1f : Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, ability.duration, age));
        }
    }

    public void Configure(AbilityDefinition definition, CharacterVisual model)
    {
        ability = definition;
        visual = model;
    }

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
    }

    void Update()
    {
        if (!IsSpawned || ability == null) return;
        if (IsServer && fpc.IsDead && smokeAt.Value > 0) smokeAt.Value = -1000;
        if (!IsOwner || fpc.InputBlocked || Time.time < nextUseTime || !HeroInput.Locked(this)
            || !HeroInput.Pressed(this, HeroInput.Key.E)) return;
        nextUseTime = Time.time + ability.Cooldown;
        SmokeServerRpc();
        GetComponent<PlayerHero>().SayAbility(ability);
    }

    [ServerRpc]
    void SmokeServerRpc()
    {
        double now = NetworkManager.ServerTime.Time;
        if (!enabled || ability == null || fpc.InputBlocked) return;
        smokeAt.Value = now + ThrowDelay;
        SmokeClientRpc(transform.position + transform.forward * 0.55f + Vector3.up * 0.12f);
    }

    [ClientRpc]
    void SmokeClientRpc(Vector3 point)
    {
        if (!enabled || ReplayPlayer.Active) return;
        var held = GetComponent<HeldWeapons>();
        held?.PlaySniperGesture(true);
        StartCoroutine(ThrowCapsule(held, point));
    }

    IEnumerator ThrowCapsule(HeldWeapons held, Vector3 end)
    {
        var capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        capsule.name = "Smoke capsule";
        capsule.GetComponent<Collider>().enabled = false;
        capsule.transform.localScale = new Vector3(0.085f, 0.065f, 0.085f);
        capsule.GetComponent<Renderer>().sharedMaterial = Resources.Load<Material>("Fx/Lit");
        var tint = new MaterialPropertyBlock();
        tint.SetColor("_BaseColor", new Color(0.24f, 0.27f, 0.3f));
        capsule.GetComponent<Renderer>().SetPropertyBlock(tint);
        Destroy(capsule, ThrowDelay + 0.1f);

        Vector3 start = transform.TransformPoint(new Vector3(-0.3f, 1.24f, 0.42f));
        var hand = held != null ? held.SniperLeftHand : null;
        for (float age = 0f; age < ThrowDelay; age += Time.deltaTime)
        {
            if (age <= 0.085f && hand != null) start = hand.position;
            float t = Mathf.Clamp01((age - 0.085f) / (ThrowDelay - 0.085f));
            capsule.transform.position = Vector3.Lerp(start, end, t * t);
            capsule.transform.rotation = transform.rotation * Quaternion.Euler(65f + t * 170f, 0f, 0f);
            yield return null;
        }
        Destroy(capsule);
        Puff(end);
    }

    // Oblak koure (i z udalosti zaznamu - ReplayPlayer; obecny zaznam objektu castice nezachyti).
    public static void Puff(Vector3 point)
    {
        if (!ReplayPlayer.Active) ReplayLog.SmokePuff(point);
        var go = new GameObject("Smoke puff");
        go.transform.position = point;
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(2.1f, 3f);
        main.startSize = new ParticleSystem.MinMaxCurve(1.6f, 2.2f);
        main.startColor = new Color(0.47f, 0.49f, 0.52f, 0.76f);
        var emission = ps.emission;
        emission.enabled = false;
        var shape = ps.shape;
        shape.enabled = false;
        var fade = ps.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        fade.color = gradient;
        go.GetComponent<ParticleSystemRenderer>().sharedMaterial = Fx.ParticleMaterial;
        ps.Play();
        // Fill the player's silhouette immediately, then let the cloud expand at the impact point.
        for (int layer = 0; layer < 4; layer++)
        {
            for (int i = 0; i < 10; i++)
            {
                Vector2 spread = Random.insideUnitCircle * 0.85f;
                var particle = new ParticleSystem.EmitParams
                {
                    position = new Vector3(spread.x, 0.18f + layer * 0.55f, spread.y),
                    velocity = new Vector3(spread.x * 0.34f, Random.Range(0.12f, 0.32f), spread.y * 0.34f)
                };
                ps.Emit(particle, 1);
            }
        }
        Destroy(go, 3.1f);
    }

    void LateUpdate()
    {
        float visibility = Visibility;
        if (visibility >= 1f)
        {
            RestoreBody();
            return;
        }
        if (visual == null || visual.ModelRoot == null) return;
        if (originalMaterials.Count == 0)
        {
            var shader = Resources.Load<Shader>("Shaders/SmokeCloak");
            foreach (var renderer in visual.ModelRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (!(renderer is MeshRenderer || renderer is SkinnedMeshRenderer)) continue;
                var originals = renderer.sharedMaterials;
                var replacements = (Material[])originals.Clone();
                for (int i = 0; i < replacements.Length; i++)
                {
                    var original = originals[i];
                    if (original == null) continue;
                    if (!smokeMaterials.TryGetValue(original, out Material cloak))
                    {
                        cloak = new Material(shader);
                        cloak.mainTexture = original.mainTexture;
                        if (original.HasProperty("_BaseColor")) cloak.color = original.GetColor("_BaseColor");
                        else if (original.HasProperty("_Color")) cloak.color = original.GetColor("_Color");
                        smokeMaterials.Add(original, cloak);
                    }
                    replacements[i] = cloak;
                }
                originalMaterials.Add(renderer, originals);
                renderer.sharedMaterials = replacements;
            }
        }
        foreach (var material in smokeMaterials.Values) material.SetFloat("_Visibility", visibility);
    }

    void RestoreBody()
    {
        if (originalMaterials.Count == 0) return;
        foreach (var entry in originalMaterials)
            if (entry.Key != null) entry.Key.sharedMaterials = entry.Value;
        originalMaterials.Clear();
        foreach (var material in smokeMaterials.Values) Destroy(material);
        smokeMaterials.Clear();
    }

    void OnDisable()
    {
        RestoreBody();
        StopAllCoroutines();
    }
}

// Noha s botou, ktera z pohledu prvni osoby vykopne zespodu do obrazu (jen majitel).
public class FirstPersonKick : MonoBehaviour
{
    float age = -1f;
    Transform leg;

    public static void Play(Camera camera)
    {
        if (camera == null) return;
        if (!ReplayPlayer.Active)
            ReplayLog.FirstPersonKick();

        var kick = camera.GetComponent<FirstPersonKick>();
        if (kick == null)
            kick = camera.gameObject.AddComponent<FirstPersonKick>();
        kick.Begin();
    }

    void Begin()
    {
        if (leg == null)
            leg = BuildLeg(transform);
        age = 0f;
        leg.gameObject.SetActive(true);
    }

    static Transform BuildLeg(Transform camera)
    {
        // Kycel (pivot) pod kamerou; noha miri dolu, pri kopu se zvedne dopredu do obrazu.
        var hip = new GameObject("KickLeg").transform;
        hip.SetParent(camera, false);
        hip.localPosition = new Vector3(0.12f, -0.95f, 0.15f);

        var pants = new Color(0.22f, 0.24f, 0.28f);
        var boot = new Color(0.12f, 0.1f, 0.09f);
        Part(hip, "Stehno", new Vector3(0f, -0.25f, 0f), new Vector3(0.2f, 0.5f, 0.2f), pants);
        Part(hip, "Lytko", new Vector3(0f, -0.72f, 0.02f), new Vector3(0.17f, 0.48f, 0.17f), pants);
        Part(hip, "Bota", new Vector3(0f, -1.0f, 0.12f), new Vector3(0.19f, 0.14f, 0.36f), boot);
        Part(hip, "Podrazka", new Vector3(0f, -1.075f, 0.12f), new Vector3(0.2f, 0.035f, 0.38f), new Color(0.05f, 0.05f, 0.05f));
        hip.gameObject.SetActive(false);
        return hip;
    }

    static void Part(Transform parent, string name, Vector3 position, Vector3 scale, Color color)
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        DestroyImmediate(go.GetComponent<Collider>());
        go.name = name;
        go.transform.SetParent(parent, false);
        go.transform.localPosition = position;
        go.transform.localScale = scale;
        Fx.Paint(go, color);
        var renderer = go.GetComponent<Renderer>();
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    void LateUpdate()
    {
        using var perfScope = PerfMarkers.Abilities.Auto();
        if (age < 0f || leg == null) return;

        age += Time.deltaTime;
        float t = age / 0.21f;
        if (t >= 1f)
        {
            age = -1f;
            leg.gameObject.SetActive(false);
            return;
        }

        // Nadechnuti (noha trochu dozadu), rychly kop vzhuru dopredu, drzeni a navrat.
        float angle;
        if (t < 0.18f) angle = Mathf.Lerp(0f, -15f, t / 0.18f);
        else if (t < 0.4f) angle = Mathf.Lerp(-15f, 100f, Mathf.SmoothStep(0f, 1f, (t - 0.18f) / 0.22f));
        else if (t < 0.6f) angle = 100f;
        else angle = Mathf.Lerp(100f, 0f, (t - 0.6f) / 0.4f);

        leg.localRotation = Quaternion.Euler(-angle, 0f, 0f);
    }
}

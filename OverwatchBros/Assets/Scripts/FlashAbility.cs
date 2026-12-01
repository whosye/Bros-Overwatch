using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.InputSystem;

// Viktoruv pulzni granat (prave tlacitko mysi, jako Soldierovy Helix rakety): vystreli se z hlavne granatometu,
// leti rychle rovne (rychlost 'speed', nejdal 'range' m) a o prvni prekazku nebo nepritele vybuchne. Nepratele
// v okruhu 'radius' zrani ('power' uprostred, na okraji 40 %) a na 'duration' sekund zpomali (SlowFactor). Neprochazi zdmi a spoluhrace ani Viktora nezasahne.
// Ma 'charges' nabiti, kazde se obnovi za 'cooldown' sekund (jedno po druhem, jako Blink).
public class FlashAbility : NetworkBehaviour
{
    public AbilityDefinition ability;

    const float SlowFactor = 0.5f;   // zasazeny nepritel jde na 'duration' s polovicni rychlosti

    public static readonly Color PulseColor = new Color(0.55f, 0.85f, 1f);

    FirstPersonController fpc;

    int charges;
    float rechargeAt;

    public int Charges => charges;
    public int MaxCharges => ability != null ? Mathf.Max(1, ability.charges) : 1;
    public float CooldownRemaining => charges > 0 ? 0f : Mathf.Max(0f, rechargeAt - Time.time);
    // Za kolik sekund pribude dalsi nabiti (i kdyz jedno jeste zbyva); 0 = vsechna nabita.
    public float RechargeRemaining => charges < MaxCharges ? Mathf.Max(0f, rechargeAt - Time.time) : 0f;

    public void Configure(AbilityDefinition definition)
    {
        ability = definition;
        charges = MaxCharges;
        rechargeAt = 0f;
    }

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
    }

    void Update()
    {
        using var perfScope = PerfMarkers.Abilities.Auto();
        if (!IsOwner || ability == null) return;

        // nabiti se doplnuji jedno po druhem
        if (charges < MaxCharges && Time.time >= rechargeAt)
        {
            charges++;
            if (charges < MaxCharges)
                rechargeAt = Time.time + ability.Cooldown;
        }

        if (!HeroInput.Pressed(this, HeroInput.Key.RightMouse) || !HeroInput.Locked(this)) return;
        if (fpc.InputBlocked || charges <= 0) return;

        if (charges == MaxCharges)
            rechargeAt = Time.time + ability.Cooldown;
        charges--;

        var eye = fpc.playerCamera.transform;
        // granat vyleti z usti granatometu (M203 u kamery), miri se ale ze stredu obrazovky
        Vector3 muzzle = eye.position + eye.right * 0.15f - eye.up * 0.12f + eye.forward * 0.4f;
        var held = GetComponent<HeldWeapons>();
        if (held != null && held.TryGetGrenadeMuzzle(out var launcher)) muzzle = launcher;
        GetComponent<PlayerHero>().SayAbility(ability);
        ThrowServerRpc(eye.position, eye.forward, muzzle);
    }

    // ---------------- server ----------------

    [ServerRpc]
    void ThrowServerRpc(Vector3 origin, Vector3 direction, Vector3 muzzle)
    {
        var match = MatchManager.Instance;
        if (ability == null || direction.sqrMagnitude < 0.01f || (match != null && (match.IsOver || match.IsLobby))) return;

        direction.Normalize();

        // Granat leti rovne a vybuchne o prvni prekazku nebo nepritele, nejdal po 'range' metrech.
        float distance = ability.range;
        var hits = Physics.SphereCastAll(origin, 0.12f, direction, ability.range, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            var owner = hit.collider.GetComponentInParent<NetworkObject>();
            if (owner != null && (owner == NetworkObject || Combat.SameTeam(gameObject, owner.gameObject))) continue;

            distance = Mathf.Max(0.3f, hit.distance - 0.1f);
            break;
        }

        Vector3 point = origin + direction * distance;
        float flight = distance / Mathf.Max(1f, ability.speed);
        if ((muzzle - origin).sqrMagnitude > 2.25f) muzzle = origin + direction * 0.5f;   // (usti granatometu je do 1,5 m od oka)
        ThrownClientRpc(muzzle, point, flight);
        StartCoroutine(Detonate(point, flight));
    }

    IEnumerator Detonate(Vector3 point, float delay)
    {
        yield return new WaitForSeconds(delay);

        var match = MatchManager.Instance;
        if (match == null || (!match.IsOver && !match.IsLobby))
        {
            var hit = new HashSet<Health>();
            foreach (var col in Physics.OverlapSphere(point, ability.radius, ~0, QueryTriggerInteraction.Ignore))
            {
                // poskozeni podle vzdalenosti od stredu vybuchu
                float near = Vector3.Distance(point, Combat.ClosestPoint(col, point));
                float damage = ability.power * Mathf.Lerp(1f, 0.4f, near / Mathf.Max(0.1f, ability.radius));

                var dummy = col.GetComponentInParent<Target>();
                if (dummy != null)
                    dummy.TakeDamage(damage);

                var victim = col.GetComponentInParent<Health>();
                if (victim == null || !hit.Add(victim) || victim.currentHealth.Value <= 0f) continue;
                if (victim.gameObject == gameObject || Combat.SameTeam(gameObject, victim.gameObject)) continue;
                if (!Combat.HasLineOfSight(point, col)) continue;

                Combat.DamagePlayer(gameObject, victim, damage, Combat.AbilitySource(ability));

                var controller = victim.GetComponent<FirstPersonController>();
                if (controller != null && victim.currentHealth.Value > 0f)
                {
                    controller.ServerSlow(ability.duration, SlowFactor);
                }
            }
        }

        DetonatedClientRpc(point);
    }

    // ---------------- vizual ----------------

    [ClientRpc]
    void ThrownClientRpc(Vector3 from, Vector3 to, float seconds)
    {
        var grenade = BuildGrenade();
        if ((to - from).sqrMagnitude > 0.0001f) grenade.transform.rotation = Quaternion.LookRotation(to - from);
        var flight = grenade.AddComponent<FlashGrenadeVisual>();
        flight.spin = 900f;
        flight.Init(from, to, seconds);

        // vystrel z granatometu: tupe bouchnuti, zablesk a dym u usti, raz zbrane a nabiti (HeldWeapons)
        ProceduralSfx.PlayForActor(this, ProceduralSfx.Gunshot, from, 0.9f);
        ProceduralSfx.PlayForActor(this, ProceduralSfx.Dash, from, 0.6f);
        Fx.Sparks(from, PulseColor);
        var held = GetComponent<HeldWeapons>();
        if (held != null) held.PlayGrenadeLaunch();
    }

    // 40mm granat (stylizovane vetsi, at je v letu videt): mosazna nabojnice, olivove telo a spicka, svitici modry
    // pulzni prouzek; osa granatu = lokalni Z. Za sebou tahne dym (FlashGrenadeVisual ho po dopadu nechá doznit).
    static Material brass, olive, pulseBand;

    static GameObject BuildGrenade()
    {
        if (brass == null)
        {
            brass = Fx.NewLit(new Color(0.78f, 0.6f, 0.25f));
            if (brass.HasProperty("_Metallic")) brass.SetFloat("_Metallic", 0.8f);
            if (brass.HasProperty("_Smoothness")) brass.SetFloat("_Smoothness", 0.6f);
            olive = Fx.NewLit(new Color(0.27f, 0.31f, 0.17f));
            pulseBand = Fx.NewLit(PulseColor);
            if (pulseBand.HasProperty("_EmissionColor"))
            {
                pulseBand.EnableKeyword("_EMISSION");
                pulseBand.SetColor("_EmissionColor", PulseColor * 2.5f);
            }
        }
        var root = new GameObject("PulseGrenade");
        Shell(root.transform, PrimitiveType.Cylinder, new Vector3(0f, 0f, -0.045f), new Vector3(0.085f, 0.035f, 0.085f), brass);   // nabojnice
        Shell(root.transform, PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.01f), new Vector3(0.09f, 0.022f, 0.09f), olive);       // telo
        Shell(root.transform, PrimitiveType.Cylinder, new Vector3(0f, 0f, -0.008f), new Vector3(0.093f, 0.007f, 0.093f), pulseBand); // prouzek
        var nose = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Object.DestroyImmediate(nose.GetComponent<Collider>());
        nose.transform.SetParent(root.transform, false);
        nose.transform.localPosition = new Vector3(0f, 0f, 0.035f);
        nose.transform.localScale = new Vector3(0.09f, 0.09f, 0.1f);
        nose.GetComponent<Renderer>().sharedMaterial = olive;

        // dym za granatem
        var smokeObject = new GameObject("Smoke");
        smokeObject.transform.SetParent(root.transform, false);
        smokeObject.transform.localPosition = new Vector3(0f, 0f, -0.07f);
        var smoke = smokeObject.AddComponent<ParticleSystem>();
        smoke.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = smoke.main;
        main.loop = true;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 0.8f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(0f, 0.3f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.08f, 0.16f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(0.8f, 0.82f, 0.86f, 0.35f), new Color(0.6f, 0.7f, 0.85f, 0.25f));
        main.maxParticles = 300;
        var emission = smoke.emission;
        emission.rateOverTime = 0f;
        emission.rateOverDistance = 18f;
        var grow = smoke.sizeOverLifetime;
        grow.enabled = true;
        grow.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0.6f), new Keyframe(1f, 2.2f)));
        var fade = smoke.colorOverLifetime;
        fade.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
            new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
        fade.color = new ParticleSystem.MinMaxGradient(gradient);
        var renderer = smokeObject.GetComponent<ParticleSystemRenderer>();
        renderer.material = Fx.ParticleMaterial;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        smoke.Play();
        return root;
    }

    // Valec s osou podel lokalniho Z ('size' = prumer, pul delky, prumer jako u primitiva).
    static void Shell(Transform parent, PrimitiveType type, Vector3 position, Vector3 size, Material material)
    {
        var part = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(part.GetComponent<Collider>());
        part.transform.SetParent(parent, false);
        part.transform.localPosition = position;
        part.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        part.transform.localScale = size;
        part.GetComponent<Renderer>().sharedMaterial = material;
        part.GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
    }

    [ClientRpc]
    void DetonatedClientRpc(Vector3 point)
    {
        Fx.Explosion(point, (ability != null ? ability.radius : 3f) * 0.6f);
        Fx.BulletImpact(point, PulseColor, 4f);
        Fx.Sparks(point, Color.white);
        ProceduralSfx.Play(CollectedAudioBank.Ability(ability, "viktor_grenade", ProceduralSfx.Explosion), point, 0.7f);
        ProceduralSfx.Play(ProceduralSfx.Hit, point, 1f);

        // Bily zablesk.
        var lightObject = new GameObject("FlashLight");
        lightObject.transform.position = point;
        var light = lightObject.AddComponent<Light>();
        light.type = LightType.Point;
        light.color = Color.white;
        light.range = (ability != null ? ability.radius : 4f) * 2.5f;
        light.intensity = 9f;
        Destroy(lightObject, 0.18f);
    }
}

// Letici granat (jen efekt): doleti z bodu do bodu za dany cas a zmizi.
public class FlashGrenadeVisual : MonoBehaviour
{
    Vector3 from, to;
    float seconds, age;
    public float spin;   // otaceni kolem osy letu (st./s) - granat; 0 = bez otaceni (sipka)

    public void Init(Vector3 start, Vector3 end, float flight)
    {
        from = start;
        to = end;
        seconds = Mathf.Max(0.02f, flight);
        transform.position = start;

        // svitici stopa za granatem
        var trail = gameObject.AddComponent<TrailRenderer>();
        trail.time = 0.25f;
        trail.minVertexDistance = 0.1f;
        trail.widthCurve = new AnimationCurve(new Keyframe(0f, 0.12f), new Keyframe(1f, 0f));
        trail.material = Fx.ParticleMaterial;
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(FlashAbility.PulseColor, 1f) },
            new[] { new GradientAlphaKey(0.9f, 0f), new GradientAlphaKey(0f, 1f) });
        trail.colorGradient = gradient;
        trail.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

        var glow = gameObject.AddComponent<Light>();
        glow.type = LightType.Point;
        glow.color = FlashAbility.PulseColor;
        glow.range = 3f;
        glow.intensity = 3f;
    }

    void Update()
    {
        using var perfScope = PerfMarkers.Abilities.Auto();
        age += Time.deltaTime;
        transform.position = Vector3.Lerp(from, to, age / seconds);
        if (spin != 0f) transform.Rotate(0f, 0f, spin * Time.deltaTime, Space.Self);
        if (age >= seconds)
        {
            // dym za granatem dozni sam (neodmizi s nim)
            foreach (var smoke in GetComponentsInChildren<ParticleSystem>())
            {
                smoke.transform.SetParent(null, true);
                smoke.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                Destroy(smoke.gameObject, 1.2f);
            }
            Destroy(gameObject);
        }
    }
}

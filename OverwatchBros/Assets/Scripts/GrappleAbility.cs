using System.Collections;
using Unity.Netcode;
using UnityEngine;

// Sniperuv hak (Shift): vystreli lano tam, kam miri (nejdal 'range' m), a plynule se k tomu mistu pritahne
// (na strechu, na rozhlednu, pryc z boje). Hak se chyti jen sten a predmetu, ne hracu; kdyz nic netrefi, nic se nestane
// a cooldown nezacne.
public class GrappleAbility : NetworkBehaviour
{
    public AbilityDefinition ability;

    static readonly Color RopeColor = new Color(0.15f, 0.15f, 0.17f, 1f);

    FirstPersonController fpc;
    float nextUseTime;

    internal static float PullTimeout(float distance, float speed) =>
        Mathf.Max(1.65f, distance / Mathf.Max(1f, speed) + 0.8f);

    public float CooldownRemaining => Mathf.Max(0f, nextUseTime - Time.time);

    public void Configure(AbilityDefinition definition)
    {
        ability = definition;
    }

    void Awake()
    {
        fpc = GetComponent<FirstPersonController>();
    }

    void Update()
    {
        using var perfScope = PerfMarkers.Abilities.Auto();
        if (!IsOwner || ability == null) return;
        if (!HeroInput.Pressed(this, HeroInput.Key.Shift) || !HeroInput.Locked(this)) return;
        if (fpc.InputBlocked || Time.time < nextUseTime) return;

        var eye = fpc.playerCamera.transform;
        if (!TryFindAnchor(eye.position, eye.forward, out Vector3 anchor, out Vector3 normal))
        {
            ProceduralSfx.PlayForActor(this, CollectedAudioBank.ForActor(this, "state_denied", ProceduralSfx.Empty), transform.position, 0.5f);
            return;
        }

        nextUseTime = Time.time + ability.Cooldown;

        // Cil pritazeni: kousek od steny (a nad hranu, kdyz se chyti shora), at hrac nezustane v ni.
        Vector3 destination = anchor + normal * 0.7f - Vector3.up * 0.9f;
        if (normal.y > 0.6f)
            destination = anchor + Vector3.up * 0.15f;

        fpc.OwnerGrapplePull(destination, ability.speed, anchor, normal);
        sentRope = true;
        GetComponent<PlayerHero>().SayAbility(ability);
        RopeServerRpc(anchor);
    }

    bool sentRope, ropeVisible;

    void LateUpdate()
    {
        if (sentRope && !fpc.Grappling) ReleaseRope();
    }

    void ReleaseRope()
    {
        sentRope = false;
        ropeVisible = false;
        if (IsSpawned && IsOwner) StopRopeServerRpc();
    }

    void OnDisable()
    {
        if (sentRope) ReleaseRope();
        ropeVisible = false;
    }

    [ServerRpc]
    void StopRopeServerRpc() => StopRopeClientRpc();

    [ClientRpc]
    void StopRopeClientRpc() => ropeVisible = false;

    bool TryFindAnchor(Vector3 origin, Vector3 direction, out Vector3 point, out Vector3 normal)
    {
        var hits = Physics.RaycastAll(origin, direction, ability.range, ~0, QueryTriggerInteraction.Ignore);
        System.Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
        foreach (var hit in hits)
        {
            if (hit.collider.GetComponentInParent<NetworkObject>() == NetworkObject) continue;

            // Hrace ani pohyblive veci (balvan) hak nechyti.
            if (ProjectileSim.IsLiveTarget(hit.collider))
                break;

            point = hit.point;
            normal = hit.normal;
            return true;
        }

        point = normal = Vector3.zero;
        return false;
    }

    [ServerRpc]
    void RopeServerRpc(Vector3 anchor)
    {
        RopeClientRpc(anchor);
    }

    [ClientRpc]
    void RopeClientRpc(Vector3 anchor)
    {
        if (!enabled || ReplayPlayer.Active || (IsOwner && !sentRope)) return;
        ropeVisible = true;
        GetComponent<HeldWeapons>()?.PlaySniperGesture(false);
        ProceduralSfx.PlayForActor(this, CollectedAudioBank.Pick("kondulic_hook.throw", ProceduralSfx.Dash), transform.position, 0.6f);
        var go = new GameObject("GrappleRope");
        float lifetime = PullTimeout(ability.range + 2f, ability.speed) + 0.4f;
        Destroy(go, lifetime + 0.2f);
        var line = go.AddComponent<LineRenderer>();
        line.positionCount = 2;
        line.useWorldSpace = true;
        line.startWidth = line.endWidth = 0.035f;
        line.material = Fx.ParticleMaterial;
        line.startColor = line.endColor = RopeColor;
        line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        StartCoroutine(Rope(line, anchor, lifetime));

        Fx.Sparks(anchor, new Color(0.8f, 0.8f, 0.8f));
    }

    IEnumerator Rope(LineRenderer line, Vector3 anchor, float lifetime)
    {
        float end = Time.time + lifetime;
        yield return new WaitForSeconds(0.06f);
        var reel = ProceduralSfx.PlayTracked(CollectedAudioBank.Pick("kondulic_hook.reel"), transform.position, 0.55f, 22f,
            spatial: !ProceduralSfx.IsLocalPlayer(this));
        if (reel != null) reel.transform.SetParent(transform, true);
        var held = GetComponent<HeldWeapons>();
        while (ropeVisible && Time.time < end && line != null)
        {
            // Lano vede od leve ruky.
            var hand = held != null ? held.SniperLeftHand : null;
            line.SetPosition(0, hand != null ? hand.position : transform.TransformPoint(new Vector3(-0.3f, 1.3f, 0.1f)));
            line.SetPosition(1, anchor);
            yield return null;
        }
        if (line != null)
            Destroy(line.gameObject);
        if (reel != null) { reel.Stop(); Destroy(reel.gameObject); }
        ProceduralSfx.PlayForActor(this, CollectedAudioBank.Pick("kondulic_hook.stop"), transform.position, 0.55f);
    }
}

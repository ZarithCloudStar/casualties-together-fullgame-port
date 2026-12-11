using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Together;

internal sealed class PiggybackFollow {
    readonly Body rider;
    readonly Body carrier;
    readonly Rigidbody2D riderRoot;
    readonly Rigidbody2D carrierRoot;
    readonly float originalGravity;
    readonly Shape[] riderShapes;
    readonly Shape[] carrierShapes;
    readonly bool?[,] originalIgnore;
    (Rigidbody2D Rigidbody, Vector2 Position)[] limbPositions;
    bool riderWasAlive;
    bool riderWasConscious;

    internal PiggybackFollow(Body rider, Body carrier) {
        this.rider = rider;
        this.carrier = carrier;
        riderRoot = rider.rb;
        carrierRoot = carrier.rb;
        originalGravity = riderRoot.gravityScale;
        ObserveRider();
        riderShapes = GetShapes(rider);
        carrierShapes = GetShapes(carrier);
        originalIgnore = new bool?[riderShapes.Length, carrierShapes.Length];
        limbPositions = new (Rigidbody2D, Vector2)[rider.limbs.Length];
    }

    internal bool Matches(Body currentRider, Body currentCarrier) =>
        rider != null && carrier != null && rider == currentRider && carrier == currentCarrier &&
        riderRoot != null && carrierRoot != null && riderRoot == rider.rb && carrierRoot == carrier.rb;

    internal bool RiderCanContinue =>
        rider != null && (!riderWasAlive || rider.alive) && (!riderWasConscious || rider.conscious);

    internal void ObserveRider() {
        riderWasAlive |= rider.alive;
        riderWasConscious |= rider.conscious;
    }

    internal static bool HasRig(Body body) =>
        body != null && body.rb != null && body.baseLimb != null && !body.baseLimb.dismembered && Chest(body) != null;

    internal static Rigidbody2D Chest(Body body) {
        if (body == null || body.limbs == null || body.limbs.Length <= (int)Body.LimbNum.UpTorso)
            return null;
        Limb chest = body.limbs[(int)Body.LimbNum.UpTorso];
        return IsAttached(body, chest) ? chest.rb : null;
    }

    internal static bool IsAttached(Body body, Limb limb) =>
        limb != null && limb.rb != null && !limb.dismembered && limb.body == body;

    internal void MoveRoot(Vector2 position) {
        if (riderRoot.position != position) {
            Limb[] limbs = rider.limbs;
            if (limbPositions.Length < limbs.Length)
                limbPositions = new (Rigidbody2D, Vector2)[limbs.Length];
            for (int i = 0; i < limbs.Length; i++) {
                Limb limb = limbs[i];
                limbPositions[i] = IsAttached(rider, limb) && limb.rb != riderRoot &&
                    limb.rb.transform.IsChildOf(riderRoot.transform)
                    ? (limb.rb, limb.rb.position)
                    : default;
            }
            riderRoot.position = position;
            // Preserve the world pose of each simulated limb when moving its parent.
            for (int i = 0; i < limbs.Length; i++) {
                var saved = limbPositions[i];
                if (saved.Rigidbody != null)
                    saved.Rigidbody.position = saved.Position;
            }
        }
        MatchVelocity();
    }

    internal void MatchVelocity() {
        riderRoot.gravityScale = 0f;
        riderRoot.velocity = carrierRoot.velocity;
        riderRoot.angularVelocity = 0f;
    }

    struct Shape {
        internal Collider2D Collider;
        internal Limb Limb;
        internal bool CanContact;

        internal void Refresh(Body owner) {
            CanContact = Collider != null && Collider.isActiveAndEnabled && !Collider.isTrigger &&
                (ReferenceEquals(Limb, null)
                    ? Collider == owner.col && owner.rb.simulated
                    : IsAttached(owner, Limb) && Limb.rb.simulated && Collider.attachedRigidbody == Limb.rb);
        }
    }

    static Shape[] GetShapes(Body body) {
        var shapes = new List<Shape>();
        if (body.col != null && !body.col.isTrigger)
            shapes.Add(new Shape { Collider = body.col });

        // Limbs can be siblings of the body root. Use the rig's own limb list.
        foreach (Limb limb in body.limbs) {
            if (limb == null || limb.body != body || limb.rb == null)
                continue;
            foreach (Collider2D collider in limb.GetComponents<Collider2D>()) {
                if (!collider.isTrigger && collider != body.col && collider.attachedRigidbody == limb.rb)
                    shapes.Add(new Shape { Collider = collider, Limb = limb });
            }
        }
        return shapes.ToArray();
    }

    internal void UpdateContacts() {
        for (int i = 0; i < riderShapes.Length; i++)
            riderShapes[i].Refresh(rider);
        for (int j = 0; j < carrierShapes.Length; j++)
            carrierShapes[j].Refresh(carrier);
        for (int i = 0; i < riderShapes.Length; i++) {
            Collider2D a = riderShapes[i].Collider;
            for (int j = 0; j < carrierShapes.Length; j++) {
                Collider2D b = carrierShapes[j].Collider;
                ref bool? original = ref originalIgnore[i, j];
                if (!riderShapes[i].CanContact || !carrierShapes[j].CanContact ||
                    a == b || Physics2D.GetIgnoreLayerCollision(a.gameObject.layer, b.gameObject.layer)) {
                    RestorePair(a, b, ref original);
                    continue;
                }

                bool ignored = Physics2D.GetIgnoreCollision(a, b);
                if (!ignored) {
                    Physics2D.IgnoreCollision(a, b, true);
                    if (Physics2D.GetIgnoreCollision(a, b))
                        original ??= ignored;
                }
            }
        }
    }

    internal void Restore() {
        for (int i = 0; i < riderShapes.Length; i++) {
            for (int j = 0; j < carrierShapes.Length; j++)
                RestorePair(riderShapes[i].Collider, carrierShapes[j].Collider, ref originalIgnore[i, j]);
        }
        if (riderRoot != null)
            riderRoot.gravityScale = originalGravity;
    }

    static void RestorePair(Collider2D a, Collider2D b, ref bool? original) {
        // Unity drops per-collider ignores on deactivation.
        if (original is bool wasIgnored && a != null && b != null && a.isActiveAndEnabled &&
            b.isActiveAndEnabled && Physics2D.GetIgnoreCollision(a, b) != wasIgnored)
            Physics2D.IgnoreCollision(a, b, wasIgnored);
        original = null;
    }
}

[HarmonyPatch(typeof(Body), "FixedUpdate")]
static class Body_FixedUpdate_PiggybackFollow {
    // Native ragdoll physics writes root gravity; honor existing prefixes that veto that step.
    [HarmonyPriority(Priority.Last)]
    static void Postfix(Body __instance, bool __runOriginal) {
        if (__runOriginal && Net.IsRunning && __instance.TryGetComponent(out NetBody rider))
            rider.MatchPiggybackRootVelocity();
    }
}

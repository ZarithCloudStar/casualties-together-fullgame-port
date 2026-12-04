using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Together;

// When an item is freed from a container or a hand, vanilla can leave its
// Collider2D disabled. The item then falls through the floor while the network
// tries to replicate it. A free item must get its own colliders back; other
// loose items in the same pile are not solid geometry.
internal static class DropPhysicsGuard {
    static Body nappingBody;

    // TakeANap drops the slots before vanilla sets Body.sleeping.
    [HarmonyPatch(typeof(Body), nameof(Body.TakeANap))]
    internal static class Body_TakeANap_DropGuardPatch {
        static void Prefix(Body __instance, out Body __state) {
            __state = nappingBody;
            if (Net.IsRunning && Net.IsServer)
                nappingBody = __instance;
        }

        static void Finalizer(Body __state) => nappingBody = __state;
    }

    [HarmonyPatch(typeof(Body), "DropItem", new[] { typeof(int) })]
    internal static class Body_DropItem_GuardPatch {
        static void Prefix(Body __instance, int slot, out Item __state) {
            __state = null;
            if (!Net.IsRunning || __instance == null) return;
            try { __state = __instance.GetItem(slot); } catch { __state = null; }
        }
        static void Postfix(Item __state) => Guard(__state, "DropItem(int)");
    }

    [HarmonyPatch(typeof(Body), "DropItem", new[] { typeof(Item) })]
    internal static class Body_DropItemObject_GuardPatch {
        static void Prefix(Body __instance, Item item, out bool __state) {
            __state = Net.IsRunning && Net.IsServer && __instance.alive && item != null &&
                (nappingBody == __instance || __instance.sleeping || !__instance.conscious) &&
                __instance.HoldingItem(item);
        }

        [HarmonyPriority(Priority.Last)]
        static void Postfix(Item item, bool __state) {
            Guard(item, "DropItem(Item)");
            if (__state) RepairAutomaticDrop(item);
        }
    }

    [HarmonyPatch(typeof(Body), "DropWearable", new[] { typeof(Item) })]
    internal static class Body_DropWearable_GuardPatch {
        static void Postfix(Item item) => Guard(item, "DropWearable");
    }

    // Bag/container unload does not go through Body.DropItem. It leaked the
    // exact same disabled-collider state until this was hooked here.
    [HarmonyPatch(typeof(Container), nameof(Container.UnloadItem))]
    internal static class Container_UnloadItem_GuardPatch {
        static void Postfix(Item item) => Guard(item, "Container.UnloadItem", true);
    }

    // ContainerBroke and RecipeItem.UseItem both end up in UnloadAllItems.
    [HarmonyPatch(typeof(Container), nameof(Container.UnloadAllItems))]
    internal static class Container_UnloadAllItems_GuardPatch {
        static void Prefix(Container __instance, out List<Item> __state) {
            __state = new List<Item>();
            if (__instance == null) return;
            foreach (Transform child in __instance.transform) {
                Item item = child.GetComponent<Item>();
                if (item != null) __state.Add(item);
            }
        }
        static void Postfix(List<Item> __state) {
            if (__state == null) return;
            for (int i = 0; i < __state.Count; i++) {
                Item item = __state[i];
                // UnloadAllItems does not call HeldSeat.Release. Without this the
                // HeldQuiet component remains and its later OnDestroy restores the
                // colliders to the saved off state.
                HeldSeat.Release(item);
                Guard(item, "Container.UnloadAllItems", true);
            }
        }
    }

    static bool IsFree(Item item) {
        try {
            if (item == null || item.transform == null || item.transform.parent != null) return false;
            if (item.TryGetParentContainer(out var container) && container != null) return false;
            return true;
        } catch { return false; }
    }

    static bool OverlappingSolid(Item item) {
        try {
            Vector2 pos = item.transform.position;
            Collider2D[] hits = Physics2D.OverlapCircleAll(pos, 0.12f);
            int ground = LayerMask.NameToLayer("Ground");
            for (int i = 0; i < hits.Length; i++) {
                Collider2D hit = hits[i];
                if (hit == null || hit.isTrigger || hit.transform == null) continue;
                // Ground itself is where a loose item is supposed to rest.
                if (hit.gameObject.layer == ground) continue;
                if (hit.transform == item.transform || hit.transform.IsChildOf(item.transform)) continue;
                // Another loose item is not a wall. This used to make the second
                // item in a pile skip the repair and fall through the floor.
                if (hit.GetComponentInParent<Item>() != null) continue;
                return true;
            }
            return false;
        } catch { return true; }
    }

    static readonly Collider2D[] groundHits = new Collider2D[24];

    static bool GroundShape(Collider2D shape, Rigidbody2D rb, int ground) =>
        shape != null && !shape.isTrigger && shape.attachedRigidbody == rb &&
        !Physics2D.GetIgnoreLayerCollision(shape.gameObject.layer, ground);

    static bool IsTerrain(Collider2D hit, Rigidbody2D rb) =>
        hit != null && hit.attachedRigidbody != rb && hit.GetComponentInParent<Item>() == null;

    static void RepairAutomaticDrop(Item item) {
        if (!IsFree(item)) return;
        try {
            int ground = LayerMask.NameToLayer("Ground");
            var rb = item.rb;
            if (ground < 0 || rb == null || !rb.simulated || rb.bodyType != RigidbodyType2D.Dynamic)
                return;

            var shapes = item.GetComponentsInChildren<Collider2D>();
            bool enabled = Array.Exists(shapes, shape => GroundShape(shape, rb, ground) && shape.enabled);
            if (!enabled) {
                foreach (var shape in shapes) {
                    if (!GroundShape(shape, rb, ground)) continue;
                    shape.enabled = true;
                    enabled = true;
                }
                if (!enabled) return;
                Plugin.Logger?.LogInfo($"[drop] restored ground collision id={item.id}");
            }

            Physics2D.SyncTransforms();
            Bounds bounds = default;
            bool hasBounds = false;
            foreach (var shape in shapes) {
                if (!GroundShape(shape, rb, ground) || !shape.enabled) continue;
                if (hasBounds) bounds.Encapsulate(shape.bounds);
                else bounds = shape.bounds;
                hasBounds = true;
            }
            if (!hasBounds) return;

            var scene = item.gameObject.scene.GetPhysicsScene2D();
            var filter = new ContactFilter2D { useTriggers = false };
            filter.SetLayerMask(1 << ground);
            int count = scene.OverlapBox(bounds.center, bounds.size, 0f, filter, groundHits);
            bool embedded = false;
            for (int i = 0; i < count && !embedded; i++) {
                var hit = groundHits[i];
                // Floor contact is normal. Move only when the item's center is inside solid terrain.
                if (!IsTerrain(hit, rb) || !hit.OverlapPoint(bounds.center)) continue;
                foreach (var shape in shapes) {
                    if (!GroundShape(shape, rb, ground) || !shape.enabled || Physics2D.GetIgnoreCollision(shape, hit)) continue;
                    var separation = shape.Distance(hit);
                    if (!separation.isOverlapped || separation.distance >= -0.04f) continue;
                    embedded = true;
                    break;
                }
            }
            if (!embedded) return;

            // Require clearance for the whole collider envelope. Search at most one tile upward.
            Vector2 clearance = (Vector2)bounds.size + Vector2.one * 0.02f;
            for (int step = 1; step <= 8; step++) {
                Vector2 offset = Vector2.up * (step * 0.125f);
                count = scene.OverlapBox((Vector2)bounds.center + offset, clearance, 0f, filter, groundHits);
                if (count == groundHits.Length || Array.FindIndex(groundHits, 0, count, hit => IsTerrain(hit, rb)) >= 0) continue;

                Vector2 position = rb.position + offset;
                rb.transform.position = new Vector3(position.x, position.y, rb.transform.position.z);
                rb.position = position;
                if (rb.velocity.y < 0f) rb.velocity = new Vector2(rb.velocity.x, 0f);
                Physics2D.SyncTransforms();
                Plugin.Logger?.LogInfo($"[drop] cleared embedded automatic drop id={item.id} lift={offset.y:F3}");
                return;
            }
            Plugin.Logger?.LogInfo($"[drop] embedded automatic drop id={item.id} has no clear spot nearby");
        } catch (Exception ex) {
            Plugin.Logger?.LogWarning("[drop] automatic drop repair failed: " + ex.Message);
        } finally {
            Array.Clear(groundHits, 0, groundHits.Length);
        }
    }

    internal static void Guard(Item item, string reason, bool force = false) {
        if (!Net.IsRunning || item == null) return;
        try {
            if (!IsFree(item)) return;
            if (!force && OverlappingSolid(item)) return;
            var colliders = item.GetComponentsInChildren<Collider2D>(true);
            bool fixedAny = false;
            foreach (var collider in colliders) {
                if (collider == null || collider.enabled) continue;
                collider.enabled = true;
                fixedAny = true;
            }
            if (fixedAny && Plugin.Logger != null)
                Plugin.Logger.LogInfo($"[drop] re-enabled collider id={item.id} reason={reason}");
        } catch (Exception ex) {
            Plugin.Logger?.LogWarning("[drop] collider guard failed: " + ex.Message);
        }
    }
}

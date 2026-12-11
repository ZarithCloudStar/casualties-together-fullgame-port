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
    // Vanilla DropItem(int) delegates to this overload.
    [HarmonyPatch(typeof(Body), "DropItem", new[] { typeof(Item) })]
    internal static class Body_DropItemObject_GuardPatch {
        static void Prefix(Body __instance, Item item, out bool __state) =>
            __state = Net.IsRunning && item != null && __instance.HoldingItem(item);

        [HarmonyPriority(Priority.Last)]
        static void Postfix(Item item, bool __state) {
            if (__state) Released(item, "Body.DropItem");
        }
    }

    [HarmonyPatch(typeof(Body), "DropWearable", new[] { typeof(Item) })]
    internal static class Body_DropWearable_GuardPatch {
        static void Prefix(Item item, out bool __state) =>
            __state = Net.IsRunning && item != null && item.transform.parent != null;

        [HarmonyPriority(Priority.Last)]
        static void Postfix(Item item, bool __state) {
            if (__state) Released(item, "Body.DropWearable");
        }
    }

    // Bag/container unload does not go through Body.DropItem. It leaked the
    // exact same disabled-collider state until this was hooked here.
    [HarmonyPatch(typeof(Container), nameof(Container.UnloadItem))]
    internal static class Container_UnloadItem_GuardPatch {
        static void Prefix(Container __instance, Item item, out bool __state) =>
            __state = Net.IsRunning && item != null && item.transform.parent == __instance.transform;

        [HarmonyPriority(Priority.Last)]
        static void Postfix(Item item, bool __state) {
            if (__state) Released(item, "Container.UnloadItem", true);
        }
    }

    // ContainerBroke and RecipeItem.UseItem both end up in UnloadAllItems.
    [HarmonyPatch(typeof(Container), nameof(Container.UnloadAllItems))]
    internal static class Container_UnloadAllItems_GuardPatch {
        static void Prefix(Container __instance, out List<Item> __state) {
            __state = null;
            if (!Net.IsRunning || __instance == null) return;
            __state = new List<Item>();
            foreach (Transform child in __instance.transform) {
                Item item = child.GetComponent<Item>();
                if (item != null) __state.Add(item);
            }
        }
        [HarmonyPriority(Priority.Last)]
        static void Postfix(Container __instance, List<Item> __state) {
            if (__state == null) return;
            for (int i = 0; i < __state.Count; i++) {
                Item item = __state[i];
                if (item == null) continue;
                // Vanilla detaches while enumerating the live child list, which can skip the next child.
                if (item.transform.parent == __instance.transform) {
                    __instance.UnloadItem(item);
                    continue;
                }
                // UnloadAllItems does not call HeldSeat.Release. Without this the
                // HeldQuiet component remains and its later OnDestroy restores the
                // colliders to the saved off state.
                HeldSeat.Release(item);
                Released(item, "Container.UnloadAllItems", true);
            }
        }
    }

    static bool IsFree(Item item) => item != null && item.transform.parent == null;

    [HarmonyPatch(typeof(WaterContainerItem), nameof(WaterContainerItem.DrainAll))]
    static class WaterContainer_DrainAll_GuardPatch {
        static void Postfix(WaterContainerItem __instance) {
            if (Net.IsServer) Released(__instance.GetComponent<Item>(), "WaterContainerItem.DrainAll");
        }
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

    static void RepairEmbeddedDrop(Item item, string reason) {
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
                Plugin.Logger?.LogInfo($"[drop] restored ground collision id={item.id} reason={reason}");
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
                Plugin.Logger?.LogInfo($"[drop] cleared embedded drop id={item.id} reason={reason} lift={offset.y:F3}");
                return;
            }
            Plugin.Logger?.LogInfo($"[drop] embedded drop id={item.id} reason={reason} at={rb.position} has no clear spot nearby");
        } catch (Exception ex) {
            Plugin.Logger?.LogWarning("[drop] embedded drop repair failed: " + ex.Message);
        } finally {
            Array.Clear(groundHits, 0, groundHits.Length);
        }
    }

    internal static void Released(Item item, string reason, bool force = false) {
        if (!Net.IsRunning || !IsFree(item)) return;
        RestoreColliders(item, reason, force);
        var world = WorldGeneration.world;
        if (!Net.IsServer || world == null || !world.worldExists || world.worldBlocks == null || world.generatingWorld ||
            world.instantiatingWorld || item.rb == null || !item.rb.simulated ||
            item.rb.bodyType != RigidbodyType2D.Dynamic || !item.gameObject.activeInHierarchy ||
            (item.id == "craftingbottle" && item.TryGetComponent<WaterContainerItem>(out var bottle) && bottle.CurrentTotal <= 0f))
            return;

        var watch = item.GetComponent<LooseDropWatch>();
        if (watch == null || !watch.enabled)
            watch = item.gameObject.AddComponent<LooseDropWatch>();
        watch.Arm(item, world, reason);
    }

    static void RestoreColliders(Item item, string reason, bool force) {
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

    // Watch only newly freed server items, while they can still be falling from the release.
    // Keep a position on the playable side of the boundary and leave ordinary despawn alone.
    sealed class LooseDropWatch : MonoBehaviour {
        const float EdgeMargin = 0.75f;
        Item item;
        WorldGeneration world;
        Rigidbody2D rb;
        CollisionDetectionMode2D previousMode;
        string reason;
        Vector2? safePosition;
        float expires;
        float nextEmbeddedCheck;
        bool firstStep;

        internal void Arm(Item dropped, WorldGeneration map, string source) {
            item = dropped;
            world = map;
            if (rb == null) {
                rb = item.rb;
                previousMode = rb.collisionDetectionMode;
                rb.collisionDetectionMode = CollisionDetectionMode2D.Continuous;
            }
            reason = source;
            expires = Time.unscaledTime + 15f;
            nextEmbeddedCheck = 0f;
            firstStep = true;
            safePosition = null;
            RememberAirPosition(rb.position);
        }

        void FixedUpdate() {
            if (!Net.IsRunning || !Net.IsServer || world == null || WorldGeneration.world != world ||
                !world.worldExists || world.worldBlocks == null || world.generatingWorld || world.instantiatingWorld || rb == null ||
                !IsFree(item) || rb.bodyType != RigidbodyType2D.Dynamic || Time.unscaledTime >= expires) {
                enabled = false;
                return;
            }

            Vector2 position = rb.position;
            Vector2 min = world.BlockToWorldPos(Vector2Int.zero) - Vector2.one * 0.5f;
            float maxX = min.x + world.width;
            if (position.y < min.y - EdgeMargin || position.x < min.x - EdgeMargin || position.x > maxX + EdgeMargin) {
                if (safePosition is Vector2 safe && IsAir(safe)) {
                    rb.transform.position = new Vector3(safe.x, safe.y, rb.transform.position.z);
                    rb.position = safe;
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    RepairEmbeddedDrop(item, reason);
                    Plugin.Logger?.LogWarning($"[drop] recovered out-of-world item id={item.id} reason={reason} from={position} to={rb.position}");
                } else {
                    Plugin.Logger?.LogWarning($"[drop] out-of-world item has no safe release position id={item.id} reason={reason} at={position}");
                }
                enabled = false;
                return;
            }

            // Transfers briefly detach and reparent within one call. Only repair items left in the world.
            var cell = world.WorldToBlockPos(position);
            bool inside = cell.x >= 0 && cell.x < world.width && cell.y >= 0 && cell.y < world.height;
            // A fast drop can cross into terrain after its first physics step.
            // The tile is a cheap filter. The repair still requires solid collider overlap.
            if (rb.simulated && (firstStep || (inside && !IsAir(position) && Time.unscaledTime >= nextEmbeddedCheck))) {
                firstStep = false;
                nextEmbeddedCheck = Time.unscaledTime + 0.5f;
                RepairEmbeddedDrop(item, reason);
                position = rb.position;
            }

            if (position.y >= min.y + EdgeMargin && position.x >= min.x + EdgeMargin && position.x <= maxX - EdgeMargin)
                RememberAirPosition(position);
        }

        bool IsAir(Vector2 position) {
            Vector2Int cell = world.WorldToBlockPos(position);
            return cell.x >= 0 && cell.x < world.width && cell.y >= 0 && cell.y < world.height &&
                world.GetBlock(cell) == 0;
        }

        void RememberAirPosition(Vector2 position) {
            if (IsAir(position)) safePosition = position;
        }

        void OnDisable() {
            if (rb != null && rb.collisionDetectionMode == CollisionDetectionMode2D.Continuous)
                rb.collisionDetectionMode = previousMode;
            Destroy(this);
        }
    }
}

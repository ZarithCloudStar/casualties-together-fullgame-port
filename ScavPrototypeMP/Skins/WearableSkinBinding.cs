using System.Collections.Generic;
using UnityEngine;

// A wearable part belongs to an actual equipped Item, including its secondary limb sprites.
internal sealed class WearableSkinBinding : MonoBehaviour {
    static readonly HashSet<WearableSkinBinding> Active = new();
    readonly Dictionary<SpriteRenderer, SkinSpriteReplacer> parts = new();
    Item item;
    Body owner;
    Limb mount;
    string itemId;
    IReadOnlyDictionary<string, Sprite> art;
    bool initialized;

    internal bool CanPaint(SpriteRenderer renderer) {
        if (!StillWorn() || renderer == null)
            return false;
        Limb limb = SkinArt.LimbFor(renderer);
        return limb != null && limb.body == owner && SkinArt.IsOrganic(limb);
    }

    bool StillWorn() =>
        owner != null && mount != null && item != null && item.id == itemId &&
        item.transform.parent == mount.transform && mount.body == owner && SkinArt.IsOrganic(mount);

    internal static void Refresh(Item item) {
        if (item == null)
            return;
        var binding = item.GetComponent<WearableSkinBinding>();
        Limb mount = item.transform.parent != null ? item.transform.parent.GetComponent<Limb>() : null;
        Body owner = mount != null ? mount.body : null;
        if (owner == null || !SkinArt.IsOrganic(mount) || string.IsNullOrEmpty(item.id) ||
            Item.GlobalItems == null || !Item.GlobalItems.TryGetValue(item.id, out var stats) || stats == null || !stats.wearable ||
            string.IsNullOrEmpty(stats.wearSlotId) || string.IsNullOrEmpty(stats.desiredWearLimb) ||
            stats.desiredWearLimb != mount.name || owner.GetWearableBySlotID(stats.wearSlotId, mount) != item) {
            if (binding != null)
                binding.Release();
            return;
        }

        var art = MpBody.CanApply(owner)
            ? SpriteReplacerPlugin.LoadedItemSprites
            : MpSkinSync.ItemSpritesForBody(owner);
        if (art == null || art.Count == 0) {
            if (binding != null)
                binding.Release();
            return;
        }

        if (binding == null)
            binding = item.gameObject.AddComponent<WearableSkinBinding>();
        binding.Bind(item, owner, mount, art);
    }

    void Bind(Item target, Body body, Limb limb, IReadOnlyDictionary<string, Sprite> sprites) {
        if (item != target || owner != body || mount != limb || itemId != target.id || !ReferenceEquals(art, sprites))
            Release();
        item = target;
        owner = body;
        mount = limb;
        itemId = target.id;
        art = sprites;
        initialized = true;
        Active.Add(this);

        var seen = new HashSet<SpriteRenderer>();
        Paint(item.GetComponent<SpriteRenderer>(), seen);
        if (item.TryGetComponent<Wearable>(out var wearable) && wearable.secondaryObjects != null) {
            foreach (var extra in wearable.secondaryObjects) {
                if (extra != null && extra.TryGetComponent<WearableExtension>(out var extension) && extension.reference == item)
                    Paint(extra.GetComponent<SpriteRenderer>(), seen);
            }
        }
        foreach (var pair in parts) {
            if (!seen.Contains(pair.Key) && pair.Value != null)
                pair.Value.Detach();
        }
        foreach (var renderer in new List<SpriteRenderer>(parts.Keys)) {
            if (!seen.Contains(renderer))
                parts.Remove(renderer);
        }
    }

    void Paint(SpriteRenderer renderer, HashSet<SpriteRenderer> seen) {
        if (!CanPaint(renderer) || !seen.Add(renderer))
            return;
        var part = SkinSpriteReplacer.Attach(renderer, art, owner, this);
        part.Apply();
        parts[renderer] = part;
    }

    internal static void RefreshBody(Body body) {
        if (body == null || body.limbs == null)
            return;
        foreach (Limb limb in body.limbs) {
            if (limb == null || limb.body != body)
                continue;
            foreach (Transform child in limb.transform) {
                if (child.TryGetComponent<Item>(out var worn))
                    Refresh(worn);
            }
        }
    }

    internal static void ReleaseBody(Body body) {
        foreach (var binding in new List<WearableSkinBinding>(Active)) {
            if (binding.owner == body)
                binding.Release();
        }
    }

    internal static void ReleaseMap(IReadOnlyDictionary<string, Sprite> sprites) {
        foreach (var binding in new List<WearableSkinBinding>(Active)) {
            if (ReferenceEquals(binding.art, sprites))
                binding.Release();
        }
    }

    void Release() {
        Active.Remove(this);
        foreach (var part in parts.Values) {
            if (part != null)
                part.Detach();
        }
        parts.Clear();
        item = null;
        owner = null;
        mount = null;
        itemId = null;
        art = null;
    }

    void OnTransformParentChanged() {
        if (art != null && !StillWorn())
            Release();
    }

    void OnEnable() {
        if (initialized)
            Refresh(GetComponent<Item>());
    }
    void OnDisable() => Release();
}

internal static class SkinWearablePatch {
    static void ItemPostfix(Item __0) => WearableSkinBinding.Refresh(__0);
    static void CreatePostfix(Wearable __instance) => WearableSkinBinding.Refresh(__instance.GetComponent<Item>());
}

internal static class SkinRigPatch {
    static void FacingPostfix(Body __instance) => SkinArt.RefreshFacing(__instance);
    static void LimbPostfix(Limb __instance) => SkinArt.RefreshRig(__instance.body);
}

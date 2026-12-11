using System;
using System.Collections.Generic;
using UnityEngine;

// Left PNGs describe the left-facing view. Mirror them once before the game mirrors its rig.
internal static class SkinArt {
    internal const string LeftSuffix = "_left";
    internal const string ItemsFolder = "Items";
    internal static readonly string[] Folders = { "Body", "Head", "WoundView", ItemsFolder };
    static readonly Dictionary<Sprite, Sprite> LeftOfRight = new();
    static readonly Dictionary<Sprite, Sprite> RightOfLeft = new();
    static readonly HashSet<Sprite> Custom = new();

    internal static bool IsLeft(string name) => name != null && name.EndsWith(LeftSuffix, StringComparison.Ordinal);
    internal static string BaseName(string name) => IsLeft(name) ? name.Substring(0, name.Length - LeftSuffix.Length) : name;
    internal static bool IsCustom(Sprite value) => !ReferenceEquals(value, null) && Custom.Contains(value);
    internal static void Track(Sprite sprite) => Custom.Add(sprite);
    internal static bool HasTwins => LeftOfRight.Count > 0;

    internal static void Link(IReadOnlyDictionary<string, Sprite> right, IReadOnlyDictionary<string, Sprite> left) {
        foreach (var pair in left) {
            if (right.TryGetValue(pair.Key, out var source) && source != null && pair.Value != null) {
                LeftOfRight[source] = pair.Value;
                RightOfLeft[pair.Value] = source;
            }
        }
    }

    internal static void Forget(Sprite sprite) {
        Custom.Remove(sprite);
        if (LeftOfRight.Remove(sprite, out var left))
            RightOfLeft.Remove(left);
        if (RightOfLeft.Remove(sprite, out var right))
            LeftOfRight.Remove(right);
    }

    internal static Sprite Right(Sprite value) =>
        value != null && RightOfLeft.TryGetValue(value, out var right) && right != null ? right : value;

    internal static Sprite ForFacing(Sprite value, Body owner) {
        if (value == null || owner == null)
            return value;
        Sprite right = Right(value);
        return !owner.isRight && LeftOfRight.TryGetValue(right, out var left) && left != null ? left : right;
    }

    internal static Limb LimbFor(SpriteRenderer renderer) => renderer.GetComponentInParent<Limb>(true);
    internal static Body BodyFor(SpriteRenderer renderer) {
        Limb limb = LimbFor(renderer);
        return limb != null ? limb.body : renderer.GetComponentInParent<Body>(true);
    }

    internal static bool IsSlotItemRenderer(SpriteRenderer renderer) =>
        renderer.GetComponentInParent<Item>(true) != null || renderer.GetComponentInParent<WearableExtension>(true) != null;

    internal static bool IsOrganic(Limb limb) => limb == null || (!limb.dismembered && !limb.prostheticInfo.hasProsthetic);

    internal static void Mirror(Texture2D texture) {
        Color32[] pixels = texture.GetPixels32();
        for (int row = 0; row < texture.height; row++)
            Array.Reverse(pixels, row * texture.width, texture.width);
        texture.SetPixels32(pixels);
        texture.Apply(false);
    }

    internal static void RefreshFacing(Body body) {
        if (body == null || !HasTwins)
            return;
        var binding = body.GetComponent<BodySkinBinding>();
        if (binding != null && binding.RefreshFacing())
            return;
        foreach (var renderer in BodyRenderers(body))
            RefreshRenderer(renderer, body);
    }

    internal static void RefreshRig(Body body) {
        if (body == null)
            return;
        foreach (var renderer in BodyRenderers(body)) {
            var replacer = renderer.GetComponent<SkinSpriteReplacer>();
            if (replacer != null && replacer.Active)
                replacer.RefreshLimb();
        }
        WearableSkinBinding.RefreshBody(body);
    }

    internal static IEnumerable<SpriteRenderer> BodyRenderers(Body body) {
        var seen = new HashSet<SpriteRenderer>();
        foreach (var renderer in body.GetComponentsInChildren<SpriteRenderer>(true)) {
            if (seen.Add(renderer) && !IsSlotItemRenderer(renderer) && BodyFor(renderer) == body)
                yield return renderer;
        }
        if (body.limbs == null)
            yield break;
        foreach (Limb limb in body.limbs) {
            if (limb == null || limb.body != body)
                continue;
            foreach (var renderer in limb.GetComponentsInChildren<SpriteRenderer>(true)) {
                if (seen.Add(renderer) && !IsSlotItemRenderer(renderer) && BodyFor(renderer) == body)
                    yield return renderer;
            }
        }
    }

    internal static void RefreshRenderer(SpriteRenderer renderer, Body body) {
        if (renderer == null)
            return;
        var replacer = renderer.GetComponent<SkinSpriteReplacer>();
        if (replacer != null && replacer.Active) {
            replacer.RefreshFacing();
        } else if (IsOrganic(LimbFor(renderer))) {
            Sprite desired = ForFacing(renderer.sprite, body);
            if (desired != renderer.sprite)
                renderer.sprite = desired;
        }
    }

    internal static bool TryDecode(byte[] data, string name, out Sprite sprite, bool enforceNetworkLimits = true) {
        sprite = null;
        if (data == null || (enforceNetworkLimits && (!MpSkinRules.EntrySizeOk(data.Length) ||
            !MpSkinRules.TryReadPngSize(data, out int width, out int height) || !MpSkinRules.TextureSizeOk(width, height))))
            return false;
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        try {
            if (!ImageConversion.LoadImage(texture, data) ||
                (enforceNetworkLimits && !MpSkinRules.TextureSizeOk(texture.width, texture.height)))
                return false;
            if (IsLeft(name))
                Mirror(texture);
            sprite = SkinImporter.CreateSourceSprite(texture, name);
            Track(sprite);
            return true;
        } finally {
            if (sprite == null)
                UnityEngine.Object.Destroy(texture);
        }
    }
}

internal static class SkinArtworkNames {
    // Final 5.5.8 editor names. A name is applied only to a vanilla worn item part.
    static readonly HashSet<string> WornNames = new(StringComparer.Ordinal) {
        "bigPack", "legpouch", "fannypack", "materialpouch", "bikeHelmet", "dustmask",
        "safetyglasses", "blindfold", "balaclava", "balaclavaMilky", "balaclavaDune",
        "latexgloves", "latexgloves2", "warmerdown", "warmerup", "warmerhand",
        "limbwrapsarm", "limbwraphandf", "limbwraphandb", "limbwrapfoot",
        "tornshirttop", "tornshirtbottom", "sneakers",
        "hoodiedown", "hoodieup", "hoodiearmup", "hoodiearmdown", "hoodiehand", "hoodiethigh",
        "bandolierup", "bandolierdown", "kneepad", "belt", "holidayhat", "holidayhatmilky", "machete",
        "autopump", "smallPack", "duffelbag", "slingbag", "waterpouch1",
        "riothelmet", "makeshifthelmet", "headlamp", "makeshiftheadlamp",
        "autozoomgoggles", "earmuffs", "scarf", "scarfline", "mercscarf", "tacticalgloves",
        "scubatorso", "scubapelvis", "scubahead", "scubaarm", "scubafoot",
        "tacticalboots", "woodsandals", "striderpeltup", "striderpeltdown",
        "striderpeltleg", "striderpelthead", "climbingclaws", "jetpack", "bellyarmor", "carapace", "traumarig",
    };

    internal static bool IsItem(string name) => !string.IsNullOrEmpty(name) && WornNames.Contains(name);
}

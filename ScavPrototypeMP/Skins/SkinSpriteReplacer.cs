using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

// name swap on the sprite setter, so a later expression keeps the skin.
public sealed class SkinSpriteReplacer : MonoBehaviour {
    public SpriteRenderer Renderer { get; private set; }
    public Sprite Original { get; private set; }
    public bool Active { get; private set; }
    public IReadOnlyDictionary<string, Sprite> Sprites { get; private set; }

    internal bool IsTail { get; private set; }
    Body _owner;
    Limb _limb;
    WearableSkinBinding _wearable;
    bool _writing;
    bool _stockKnown;
    bool _organic;
    Sprite _shown;
    SpriteMatch _tailRight, _tailLeft, _itemArt;

    public static SkinSpriteReplacer Attach(SpriteRenderer renderer,
        IReadOnlyDictionary<string, Sprite> sprites) => Attach(renderer, sprites, SkinArt.BodyFor(renderer));

    internal static SkinSpriteReplacer Attach(SpriteRenderer renderer,
        IReadOnlyDictionary<string, Sprite> sprites, Body owner, WearableSkinBinding wearable = null) {
        SkinSpriteReplacer replacer = renderer.GetComponent<SkinSpriteReplacer>();
        if (replacer == null) {
            replacer = renderer.gameObject.AddComponent<SkinSpriteReplacer>();
        }

        replacer.RememberNative(renderer.sprite);
        if (!replacer._stockKnown && renderer.sprite != null &&
            DefaultSpriteExport.TryGetStock(SkinArt.Right(renderer.sprite).name, out var stock))
            replacer.RememberNative(stock);

        replacer.Renderer = renderer;
        replacer._owner = owner;
        replacer._limb = SkinArt.LimbFor(renderer);
        replacer._organic = SkinArt.IsOrganic(replacer._limb);
        replacer._wearable = wearable;
        replacer.IsTail = wearable == null && renderer.GetComponent<TailScript>() != null;
        if (!ReferenceEquals(replacer.Sprites, sprites))
            replacer.ClearMatches();
        replacer.Sprites = sprites;
        return replacer;
    }

    public void SetSprites(IReadOnlyDictionary<string, Sprite> sprites) {
        if (!ReferenceEquals(Sprites, sprites))
            ClearMatches();
        Sprites = sprites;
        Apply();
    }

    public void Apply() {
        Active = true;
        if (Renderer == null || !_stockKnown) {
            return;
        }
        Write(Select(Original));
    }

    public void Restore() {
        Active = false;
        if (Renderer != null && _stockKnown)
            Write(Original);
        ClearMatches();
    }

    internal void Detach() {
        Restore();
        Sprites = null;
        _owner = null;
        _limb = null;
        _wearable = null;
    }

    void RememberNative(Sprite value) {
        if (SkinArt.IsCustom(value) || (value != null && ReferenceEquals(value, _shown) && value != Original))
            return;
        Original = value;
        _stockKnown = true;
    }

    internal Sprite Intercept(Sprite value) {
        if (_writing)
            return value;
        RememberNative(value);
        if (!Active)
            return value;
        _shown = Select(value);
        return _shown;
    }

    Sprite Select(Sprite value) {
        _organic = SkinArt.IsOrganic(_limb);
        if (value == null)
            return null;
        if (!_organic || (_wearable != null && !_wearable.CanPaint(Renderer)))
            return SkinArt.IsCustom(value) && _stockKnown ? Original : value;
        if (_wearable != null) {
            Sprite native = SkinArt.IsCustom(value) && _stockKnown ? Original : value;
            if (native == null)
                return null;
            return Sprites != null && Sprites.TryGetValue(native.name, out var item) && item != null
                ? _itemArt.Match(native, item, tail: false) : native;
        }

        Sprite basis = SkinArt.Right(value);
        Sprite art = Sprites != null && Sprites.TryGetValue(basis.name, out var found) && found != null ? found : basis;
        Sprite chosen = SkinArt.ForFacing(art, _owner != null ? _owner : SkinArt.BodyFor(Renderer));
        if (!IsTail || chosen == basis)
            return chosen;
        Sprite stock = _stockKnown && Original != null ? Original : basis;
        return chosen == art ? _tailRight.Match(stock, chosen, tail: true) : _tailLeft.Match(stock, chosen, tail: true);
    }

    internal void RefreshFacing() {
        if (!Active || Renderer == null || _wearable != null)
            return;
        if (IsTail) {
            Apply();
        } else if (SkinArt.IsCustom(Renderer.sprite)) {
            Body owner = _owner != null ? _owner : SkinArt.BodyFor(Renderer);
            Sprite next = SkinArt.IsOrganic(_limb) ? SkinArt.ForFacing(Renderer.sprite, owner) : Original;
            if (next != Renderer.sprite)
                Write(next);
        }
    }

    internal void RefreshLimb() {
        if (Active && Renderer != null && _organic != SkinArt.IsOrganic(_limb))
            Apply();
    }

    void Write(Sprite sprite) {
        _writing = true;
        try {
            if (Renderer.sprite != sprite)
                Renderer.sprite = sprite;
            _shown = sprite;
        } finally {
            _writing = false;
        }
    }

    void ClearMatches() {
        _tailRight.Release();
        _tailLeft.Release();
        _itemArt.Release();
    }

    void OnDestroy() => Restore();

    struct SpriteMatch {
        Sprite stock, source, matched;
        Texture2D padding;

        internal Sprite Match(Sprite stockSprite, Sprite art, bool tail) {
            if (stock == stockSprite && source == art && matched != null)
                return matched;
            Release();
            stock = stockSprite;
            source = art;
            if (tail) {
                matched = SkinTailAlignment.Align(stock, source, out padding);
            } else {
                Vector2 pivot = stock.rect.width > 0 && stock.rect.height > 0
                    ? new Vector2(stock.pivot.x / stock.rect.width, stock.pivot.y / stock.rect.height)
                    : Vector2.one * 0.5f;
                matched = Sprite.Create(source.texture, source.rect, pivot, stock.pixelsPerUnit);
                matched.name = source.name;
            }
            if (matched != null && matched != stock && matched != source)
                SkinArt.Track(matched);
            return matched != null ? matched : stock;
        }

        internal void Release() {
            if (!ReferenceEquals(matched, null) && !ReferenceEquals(matched, stock) && !ReferenceEquals(matched, source)) {
                SkinArt.Forget(matched);
                if (matched != null)
                    Destroy(matched);
            }
            if (padding != null)
                Destroy(padding);
            stock = source = matched = null;
            padding = null;
        }
    }
}

[HarmonyPatch(typeof(SpriteRenderer), nameof(SpriteRenderer.sprite), MethodType.Setter)]
internal static class SkinSpritePatch {
    private static void Prefix(SpriteRenderer __instance, ref Sprite value) {
        DefaultSpriteExport.Capture(value);

        SkinSpriteReplacer replacer = __instance.GetComponent<SkinSpriteReplacer>();
        if (replacer != null && replacer.Renderer == __instance && replacer.Active) {
            value = replacer.Intercept(value);
            return;
        }
        if (SkinArt.HasTwins && SkinArt.IsCustom(value) && !SkinArt.IsSlotItemRenderer(__instance) &&
            SkinArt.IsOrganic(SkinArt.LimbFor(__instance)))
            value = SkinArt.ForFacing(value, SkinArt.BodyFor(__instance));
    }
}

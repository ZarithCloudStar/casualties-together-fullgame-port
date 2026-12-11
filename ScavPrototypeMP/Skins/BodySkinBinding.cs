using System.Collections.Generic;
using UnityEngine;

// the local body gets the active slot. remotes wait for a synced skin.
public sealed class BodySkinBinding : MonoBehaviour {
    private readonly List<SkinSpriteReplacer> _replacers = new List<SkinSpriteReplacer>();
    private readonly List<SpriteRenderer> _renderers = new List<SpriteRenderer>();
    private readonly HashSet<SpriteRenderer> _liveRenderers = new HashSet<SpriteRenderer>();
    private IReadOnlyDictionary<string, Sprite> _sprites;
    private IReadOnlyDictionary<string, Sprite> _package;
    private FacialExpression _remoteFace;

    internal string SetName { get; private set; }

    internal bool RefreshRemote(Body body, IReadOnlyDictionary<string, Sprite> package, string name,
        FacialExpression face, bool faceInitialized) {
        if (!ReferenceEquals(_package, package) || _sprites == null || SetName != (name ?? ""))
            return false;

        _liveRenderers.Clear();
        foreach (var renderer in SkinArt.BodyRenderers(body)) {
            if (renderer != null) _liveRenderers.Add(renderer);
        }

        int removed = 0, added = 0;
        for (int i = _renderers.Count - 1; i >= 0; i--) {
            var renderer = _renderers[i];
            var replacer = _replacers[i];
            if (renderer != null && replacer != null && replacer.Active &&
                ReferenceEquals(replacer.Sprites, _sprites) && _liveRenderers.Remove(renderer))
                continue;
            if (replacer != null && ReferenceEquals(replacer.Sprites, _sprites)) replacer.Detach();
            _renderers.RemoveAt(i);
            _replacers.RemoveAt(i);
            removed++;
        }
        foreach (var renderer in _liveRenderers) {
            var replacer = SkinSpriteReplacer.Attach(renderer, _sprites, body);
            replacer.Apply();
            _renderers.Add(renderer);
            _replacers.Add(replacer);
            added++;
        }
        _liveRenderers.Clear();

        bool faceChanged = face != _remoteFace || faceInitialized;
        _remoteFace = face;
        if (faceChanged && face != null) SpriteReplacerPlugin.ApplyReplacementToFace(face, _sprites);
        if (added != 0 || removed != 0 || faceChanged) {
            SkinTrace.Event("bind-update", $"set={SetName} added={added} removed={removed} face={faceChanged} " + SkinTrace.BodyState(body));
            WoundViewIntegration.RefreshForBody(body);
            WearableSkinBinding.RefreshBody(body);
        }
        return true;
    }

    internal void Bind(Body body, IReadOnlyDictionary<string, Sprite> sprites, string setName) => Bind(body, sprites, setName, sprites);

    internal void Bind(Body body, IReadOnlyDictionary<string, Sprite> sprites, string setName,
        IReadOnlyDictionary<string, Sprite> package, FacialExpression remoteFace = null) {
        if (body == null) {
            return;
        }

        _package = package ?? sprites;
        _remoteFace = remoteFace;
        SetName = setName ?? "";
        if (!MpBody.CanApply(body) && SkinTrace.UsesLocalSprites(sprites))
            SkinTrace.Problem("bind-local-onto-remote " + body.GetInstanceID(), "set=" + SetName
                + " net=" + MpBody.GetNetworkIdForBody(body) + " " + SkinTrace.BodyState(body));

        _renderers.Clear();
        foreach (SpriteRenderer renderer in SkinArt.BodyRenderers(body)) {
            // A destroyed limb leaves a null in the enumerator. Counting it made
            // MatchesRemote compare N renderers with N-1 replacers forever, so the
            // same remote skin was fully rebound on every retry.
            if (renderer != null)
                _renderers.Add(renderer);
        }

        _sprites = sprites;
        SkinTrace.Event("bind", "set=" + SetName
            + " renderers=" + _renderers.Count
            + " " + SkinTrace.BodyState(body)
            + " " + SkinTrace.SlotSummary(SetName, sprites, body.charType));
        Apply();
        SkinTrace.NoteDefaultLeak("bind", body);
    }

    internal void Apply() {
        foreach (SkinSpriteReplacer replacer in _replacers) {
            if (replacer != null) {
                replacer.Detach();
            }
        }
        _replacers.Clear();

        if (_sprites == null) {
            return;
        }

        int replaced = 0;
        int missed = 0;
        System.Text.StringBuilder missedNames = new System.Text.StringBuilder();
        Body body = GetComponent<Body>();
        foreach (SpriteRenderer renderer in _renderers) {
            if (renderer == null) {
                continue;
            }

            string before = renderer.sprite != null ? renderer.sprite.name : "";
            SkinSpriteReplacer replacer = SkinSpriteReplacer.Attach(renderer, _sprites, body);
            replacer.Apply();
            _replacers.Add(replacer);
            string after = renderer.sprite != null ? renderer.sprite.name : "-";
            bool hit = _sprites.ContainsKey(before) || after != before;
            if (hit) {
                replaced++;
            } else if (missed < 8) {
                missed++;
                if (missedNames.Length > 0) {
                    missedNames.Append(',');
                }
                missedNames.Append(before);
            } else {
                missed++;
            }
        }

        string audit = SkinTrace.RendererAudit(body, replaced, missed, missedNames.ToString());
        int bodyId = body != null ? body.GetInstanceID() : 0;
        SkinTrace.Problem("bind-result " + bodyId, "set=" + SetName + " " + audit
            + " " + SkinTrace.BodyState(body));
    }

    internal bool RefreshFacing() {
        if (_sprites == null)
            return false;
        Body body = GetComponent<Body>();
        foreach (SpriteRenderer renderer in _renderers)
            SkinArt.RefreshRenderer(renderer, body);
        return true;
    }

    internal void Reset() {
        foreach (SkinSpriteReplacer replacer in _replacers) {
            if (replacer == null) {
                continue;
            }

            replacer.Detach();
        }
        _replacers.Clear();
        _renderers.Clear();
        _sprites = null;
        _package = null;
        _remoteFace = null;
    }

    private void OnDestroy() => Reset();
}

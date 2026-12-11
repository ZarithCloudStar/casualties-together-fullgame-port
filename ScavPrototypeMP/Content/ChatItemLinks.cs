using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using CasualtiesTogetherUtils;
using HarmonyLib;
using Together.UI.P6;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Together;

// Existing chat string payload, with a bounded catalog ID and an optional versioned instance ID.
internal static class ChatItemLinks {
    const string Prefix = "[item:";
    const int MaxId = 40;
    const int MaxLinks = 3;
    const int MaxToken = 64;
    const string IconSpace = "\u2002\u2002";

    internal readonly struct Link {
        internal readonly string Id;
        readonly ushort Instance;
        readonly uint Version;

        internal Link(string id, ushort instance, uint version) {
            Id = id;
            Instance = instance;
            Version = version;
        }

        internal Item LiveItem() {
            if (Instance == 0 || !Net.IsRunning ||
                !ItemSync.TryGetItemSyncInfo((knetid)Instance, out var sync) ||
                sync == null || sync.ItemUnavailable || sync.Version != Version || sync.item == null || sync.item.id != Id)
                return null;
            return sync.item;
        }

        internal ItemInfo Catalog() => Item.GlobalItems != null && Item.GlobalItems.TryGetValue(Id, out var item) ? item : null;
        internal ItemInfo TooltipInfo() => Instance == 0 || LiveItem() != null ? Catalog() : null;
    }
    internal readonly struct Span {
        internal readonly Link Link;
        internal readonly int Start, Length;
        internal readonly bool Icon;

        internal Span(Link link, int start, int length, bool icon) {
            Link = link;
            Start = start;
            Length = length;
            Icon = icon;
        }
    }

    static readonly List<Rect> previousTargets = new();
    static int targetFrame = -1;
    static Link? tooltip;
    static Rect tooltipAnchor;
    static GUIStyle tooltipStyle;
    static int insertedFrame = -1;
    static int insertedButton = -1;

    internal static bool CanInteract => Net.IsRunning && !Con.IsConsoleOpen() && !P6Screens.OwnsInput &&
        !UIMainMenu.IsOpen() && !HostTransferUI.IsModalOpen && !ReturnToSingleplayerUI.IsOpen;

    internal static void Reset() {
        tooltip = null;
        previousTargets.Clear();
        targetFrame = -1;
        insertedFrame = insertedButton = -1;
    }

    internal static bool BlocksDrag() {
        if (!CanInteract || targetFrame < Time.frameCount - 1)
            return false;
        Vector2 mouse = UIBullshit.GetCursorPosInGUI();
        foreach (Rect target in previousTargets) {
            if (target.Contains(mouse))
                return true;
        }
        return false;
    }

    internal static void BeginGui() {
        if (Event.current.type == EventType.Repaint) {
            previousTargets.Clear();
            targetFrame = Time.frameCount;
        }
        if (Event.current.rawType == EventType.MouseDown ||
            (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape))
            tooltip = null;
    }

    internal static void TrackTarget(Rect rect) {
        if (Event.current.type == EventType.Repaint && CanInteract)
            previousTargets.Add(GUIUtility.GUIToScreenRect(rect));
    }

    internal static void CaptureItemClick(PlayerCamera camera) {
        if (insertedButton >= 0 && !Input.GetMouseButton(insertedButton))
            insertedButton = -1;
        if (!(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            return;
        int button = LinkButton(Input.GetMouseButtonDown(0), Input.GetMouseButtonDown(1), Chat.HasDraftFocus);
        if (button < 0 || PlayerRadial.IsOpen || PlayerRadial.BlocksAttack ||
            !Chat.CanInsertItemLink || BlocksDrag() || camera != PlayerCamera.main ||
            camera.body == null || !camera.body.conscious || camera.dragItem != null || UIInGame.SpectatorModeActive ||
            PauseHandler.paused || LiquidTransfer.instance != null || MinigameBase.main?.currentMinigame != null ||
            EventSystem.current == null)
            return;

        Item item = ItemUnderCursor(camera.body, UIUtil.GetEventSystemRaycastResults());
        if (item != null && Chat.TryInsertItemLink(item)) {
            insertedFrame = Time.frameCount;
            insertedButton = button;
        }
    }

    internal static int LinkButton(bool leftDown, bool rightDown, bool hasDraftFocus) =>
        leftDown ? 0 : rightDown && hasDraftFocus ? 1 : -1;

    internal static bool ConsumedPress(KeyCode key) => insertedFrame == Time.frameCount && CapturedButton(key);
    internal static bool CapturedButton(KeyCode key) =>
        insertedButton >= 0 && key == (KeyCode)((int)KeyCode.Mouse0 + insertedButton) &&
        Input.GetMouseButton(insertedButton);

    static Item ItemUnderCursor(Body body, List<RaycastResult> hits) {
        // Follow the game's pickup order, including the inventory radial, item labels and containers.
        foreach (RaycastResult hit in hits) {
            if (hit.gameObject.TryGetComponent<ItemLabel>(out var label))
                return label.refItem;
            if (hit.gameObject.TryGetComponent<InvButton>(out var slot) && slot.Overlaps(hits))
                return slot.GetItem();
        }
        if (Camera.main == null || UIUtil.IsPointerOverUIElement(hits))
            return null;
        Vector2 world = Camera.main.ScreenToWorldPoint(Input.mousePosition);
        Collider2D collider = Physics2D.OverlapPoint(world, LayerMask.GetMask("Item"));
        Item item = collider != null ? collider.GetComponent<Item>() : null;
        return item != null && ItemSync.CheckIfBodyReachThisItem(item, body) ? item : null;
    }

    static bool IdOk(string id) {
        if (string.IsNullOrEmpty(id) || id.Length > MaxId)
            return false;
        foreach (char c in id) {
            if (c is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-'))
                return false;
        }
        return true;
    }

    static bool Read(string value, out Link link) {
        link = default;
        int hash = value.IndexOf('#');
        string id = hash < 0 ? value : value.Substring(0, hash);
        if (!IdOk(id))
            return false;
        if (hash < 0) {
            link = new Link(id, 0, 0);
            return true;
        }
        int dot = value.IndexOf('.', hash + 1);
        if (dot == -1 ||
            !ushort.TryParse(value.AsSpan(hash + 1, dot - hash - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var instance) ||
            instance == 0 ||
            !uint.TryParse(value.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            return false;
        link = new Link(id, instance, version);
        return true;
    }

    static List<Span> Parse(string text) {
        if (string.IsNullOrEmpty(text) || text.Length > Chat.MAX_MESSAGE_LENGTH)
            return null;
        List<Span> links = null;
        for (int index = 0; index < text.Length;) {
            int from = text.IndexOf(Prefix, index, StringComparison.Ordinal);
            if (from < 0)
                break;
            index = from + Prefix.Length;
            int close = text.IndexOf(']', index, Math.Min(text.Length - index, MaxToken - Prefix.Length));
            if (close < 0 || !Read(text.Substring(index, close - index), out var link))
                continue;
            links ??= new List<Span>(MaxLinks);
            links.Add(new Span(link, from, close + 1 - from, false));
            index = close + 1;
            if (links.Count == MaxLinks)
                break;
        }
        return links;
    }

    internal static string Mask(string text, out List<Span> links) {
        links = Parse(text);
        if (links == null)
            return text;
        var masked = new StringBuilder(text);
        foreach (var span in links) {
            for (int i = span.Start; i < span.Start + span.Length; i++)
                masked[i] = ' ';
        }
        return masked.ToString();
    }

    internal static string Restore(string original, string distorted, List<Span> links) {
        // Out-of-range hearing removes the whole message.
        if (links == null || distorted.Length != original.Length)
            return distorted;
        var restored = new StringBuilder(distorted);
        foreach (var span in links) {
            for (int i = span.Start; i < span.Start + span.Length; i++)
                restored[i] = original[i];
        }
        return restored.ToString();
    }

    internal static string Render(string text, out List<Span> layout, bool addIcons = false) {
        layout = Parse(text);
        if (layout == null)
            return text;
        var display = new StringBuilder();
        int from = 0;
        for (int i = 0; i < layout.Count; i++) {
            var span = layout[i];
            display.Append(text, from, span.Start - from);
            int start = display.Length;
            bool icon = addIcons && GetIcon(span.Link) != null;
            string name = SessionLog.OneLine(span.Link.Catalog()?.fullName ?? span.Link.Id);
            if (name.Length > 52)
                name = name.Substring(0, 51) + "…";
            display.Append('[');
            if (icon)
                display.Append(IconSpace);
            display.Append(name).Append(']');
            from = span.Start + span.Length;
            layout[i] = new Span(span.Link, start, display.Length - start, icon);
        }
        return display.Append(text, from, text.Length - from).ToString();
    }

    static Sprite GetIcon(Link link) {
        Item live = link.LiveItem();
        if (live == null || !live.TryGetComponent<SpriteRenderer>(out var renderer))
            return null;
        Sprite icon = renderer.sprite;
        return icon != null && (!icon.packed || icon.packingMode == SpritePackingMode.Rectangle) ? icon : null;
    }

    internal static void DrawLinks(Rect label, Rect clip, GUIContent text, GUIStyle style, List<Span> layout) {
        if (layout == null || !CanInteract ||
            Event.current.type is not (EventType.Repaint or EventType.MouseDown))
            return;
        foreach (var span in layout) {
            if (span.Link.TooltipInfo() == null)
                continue;
            int first = span.Start;
            int end = first + span.Length;
            var left = style.GetCursorPixelPosition(label, text, first);
            var right = style.GetCursorPixelPosition(label, text, end);
            if (Mathf.Approximately(left.y, right.y)) {
                DrawHit(clip, left, right.x, style.lineHeight, span.Link);
            } else {
                Vector2 lineStart = left;
                Vector2 previous = left;
                for (int at = first + 1; at <= end; at++) {
                    var point = style.GetCursorPixelPosition(label, text, at);
                    if (!Mathf.Approximately(point.y, previous.y)) {
                        // The cursor after the last character can already be on the next line.
                        float lastWidth = style.CalcSize(new GUIContent(text.text.Substring(at - 1, 1))).x;
                        DrawHit(clip, lineStart, previous.x + lastWidth, style.lineHeight, span.Link);
                        lineStart = point;
                    }
                    previous = point;
                }
                DrawHit(clip, lineStart, right.x, style.lineHeight, span.Link);
            }
            if (span.Icon && Event.current.type == EventType.Repaint && GetIcon(span.Link) is Sprite icon && clip.Contains(left)) {
                var origin = style.GetCursorPixelPosition(label, text, first + 1);
                var slot = new Rect(origin.x, origin.y, style.lineHeight, style.lineHeight);
                if (clip.Contains(slot.min) && clip.Contains(slot.max))
                    DrawIcon(slot, icon);
            }
        }
    }

    static void DrawHit(Rect clip, Vector2 left, float right, float height, Link link) {
        Rect hit = Rect.MinMaxRect(Mathf.Max(left.x, clip.xMin), Mathf.Max(left.y, clip.yMin),
            Mathf.Min(right, clip.xMax), Mathf.Min(left.y + height, clip.yMax));
        if (hit.width <= 0 || hit.height <= 0)
            return;
        TrackTarget(hit);
        if (!hit.Contains(Event.current.mousePosition))
            return;
        if (Event.current.type == EventType.MouseDown && Event.current.button == 0) {
            tooltip = link;
            tooltipAnchor = GUIUtility.GUIToScreenRect(hit);
            Event.current.Use();
        } else if (Event.current.type == EventType.Repaint) {
            GUI.DrawTexture(new Rect(hit.x, hit.yMax - 1f, hit.width, 1f), Texture2D.whiteTexture);
        }
    }

    static void DrawIcon(Rect slot, Sprite icon) {
        Rect pixels = icon.textureRect;
        Texture2D texture = icon.texture;
        if (texture == null || pixels.width <= 0f || pixels.height <= 0f)
            return;
        float scale = Mathf.Min(slot.width / pixels.width, slot.height / pixels.height);
        Vector2 size = pixels.size * scale;
        GUI.DrawTextureWithTexCoords(new Rect(slot.center - size * 0.5f, size), texture,
            new Rect(pixels.x / texture.width, pixels.y / texture.height, pixels.width / texture.width, pixels.height / texture.height));
    }

    internal static void DrawTooltip(GUIStyle chatStyle) {
        if (!CanInteract || tooltip is not Link link || link.TooltipInfo() is not ItemInfo data) {
            tooltip = null;
            return;
        }
        if (Event.current.type != EventType.Repaint)
            return;
        tooltipStyle ??= new GUIStyle(GUI.skin.label) {
            alignment = TextAnchor.UpperLeft,
            wordWrap = true,
            richText = true,
            clipping = TextClipping.Clip,
        };
        tooltipStyle.font = chatStyle.font;
        tooltipStyle.fontSize = chatStyle.fontSize;
        float pad = Mathf.Max(4f, UIBullshit.uiBlockNanoBorderSize);
        float width = Mathf.Min(360f * UIBullshit.uiScale, Screen.width * 0.45f);
        var text = new GUIContent(data.fullName + "\n" + data.description + "\n[" + link.Id + "]");
        float height = Mathf.Min(Screen.height * 0.65f, tooltipStyle.CalcHeight(text, Mathf.Max(1f, width - 2f * pad)) + 2f * pad);
        var box = new Rect(Mathf.Clamp(tooltipAnchor.x, 0f, Screen.width - width),
            Mathf.Clamp(tooltipAnchor.y - height - pad, 0f, Screen.height - height), width, height);
        UIBullshit._GUI_9SlicePanel(box, 1, 0.95f, false, UIBullshit.unscaled_uiBlockNano);
        GUI.Label(new Rect(box.x + pad, box.y + pad, box.width - 2f * pad, box.height - 2f * pad), text, tooltipStyle);
    }

    internal static bool TryToken(Item item, out string token) {
        token = null;
        if (item == null || !IdOk(item.id))
            return false;
        if (ItemSync.TryGetSyncInfo(item, out var sync) && sync != null && !sync.ItemUnavailable && sync.syncId.id != 0) {
            token = FormattableString.Invariant($"[item:{item.id}#{sync.syncId.id}.{sync.Version}]");
        } else {
            token = $"[item:{item.id}]";
        }
        return true;
    }
}

[HarmonyPatch(typeof(PlayerCamera), "Update")]
internal static class ChatItemLinkPointerPatch {
    // HandleInput is skipped while typing. Capture before either attacks or item dragging runs.
    static void Prefix(PlayerCamera __instance) => ChatItemLinks.CaptureItemClick(__instance);
}

[HarmonyPatch(typeof(PlayerCamera), "HandleAttacks")]
internal static class ChatItemLinkAttackPatch {
    static bool Prefix() => !ChatItemLinks.CapturedButton(KeyBinds.GetBind("attack"));
}

[HarmonyPatch(typeof(PlayerCamera), "HandleStartDragging")]
internal static class ChatItemLinkDragPatch {
    static bool Prefix() => !ChatItemLinks.ConsumedPress(KeyBinds.GetBind("iteminteract"));
}

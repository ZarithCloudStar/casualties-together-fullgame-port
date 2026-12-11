#if FULLGAME
using BepInEx.Configuration;
using CUCoreLib.Helpers;
using HarmonyLib;
using TMPro;
using Together.UI.P6;
using CasualtiesTogetherUtils;
using System;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Together;

// Wedge ring that replaced the player interaction grid. Slices keep the old action rules.
public class PlayerRadial {
    const string Layout = "PlayerRadial.cclui.json";
    const float ScreenMargin = 210f;

    static readonly string[] Slices = {
        "wounds", "inventory", "feed", "hug", "carry", "piggyback", "push", "pat", "profile", "trust"
    };

    static readonly PlayerRadial Host = new PlayerRadial();
    static readonly FieldInfo EscapeFrame = AccessTools.Field(typeof(CUCoreUI), "lastEscapeFrame");
    static ConfigEntry<bool> enabled;
    static CUCoreUIScreen _screen;
    static Sprite _hover;
    static int _actedFrame = -1;
    static int _openFrame = -1;
    static int _deniedFrame = -1;
    internal static int ClosedFrame = -1;
    static bool _closing;
    // freeze menu at the body spot from Open; don't chase net jitter afterward
    static Vector3 _pinWorld;
    static bool _pinned;

    public static bool PointerOver => !_closing && WedgeSlice.Pointed != null;
    internal static bool IsOpen => _screen?.IsOpen == true;
    internal static bool WantsOverlay => enabled?.Value == true;
    static int leftPress = -1;
    static int consumedItemPress = -1;

    [CTPostInit]
    static void Register() {
        enabled = Plugin.main.Config.Bind("P6 UI", "UsePlayerRadial", true,
            "Use the player interaction radial. Set false to use the legacy grid.");
        Multiplayer.OnSceneChangeOrWorldStartGenerate += () => {
            if (IsOpen) {
                UIInGame.StopPlayerInteractionMenu();
                FinishClose();
            }
        };
    }

    public static void Open() {
        NetBody target = UIInGame.interaction_menu_target_body;
        if (!WantsOverlay || target == null || target.body == null || Net.IsDedicatedServer ||
            EventSystem.current == null || P6Screens.OwnsInput)
            return;
        if (OpenOverlay()) {
            Place(target, capture: true);
            Refresh();
        }
    }

    internal static bool OpenOverlay() {
        FinishClose();
        if (CuCoreRuntime.Assembly != typeof(CUCoreUI).Assembly)
            return false;
        foreach (CUCoreUIScreen screen in CUCoreUI.OpenScreens)
            if (screen.IsOpen)
                return false;

        string json = LoadLayout();
        if (json == null)
            return false;
        try {
            _screen = CUCoreUI.Open(json, Host);
            if (!IsOpen || GetObject("radial") is not GameObject radial ||
                _screen.Get<Image>("hub")?.sprite == null || _screen.Get<Image>("pointer")?.sprite == null ||
                !EnsureHover()) {
                FinishClose();
                return false;
            }
            _closing = false;
            _openFrame = Time.frameCount;
            var opened = _screen;
            _screen.Closed += () => OnClosed(opened);
            var name = opened.Get<TMP_Text>("name");
            if (name != null)
                name.richText = false;
            foreach (string id in Slices) {
                if (!Arm(id)) {
                    FinishClose();
                    return false;
                }
            }
            RadialPop pop = radial.GetComponent<RadialPop>() ?? radial.AddComponent<RadialPop>();
            pop.Setup(Slices, GetObject);
            return true;
        } catch (Exception e) {
            log.warn("Could not open player radial: " + e.GetBaseException().Message);
            FinishClose();
            return false;
        }
    }

    internal static void UiSound(string clip, float volume = 1f, float pitch = 1f) {
        Sound.Play(clip, Vector2.zero, twoDimensional: true, pitchShift: false, null, volume, pitch, noReverb: true, ignoreMixer: true);
    }

    public static void Close() {
        if (_screen == null || _closing)
            return;
        ClosedFrame = Time.frameCount;
        GameObject radial = GetObject("radial");
        RadialPop pop = radial != null ? radial.GetComponent<RadialPop>() : null;
        if (pop == null) {
            FinishClose();
            return;
        }
        _closing = true;
        pop.Closing = true;
        WedgeSlice.Hovered = null;
        WedgeSlice.Queued = null;
        WedgeSlice.Pointed = null;
        CanvasGroup group = radial.GetComponent<CanvasGroup>();
        if (group == null)
            group = radial.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        group.interactable = false;
        RadialPop.Ready = false;
    }

    internal static void FinishClose() {
        _pinned = false;
        UIInGame.interaction_menu_target_pos = Vector2.zero;
        if (_screen == null)
            return;
        CUCoreUIScreen screen = _screen;
        _screen = null;
        _closing = false;
        WedgeSlice.Hovered = null;
        WedgeSlice.Queued = null;
        WedgeSlice.Pointed = null;
        RadialPop.Ready = false;
        if (screen.Root != null)
            screen.Root.SetActive(false);
        screen.Close();
    }

    internal static bool CloseForEscape() {
        if (!IsOpen || _closing)
            return false;
        EscapeFrame?.SetValue(null, Time.frameCount);
        UIInGame.StopPlayerInteractionMenu();
        return true;
    }

    public static void Tick() {
        if (!IsOpen || _closing)
            return;
        NetBody target = UIInGame.interaction_menu_target_body;
        if (!WantsOverlay || target == null || target.body == null || !Net.IsConnected ||
            Con.IsConsoleOpen() || Con._DEV_HIDEHUD || Chat.HasDraftFocus || UIMainMenu.IsOpen() ||
            PauseHandler.paused || UIInGame.SpectatorModeActive || P6Screens.OwnsInput) {
            UIInGame.StopPlayerInteractionMenu();
            return;
        }
        UIInGame.interaction_menu_focused = PointerOver;
        Place(target);
        Refresh();
        if (WedgeSlice.Queued == "wounds") {
            WedgeSlice.Queued = null;
            Host.OnWounds();
            return;
        }
        RightMouse();
    }

    static void OnClosed(CUCoreUIScreen screen) {
        if (screen != _screen)
            return;
        _screen = null;
        _pinned = _closing = false;
        ClosedFrame = Time.frameCount;
        RadialPop.Ready = false;
        WedgeSlice.Hovered = null;
        WedgeSlice.Queued = null;
        WedgeSlice.Pointed = null;
        UIInGame.StopPlayerInteractionMenu();
    }

    static void Place(NetBody target, bool capture = false) {
        GameObject radial = GetObject("radial");
        if (radial == null || Camera.main == null)
            return;
        if (capture || !_pinned) {
            Vector3 world = target.body.transform.position;
            Collider2D col = target.body.GetComponent<Collider2D>();
            if (col != null)
                world = col.bounds.center;
            _pinWorld = world;
            _pinned = true;
            UIInGame.interaction_menu_target_pos = world;
        }
        Vector2 screen = Camera.main.WorldToScreenPoint(_pinWorld);
        RectTransform rect = radial.GetComponent<RectTransform>();
        RectTransform parent = rect.parent as RectTransform;
        if (parent == null)
            return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screen, null, out Vector2 local))
            return;
        Rect area = parent.rect;
        float x = Mathf.Max(0f, area.width * 0.5f - ScreenMargin);
        float y = Mathf.Max(0f, area.height * 0.5f - ScreenMargin);
        rect.anchoredPosition = new Vector2(Mathf.Clamp(local.x, -x, x), Mathf.Clamp(local.y, -y, y));
    }

    static void Refresh() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (target == null || target.body == null || me == null)
            return;
        SetText("name", (target.IsPlayer ? target.playerName : target.bodyName) ?? "");
        SetText("idline", string.Format(Lang.Get("p6_ui_player-radial.id"),
            target.IsPlayer && target.plr != null ? target.plr.playerId.ToString() : target.netId.ToString()));

        Item drag = PlayerCamera.main != null ? PlayerCamera.main.dragItem : null;
        Item offered = drag ?? me.body?.GetItem(me.body.handSlot);
        bool carried = target.piggybacking_on == me.netBody || target.carrying_person == me.netBody;
        bool alive = target.body.alive;
        bool conscious = target.body.conscious;
        bool player = PlayerProfilePanel.IsAvailable(target.plr);

        bool canGive = drag != null;
        bool canInventory = Multiplayer.rules.NoInventoryLock || !conscious || canGive;
        bool duneFeed = OffersBite(me, target, offered);
        bool canBite = duneFeed && Allowed(me, target, ConsentAction.Bite);
        bool canFeed = !duneFeed && ClientMain.CanOfferItem(target, offered) &&
            ItemSync.TryGetSyncInfo(offered, out _) &&
            TrustPermissions.Permit(me, target.plr, TrustPermissions.ForOfferedItem(offered), alert: false);
        bool canHug = CanComfort(target, me) && Allowed(me, target, ConsentAction.Hug);
        bool canPat = CanComfort(target, me) && Allowed(me, target, ConsentAction.Pat);
        bool canCarry = Multiplayer.rules.AllowPiggyback && target.CanBeCarriedBySomeone() && !carried &&
            !EndingFlow.DuringEscape && Allowed(me, target, ConsentAction.Pickup);
        bool canPiggy = Multiplayer.rules.AllowPiggyback && target.IsPiggybackable() && target.body.overEncumberance < 0.5f &&
            !carried && Allowed(me, target.GetPiggybackStackTop(), ConsentAction.Pickup);
        bool canPush = Multiplayer.rules.AllowPush && me.netBody != null && me.netBody.CanPush(target) &&
            Allowed(me, target, ConsentAction.Push);
        bool showProfile = player;
        bool showTrust = showProfile && !target.plr.IsLocal && TrustList.IdFor(target.plr) != null;
        bool trusted = showTrust && TrustList.Entries.TryGetValue(TrustList.IdFor(target.plr), out var level) &&
            level == TrustLevel.Trusted;

        Slice("wounds", true, Lang.Get("plrint_woundview"), Lang.Get("plrint_woundview_tooltip"));
        Slice("inventory", canInventory, canGive ? Lang.Get("plrint_give") : Lang.Get("plrint_inventory"), canGive ? "" : Lang.Get(canInventory ? "plrint_inv_allowed" : "plrint_inv_no"));
        if (duneFeed)
            Slice("feed", canBite, Lang.Get("plrint_feed_on"), Lang.Get(canBite ? "plrint_feed_on_tooltip" : "plr_dead"));
        else
            Slice("feed", canFeed, FeedLabel(offered, canFeed), Lang.Get(!alive ? "plr_dead" : (canFeed ? "plrint_feed_item" : "plrint_drag_item_here")));
        Slice("hug", canHug, Lang.Get("plrint_hug"), Lang.Get("plrint_hug_tooltip"));
        Slice("carry", canCarry, Lang.Get("plrint_carry"), Lang.Get(canCarry ? "plrint_carry_allow" : "plrint_carry_no"));
        Slice("piggyback", canPiggy, Lang.Get("plrint_piggyback"), Lang.Get(canPiggy ? "plrint_piggyback_allow" : "plrint_piggyback_no"));
        Slice("push", canPush, Lang.Get("plrint_push"), Lang.Get("plrint_push_tooltip"));
        Slice("pat", canPat, Lang.Get("plrint_pat"), Lang.Get("plrint_pat_tooltip"));
        Show("profile", showProfile);
        Show("profileLabel", showProfile);
        if (showProfile)
            Slice("profile", true, PlayerProfilePanel.Label, "");
        Show("trust", showTrust);
        Show("trustLabel", showTrust);
        if (showTrust)
            Slice("trust", true, Lang.Get(trusted ? "plrint_untrust" : "plrint_trust"), "");
    }

    static string FeedLabel(Item drag, bool canFeed) {
        if (!canFeed || drag == null)
            return Lang.Get("plrint_useitem");
        if (drag.Stats.wearable)
            return Lang.Get("plrint_useitem_wearable");
        if (drag.IsEdible())
            return Lang.Get("plrint_useitem_food");
        if (drag.Stats.category == "water")
            return Lang.Get("plrint_useitem_water");
        return Lang.Get("plrint_useitem");
    }

    static void Slice(string id, bool enabled, string label, string tip) {
        SetInteractable(id, enabled);
        SetText(id + "Label", (label ?? "").Replace('\n', ' '));
        GameObject go = GetObject(id);
        if (go == null)
            return;
        // We don't want to hardcode it in PlayerRadial.cclui.json for localization purposes :)
        UITooltip tooltip = go.GetComponent<UITooltip>() ?? go.AddComponent<UITooltip>();
        tooltip.skipLocale = true;
        tooltip.tipName = tip ?? "";
        tooltip.tipDesc = "";
    }

    static void RightMouse() {
        if (_closing || Time.frameCount == _openFrame)
            return;
        KeyCode key = KeyBinds.GetBind("iteminteract");
        if (Input.GetKeyDown(key)) {
            consumedItemPress = Time.frameCount;
            UIInGame.StopPlayerInteractionMenu();
            return;
        }
        if (Input.GetKeyUp(key) && RadialPop.Ready && WedgeSlice.Pointed is string pointed)
            Activate(pointed);
    }

    internal static bool BlocksItemGesture() {
        KeyCode key = KeyBinds.GetBind("iteminteract");
        if (Input.GetKeyDown(key) && consumedItemPress != Time.frameCount)
            consumedItemPress = -1;
        if (consumedItemPress >= 0 && Input.GetKeyUp(key)) {
            consumedItemPress = -1;
            return true;
        }
        return (IsOpen && Input.GetKeyDown(key)) ||
            ((IsOpen || ClosedFrame == Time.frameCount) && Input.GetKeyUp(key) &&
                (PlayerCamera.main?.dragItem == null || (RadialPop.Ready && PointerOver)));
    }

    internal static bool BlocksAttack {
        get {
            if (!Input.GetMouseButton(0) || (Input.GetMouseButtonDown(0) && leftPress != Time.frameCount))
                leftPress = -1;
            return leftPress >= 0 && KeyBinds.GetBind("attack") == KeyCode.Mouse0;
        }
    }

    internal static void DismissOutsideClick() {
        if (_closing || Time.frameCount == _openFrame || !Input.GetMouseButtonDown(0))
            return;
        leftPress = Time.frameCount;
        Vector2 cursor = Input.mousePosition;
        var hub = _screen.Get<Image>("hub").rectTransform;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(hub, cursor, null, out var local) &&
            local.sqrMagnitude <= hub.rect.width * hub.rect.width * 0.25f)
            return;
        foreach (string id in Slices) {
            if (GetObject(id) is GameObject wedge && wedge.activeInHierarchy &&
                wedge.TryGetComponent<WedgeSlice>(out var slice) && slice.IsRaycastLocationValid(cursor, null))
                return;
        }
        UIInGame.StopPlayerInteractionMenu();
    }

    static void Activate(string id) {
        GameObject go = GetObject(id);
        WedgeSlice slice = go != null ? go.GetComponent<WedgeSlice>() : null;
        if (slice == null || !go.activeInHierarchy)
            return;
        if (!slice.Interactable) {
            if (_deniedFrame != Time.frameCount && PlayerCamera.main != null)
                PlayerCamera.main.PlayUISound(PlayerCamera.UISoundType.Deny);
            _deniedFrame = Time.frameCount;
            return;
        }
        switch (id) {
            case "wounds": Host.OnWounds(); break;
            case "inventory": Host.OnInventory(); break;
            case "feed": Host.OnFeed(); break;
            case "hug": Host.OnHug(); break;
            case "carry": Host.OnCarry(); break;
            case "piggyback": Host.OnPiggyback(); break;
            case "push": Host.OnPush(); break;
            case "pat": Host.OnPat(); break;
            case "profile": Host.OnProfile(); break;
            case "trust": Host.OnTrust(); break;
        }
    }

    static bool Claim() {
        if (_closing || !RadialPop.Ready || _actedFrame == Time.frameCount)
            return false;
        _actedFrame = Time.frameCount;
        UiSound("click");
        return true;
    }

    public void OnWounds() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (target == null || target.body == null || me == null || me.body == null || !Claim())
            return;
        if (Util.QuickRaycastInteractionCheck(me.body.transform.position, target.body.transform.position, true))
            PlayerCamera_ToggleWoundView_MultiplayerPatch.OpenSpecificBody(target.body);
        else if (PlayerCamera.main != null)
            PlayerCamera.main.DoAlert(Lang.Get("interact_obstructed"));
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnInventory() {
        NetBody target = UIInGame.interaction_menu_target_body;
        if (target == null || target.body == null || PlayerCamera.main == null)
            return;
        Item drag = PlayerCamera.main.dragItem;
        bool canGive = drag != null;
        if (!(Multiplayer.rules.NoInventoryLock || !target.body.conscious || canGive) || !Claim())
            return;
        if (canGive) {
            ClientMain._PLRINT_GiveItem(target, drag);
            ClearDrag(PlayerCamera.main, drag);
        } else {
            ClientMain._PLRINT_Inventory(target);
        }
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnFeed() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        var camera = PlayerCamera.main;
        if (target == null || target.body == null || me?.body == null || camera == null)
            return;
        Item drag = camera.dragItem;
        Item offered = drag ?? me.body.GetItem(me.body.handSlot);
        if (OffersBite(me, target, offered)) {
            if (Allowed(me, target, ConsentAction.Bite) && Claim()) {
                me.netBody.Bite(target);
                UIInGame.StopPlayerInteractionMenu();
            }
            return;
        }
        if (ClientMain.CanOfferItem(target, offered) && Claim() && ClientMain._PLRINT_Feed(target, offered)) {
            ClearDrag(camera, drag);
            UIInGame.StopPlayerInteractionMenu();
        }
    }

    static void ClearDrag(PlayerCamera camera, Item drag) {
        if (drag == null || camera.dragItem != drag)
            return;
        camera.dragItem = null;
        if (camera.dragImage != null)
            camera.dragImage.enabled = false;
    }

    static bool OffersBite(ScavPlayer me, NetBody target, Item offered) =>
        me.body != null && me.body.charType == 2 && me.netBody != null && target.IsPlayer &&
        target.body.alive && target != me.netBody &&
        (offered == null || offered.Stats.wearable || !ClientMain.CanOfferItem(target, offered));

    static bool Allowed(ScavPlayer me, NetBody target, ConsentAction action) =>
        TrustPermissions.Permit(me, target.plr, action, alert: false);

    public void OnHug() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (!CanComfort(target, me) || !Allowed(me, target, ConsentAction.Hug) || !Claim())
            return;
        me.netBody.Hug(target);
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnPat() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (!CanComfort(target, me) || !Allowed(me, target, ConsentAction.Pat) || !Claim())
            return;
        me.netBody.Pat(target);
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnCarry() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (target == null || me == null || !Multiplayer.rules.AllowPiggyback)
            return;
        bool carried = target.piggybacking_on == me.netBody || target.carrying_person == me.netBody;
        if (!target.CanBeCarriedBySomeone() || carried || EndingFlow.DuringEscape || !Claim())
            return;
        ClientMain._PLRINT_Carry(target);
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnPiggyback() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (target == null || target.body == null || me == null || !Multiplayer.rules.AllowPiggyback)
            return;
        bool carried = target.piggybacking_on == me.netBody || target.carrying_person == me.netBody;
        if (!target.IsPiggybackable() || target.body.overEncumberance >= 0.5f || carried || !Claim())
            return;
        ClientMain._PLRINT_Piggyback(target);
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnPush() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer me = ScavPlayer.LocalPlayer;
        if (target == null || me == null || me.netBody == null || !Multiplayer.rules.AllowPush)
            return;
        if (target.piggybacking_on == me.netBody || target.carrying_person == me.netBody || !Claim())
            return;
        me.netBody.Push(target);
        UIInGame.StopPlayerInteractionMenu();
    }

    public void OnProfile() {
        NetBody target = UIInGame.interaction_menu_target_body;
        if (target == null || target.plr == null || !Claim())
            return;
        ScavPlayer player = target.plr;
        UIInGame.StopPlayerInteractionMenu();
        FinishClose();
        PlayerProfilePanel.Open(player);
    }

    public void OnTrust() {
        NetBody target = UIInGame.interaction_menu_target_body;
        ScavPlayer who = target != null ? target.plr : null;
        string id = TrustList.IdFor(who);
        if (who == null || who.IsLocal || id == null || !Claim())
            return;
        bool trusted = TrustList.Entries.TryGetValue(id, out var level) && level == TrustLevel.Trusted;
        if (!TrustList.Set(id, trusted ? null : TrustLevel.Trusted))
            PlayerCamera.main?.DoAlert(Lang.Get("p6_ui_player-profile.save_failed"));
        UIInGame.StopPlayerInteractionMenu();
    }

    static bool CanComfort(NetBody target, ScavPlayer me) {
        if (target == null || target.body == null || me == null || me.netBody == null)
            return false;
        bool carried = target.piggybacking_on == me.netBody || target.carrying_person == me.netBody;
        return !carried && target.IsPlayer && target.body.alive && target.body.conscious;
    }

    static bool Arm(string id) {
        GameObject go = GetObject(id);
        if (go == null || !go.TryGetComponent<Image>(out var image) || image.sprite == null)
            return false;
        var button = go.GetComponent<Button>();
        if (button != null)
            button.navigation = new Navigation { mode = Navigation.Mode.None };
        WedgeSlice slice = go.GetComponent<WedgeSlice>() ?? go.AddComponent<WedgeSlice>();
        slice.Setup(id, image, image.sprite, _hover);
        return true;
    }

    static bool EnsureHover() {
        _hover ??= LoadSprite("radialWedgeHover.png");
        return _hover != null;
    }

    static Sprite LoadSprite(string resource) {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)) {
            if (stream == null) {
                Plugin.log.LogError("Embedded " + resource + " was not found.");
                return null;
            }
            byte[] bytes;
            using (var copy = new MemoryStream()) {
                stream.CopyTo(copy);
                bytes = copy.ToArray();
            }
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            if (!ImageConversion.LoadImage(tex, bytes)) {
                UnityEngine.Object.Destroy(tex);
                return null;
            }
            return Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
        }
    }

    static string LoadLayout() {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Layout)) {
            if (stream == null) {
                Plugin.log.LogError("Embedded " + Layout + " was not found.");
                return null;
            }
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }
    }

    static GameObject GetObject(string id) => _screen?.GetObject(id);
    static void SetText(string id, string text) => _screen?.SetText(id, text ?? "");
    static void Show(string id, bool visible) => _screen?.SetVisible(id, visible);
    static void SetInteractable(string id, bool interactable) => _screen?.SetInteractable(id, interactable);
}

[HarmonyPatch(typeof(PlayerCamera), "HandleDragging")]
static class PlayerRadialItemInput {
    static bool Prefix() => !PlayerRadial.BlocksItemGesture();
}

[HarmonyPatch(typeof(PlayerCamera), "HandleAttacks")]
static class PlayerRadialAttackInput {
    static bool Prefix() => !PlayerRadial.BlocksAttack;
}

[HarmonyPatch(typeof(PauseHandler), nameof(PauseHandler.TogglePause))]
static class PlayerRadialPauseInput {
    [HarmonyPriority(Priority.First)]
    static bool Prefix() => !Input.GetKeyDown(KeyBinds.GetBind("pause")) || !PlayerRadial.CloseForEscape();
}

public class WedgeSlice : MonoBehaviour, ICanvasRaycastFilter, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler {
    public static string Hovered;
    public static string Queued;
    public static string Pointed;
    static float _lastTick;

    string _id;
    Image _image;
    Selectable _button;
    Sprite _normal;
    Sprite _hover;
    internal bool Inside;

    public bool Interactable => _button == null || _button.interactable;
    public string Id => _id;

    public void Setup(string id, Image image, Sprite normal, Sprite hover) {
        _id = id;
        _image = image;
        _normal = normal;
        _hover = hover;
        _button = GetComponent<Selectable>();
        Inside = false;
    }

    public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera) {
        RectTransform rect = transform as RectTransform;
        RectTransform parent = rect != null ? rect.parent as RectTransform : null;
        if (parent == null)
            return false;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, sp, eventCamera, out Vector2 local))
            return false;
        // Center in parent space
        local -= (Vector2)rect.localPosition - rect.anchoredPosition;
        float scale = rect.rect.width / PlayerRadialTex.Size;
        float radius = local.magnitude;
        if (radius < PlayerRadialTex.HitInner * scale || radius > PlayerRadialTex.HitOuter * scale)
            return false;
        Vector2 axis = rect.localRotation * Vector3.up;
        return Vector2.Angle(axis, local) <= PlayerRadialTex.HalfAngle;
    }

    public void OnPointerEnter(PointerEventData eventData) {
        Inside = true;
        Pointed = _id;
        if (RadialPop.Ready)
            Enter();
    }

    internal void Enter() {
        if (Hovered == _id)
            return;
        Hovered = _id;
        if (Time.unscaledTime - _lastTick > 0.035f) {
            _lastTick = Time.unscaledTime;
            if (Interactable)
                // SFX, yippie!
                PlayerRadial.UiSound("miniClick", 0.6f, UnityEngine.Random.Range(0.97f, 1.05f));
            else
                PlayerRadial.UiSound("miniClick", 0.3f, 0.8f);
        }
        if (_id == "wounds" && PlayerCamera.main != null && PlayerCamera.main.dragItem != null)
            Queued = "wounds";
    }

    public void OnPointerExit(PointerEventData eventData) {
        Inside = false;
        if (Pointed == _id)
            Pointed = null;
        if (Hovered == _id)
            Hovered = null;
    }

    public void OnPointerClick(PointerEventData eventData) {
        if (RadialPop.Ready && !Interactable && PlayerCamera.main != null)
            PlayerCamera.main.PlayUISound(PlayerCamera.UISoundType.Deny);
    }

    void Update() {
        if (_image == null)
            return;
        Sprite want = Hovered == _id && Interactable && _hover != null ? _hover : _normal;
        if (want != null && _image.sprite != want)
            _image.sprite = want;
    }

    void OnDisable() {
        Inside = false;
        if (Pointed == _id)
            Pointed = null;
        if (Hovered == _id)
            Hovered = null;
        if (_image != null && _normal != null)
            _image.sprite = _normal;
    }
}

// Texture sizes (i.e., assets/ui/radialWedge.png is 420px)
// I think this is fine for the purpose, but if we ever want to support different resolutions, we should probably make this a ScriptableObject
static class PlayerRadialTex {
    public const float Size = 420f;
    public const float Inner = 112f;
    public const float Outer = 190f;
    public const float HalfAngle = 18f;
    // QoL to make hitboxes slightly larger
    public const float HitInner = 96f;
    public const float HitOuter = 208f;
}

// Animations v
[DefaultExecutionOrder(-10000)]
sealed class RadialPop : MonoBehaviour {
    public bool Closing;
    public static bool Ready;

    const float OpenSeconds = 0.18f;
    const float WedgeSeconds = 0.12f;
    const float WedgeStagger = 0.014f;
    const float CloseSeconds = 0.1f;
    const float Bloom = 16f;
    const float Push = 9f;

    sealed class Part {
        public WedgeSlice Slice;
        public RectTransform Wedge;
        public CanvasGroup Group;
        public RectTransform Label;
        public Graphic LabelGraphic;
        public Vector2 LabelBase;
        public Vector2 Dir;
        public float Angle;
        public float Hover;
    }

    Part[] _parts = new Part[0];
    CanvasGroup _group;
    RectTransform _pointer;
    Graphic _pointerGraphic;
    float _pointerAngle;
    float _pointerAlpha;
    float _t;
    float _close;

    public void Setup(string[] ids, Func<string, GameObject> find) {
        Closing = false;
        Ready = false;
        _t = 0f;
        _close = 1f;
        _group = GetComponent<CanvasGroup>() ?? gameObject.AddComponent<CanvasGroup>();
        _group.blocksRaycasts = true;
        _group.interactable = true;
        GameObject pointer = find("pointer");
        _pointer = pointer != null ? pointer.transform as RectTransform : null;
        _pointerGraphic = pointer != null ? pointer.GetComponent<Graphic>() : null;
        _pointerAlpha = 0f;
        var parts = new System.Collections.Generic.List<Part>();
        foreach (string id in ids) {
            GameObject wedge = find(id);
            if (wedge == null)
                continue;
            GameObject label = find(id + "Label");
            var part = new Part {
                Slice = wedge.GetComponent<WedgeSlice>(),
                Wedge = wedge.transform as RectTransform,
                Group = wedge.GetComponent<CanvasGroup>() ?? wedge.AddComponent<CanvasGroup>(),
                Label = label != null ? label.transform as RectTransform : null,
                LabelGraphic = label != null ? label.GetComponentInChildren<Graphic>() : null,
                Angle = wedge.transform.localEulerAngles.z,
                Dir = wedge.transform.localRotation * Vector3.up
            };
            if (part.Label != null)
                part.LabelBase = part.Label.anchoredPosition;
            parts.Add(part);
        }
        _parts = parts.ToArray();
        Apply();
    }

    void OnDisable() {
        Ready = false;
    }

    void Update() {
        if (!Closing && (Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyBinds.GetBind("pause"))))
            PlayerRadial.CloseForEscape();
        if (!Closing) {
            PlayerRadial.DismissOutsideClick();
            PlayerRadial.Tick();
        }
        float dt = Time.unscaledDeltaTime;
        if (Closing) {
            _close = Mathf.MoveTowards(_close, 0f, dt / CloseSeconds);
        } else {
            _t += dt;
            bool wasReady = Ready;
            Ready = _t >= OpenSeconds;
            if (Ready && !wasReady) {
                foreach (Part p in _parts)
                    if (p.Slice != null && p.Slice.Inside)
                        p.Slice.Enter();
            }
        }
        float k = 1f - Mathf.Exp(-dt * 22f);
        Part active = null;
        foreach (Part p in _parts) {
            bool hovered = IsHovered(p);
            if (hovered)
                active = p;
            float goal = hovered ? (p.Slice.Interactable ? 1f : 0.3f) : 0f;
            p.Hover = Mathf.Lerp(p.Hover, goal, k);
        }
        if (active != null)
            _pointerAngle = _pointerAlpha < 0.05f ? active.Angle : Mathf.LerpAngle(_pointerAngle, active.Angle, 1f - Mathf.Exp(-dt * 28f));
        _pointerAlpha = Mathf.MoveTowards(_pointerAlpha, active != null && !Closing ? 1f : 0f, dt / 0.08f);
        Apply();
        if (Closing && _close <= 0f)
            PlayerRadial.FinishClose();
    }

    static bool IsHovered(Part p) {
        return p.Slice != null && WedgeSlice.Hovered != null && WedgeSlice.Hovered == p.Slice.Id;
    }

    void Apply() {
        float open = Mathf.Clamp01(_t / OpenSeconds);
        float scale = Closing ? 0.92f + 0.08f * _close : Mathf.LerpUnclamped(0.86f, 1f, BackOut(open));
        transform.localScale = new Vector3(scale, scale, 1f);
        if (_group != null)
            _group.alpha = Closing ? _close : Mathf.Clamp01(open * 1.6f);
        for (int i = 0; i < _parts.Length; i++) {
            Part p = _parts[i];
            float w = Mathf.Clamp01((_t - WedgeStagger * i) / WedgeSeconds);
            float e = 1f - (1f - w) * (1f - w) * (1f - w);
            float offset = -Bloom * (1f - e) + Push * p.Hover;
            if (p.Wedge != null) {
                p.Wedge.anchoredPosition = p.Dir * offset;
                float s = 1f + 0.035f * p.Hover;
                p.Wedge.localScale = new Vector3(s, s, 1f);
            }
            if (p.Group != null)
                p.Group.alpha = e;
            if (p.Label != null)
                p.Label.anchoredPosition = p.LabelBase + p.Dir * offset;
            if (p.LabelGraphic != null) {
                bool enabled = p.Slice == null || p.Slice.Interactable;
                bool inverted = enabled && IsHovered(p);
                Color c = inverted ? Color.black : Color.white;
                c.a = (enabled ? 1f : 0.4f) * e;
                p.LabelGraphic.color = c;
            }
        }
        if (_pointer != null)
            _pointer.localEulerAngles = new Vector3(0f, 0f, _pointerAngle);
        if (_pointerGraphic != null) {
            Color c = _pointerGraphic.color;
            c.a = _pointerAlpha;
            _pointerGraphic.color = c;
        }
    }

    static float BackOut(float x) {
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        float m = x - 1f;
        return 1f + c3 * m * m * m + c1 * m * m;
    }
}
#endif

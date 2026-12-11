#if FULLGAME
using CasualtiesTogetherUtils;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using HarmonyLib;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Together.UI.P6;

internal static class P6Screens {
    internal const string IdPrefix = "together.p6.";
    internal const string LocaleKeyPrefix = "p6_ui_";
    // Above the shared HUD canvas and below Skins, HostTransfer and save/lobby prompts.
    const int SortingOrder = 5000;
    static readonly HashSet<string> registered = new(StringComparer.Ordinal);
    static CUCoreUIScreen active;
    static bool opening;
    static bool openedInSession;
    static Func<bool> settingsOwner;
    static int closedFrame = -1;
    static Action followUp;
    static object followUpTransport;

    internal static void Register(string id) {
        GetSlug(id);
        if (!registered.Add(id))
            throw new InvalidOperationException($"P6 screen is already registered: {id}");
    }

    internal static string LocaleKey(string id, string label) {
        if (!IsName(label, '_'))
            throw new ArgumentException("Use a lowercase locale label with underscores.", nameof(label));
        return LocaleKeyPrefix + GetSlug(id) + "." + label;
    }

    internal static bool TryOpen(string id, object host, out CUCoreUIScreen screen, Func<bool> fromSettings = null) {
        screen = null;
        if (id == null || !registered.Contains(id) || opening || active != null || closedFrame == Time.frameCount ||
            DedicatedServer.Active || Net.IsDedicatedServer || EventSystem.current == null ||
            (fromSettings != null && !fromSettings()) || LegacyOwnsInput(fromSettings != null, openingScreen: true))
            return false;

        // Use the plugin BepInEx started, rather than a different CUCoreLib copy on disk.
        if (CuCoreRuntime.Assembly != typeof(CUCoreUI).Assembly || HasOtherCoreScreen())
            return false;

        opening = true;
        CUCoreUIScreen opened = null;
        try {
            CUCoreUIDocument document = LoadLayout(GetSlug(id));
            if (document == null)
                return false;
            document.name = id;
            document.target = "overlay";
            document.sortingOrder = SortingOrder;
            document.closeOnEscape = true;
            PrepareCaptions(document.elements);

            EventSystem events = EventSystem.current;
            GameObject previousSelection = events.currentSelectedGameObject;
            opened = CUCoreUI.Open(document, host);
            if (opened?.Root == null || !opened.IsOpen)
                return false;

            Canvas canvas = opened.Root.GetComponentInParent<Canvas>();
            if (canvas == null)
                throw new InvalidOperationException($"Missing overlay canvas for {id}");
            var shield = new GameObject("P6 Input Shield", typeof(RectTransform), typeof(Image));
            shield.layer = LayerMask.NameToLayer("UI");
            var rect = (RectTransform)shield.transform;
            rect.SetParent(canvas.transform, false);
            rect.SetAsFirstSibling();
            rect.SetStretch();
            var image = shield.GetComponent<Image>();
            image.color = Color.clear;
            image.raycastTarget = true;

            active = opened;
            settingsOwner = fromSettings;
            openedInSession = Net.IsRunning;
            opened.Closed += () => Release(opened, shield, events, previousSelection);
            if (events.currentSelectedGameObject == previousSelection)
                events.SetSelectedGameObject(null);
            if (!opened.IsOpen)
                return false;
            screen = opened;
            return true;
        } catch (Exception e) {
            log.warn($"Failed to open P6 screen '{id}': {e.GetBaseException().Message}");
            return false;
        } finally {
            opening = false;
            if (screen == null)
                opened?.Close();
        }
    }

    internal static void Close() => active?.Close();

    internal static bool IsCurrent(CUCoreUIScreen owner) {
        Reconcile();
        return owner != null && ReferenceEquals(active, owner);
    }

    internal static void FollowUp(CUCoreUIScreen owner, Action openNext) {
        if (!IsCurrent(owner))
            return;
        followUp = openNext;
        followUpTransport = Net.Transport;
        owner.Close();
    }

    internal static bool OwnsInput {
        get {
            Reconcile();
            return opening || active != null || closedFrame == Time.frameCount || SkinCatalogBrowser.IsOpen;
        }
    }

    internal static void Reconcile() {
        if (active != null && (!active.IsOpen || active.Root == null || !active.Root.activeInHierarchy ||
            Net.IsRunning != openedInSession ||
            EventSystem.current == null || (settingsOwner != null && !settingsOwner()) ||
            LegacyOwnsInput(settingsOwner != null, openingScreen: false) || HasOtherCoreScreen()))
            Close();
    }

    // CCL 1.2 only creates a button's TMP caption when the document supplies text.
    // Reserve the caption before runtime bindings populate it.
    static void PrepareCaptions(IEnumerable<CUCoreUIElement> elements) {
        if (elements == null)
            return;
        foreach (var element in elements) {
            if (element.expose && element.type == "button" && string.IsNullOrEmpty(element.text) &&
                string.IsNullOrEmpty(element.localeKey))
                element.text = "\u200B";
            PrepareCaptions(element.children);
        }
    }

    internal static void BindButton(CUCoreUIScreen screen, string id, string text, Action click) {
        if (screen.Get<Button>(id) is not Button button || button == null)
            return;
        screen.SetText(id, text);
        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(() => {
            if (IsCurrent(screen))
                click();
        });
    }

    internal static void Tick() {
        Reconcile();
        if (followUp == null || closedFrame == Time.frameCount)
            return;
        Action action = followUp;
        object expectedTransport = followUpTransport;
        followUp = null;
        followUpTransport = null;
        if (ReferenceEquals(expectedTransport, Net.Transport))
            action();
    }

    static void ContextChanged() {
        followUp = null;
        followUpTransport = null;
        Close();
    }

    static void Release(CUCoreUIScreen screen, GameObject shield, EventSystem events, GameObject previousSelection) {
        if (!ReferenceEquals(active, screen))
            return;
        active = null;
        settingsOwner = null;
        closedFrame = Time.frameCount;
        GameObject selected = events != null ? events.currentSelectedGameObject : null;
        GameObject root = screen.Root;
        bool selectedOnScreen = selected != null && root != null && selected.transform.IsChildOf(root.transform);
        if (shield != null) {
            shield.SetActive(false);
            UnityEngine.Object.Destroy(shield);
        }
        if (root != null)
            root.SetActive(false);
        if (events != null && events == EventSystem.current && (selected == null || selectedOnScreen)) {
            events.SetSelectedGameObject(previousSelection != null && previousSelection.activeInHierarchy
                ? previousSelection : null);
        }
    }

    static bool LegacyOwnsInput(bool fromSettings, bool openingScreen) {
        if (Con.IsConsoleOpen() || GUILayout_DropdownMenu.isOpen || UpdateChecker.PopupOpen ||
            ReturnToSingleplayerUI.IsOpen || SaveSlotMenu.IsOpen || PasswordPromptUI.IsOpen ||
            JoinModNotice.IsOpen || HostTransferUI.IsModalOpen || StockCharacterSelectUI.IsVisible ||
            SkinMenuUI.IsPopupOpen || SkinMenuUI.IsFolderBrowserOpen || UIChoicePrompt.prompt_show_progress > 0f ||
            (!fromSettings && (UIMainMenu.IsOpen() || PauseHandler.paused ||
                (SettingsMenu.instance != null && SettingsMenu.instance.gameObject.activeInHierarchy))))
            return true;

        if (Util.IsInWorld() && (!Util.IsWorldGenerated() || ClientMain.IsInTemporaryWorldPause() ||
            WorldGeneration.world.cutsceneActive))
            return true;

        // Once the overlay owns input, transient legacy focus/drag flags cannot take it back.
        if (fromSettings || !openingScreen)
            return false;
        if (Chat.HasDraftFocus || UIInGame.interaction_menu_target_body != null)
            return true;
        PlayerCamera camera = PlayerCamera.main;
        return camera != null && (camera.radialOpen || camera.dragItem != null ||
            IsVisible(camera.tradeMenu) || IsVisible(camera.containerMenu) ||
            IsVisible(camera.woundView) || IsVisible(camera.craftingPanel) || IsVisible(camera.itemCustomizer)) ||
            (MinigameBase.main != null && MinigameBase.main.currentMinigame != null) || LiquidTransfer.instance != null;
    }

    static bool IsVisible(GameObject panel) => panel != null && panel.activeInHierarchy;

    static bool HasOtherCoreScreen() {
        foreach (CUCoreUIScreen screen in CUCoreUI.OpenScreens) {
            if (screen.IsOpen && !ReferenceEquals(screen, active))
                return true;
        }
        return false;
    }

    static CUCoreUIDocument LoadLayout(string slug) {
        string fileName = slug + ".cclui.json";
        string path = Path.Combine(CoopModAssets.ExternalAssetsDirectory, "ui", "p6", fileName);
        if (File.Exists(path)) {
            try {
                var document = CUCoreUI.Parse(File.ReadAllText(path));
                if (document != null)
                    return document;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
                log.warn($"Failed to load P6 layout '{path}': {e.Message}");
            }
        }
        using Stream stream = typeof(P6Screens).Assembly.GetManifestResourceStream(CoopModAssets.AssetsPrefix + "ui.p6." + fileName);
        if (stream == null) {
            log.warn($"No P6 layout found for '{slug}'");
            return null;
        }
        using var reader = new StreamReader(stream);
        return CUCoreUI.Parse(reader.ReadToEnd());
    }

    static string GetSlug(string id) {
        if (id == null || !id.StartsWith(IdPrefix, StringComparison.Ordinal) ||
            !IsName(id.Substring(IdPrefix.Length), '-'))
            throw new ArgumentException($"Use a lowercase screen ID under {IdPrefix}", nameof(id));
        return id.Substring(IdPrefix.Length);
    }

    static bool IsName(string name, char separator) {
        if (string.IsNullOrEmpty(name))
            return false;
        foreach (char c in name) {
            if (!(c is >= 'a' and <= 'z' or >= '0' and <= '9') && c != separator)
                return false;
        }
        return name[0] != separator && name[name.Length - 1] != separator;
    }

    [CTPostInit]
    static void RegisterLifecycle() {
        Multiplayer.OnSceneChangeOrWorldStartGenerate += ContextChanged;
        SceneManager.activeSceneChanged += (_, _) => ContextChanged();
    }
}

[HarmonyPatch(typeof(Plugin), "Update")]
static class P6ScreenTick {
#if PLAYTEST
    const string PreviewId = P6Screens.IdPrefix + "preview";
    static readonly bool PreviewEnabled = Array.IndexOf(Environment.GetCommandLineArgs(), "--mp-p6-ui-preview") >= 0;
    static bool previewRegistered;
#endif

    static void Postfix() {
        if (DedicatedServer.Active) return;
        P6Screens.Tick();
        P6GamemodeMenu.Tick();
        P6BugReport.Tick();
        PlayerProfilePanel.Tick();
#if PLAYTEST
        if (!PreviewEnabled || !Input.GetKeyDown(KeyCode.F8))
            return;
        if (!previewRegistered) {
            P6Screens.Register(PreviewId);
            previewRegistered = true;
        }
        if (!P6Screens.TryOpen(PreviewId, null, out _))
            log.l("[p6-ui-preview] Opening was refused or the layout could not be loaded.");
#endif
    }
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.HandleInput))]
static class P6CameraInput {
    [HarmonyPriority(Priority.First)]
    static bool Prefix(PlayerCamera __instance) {
        if (!P6Screens.OwnsInput)
            return true;
        if (__instance.body != null)
            __instance.body.moveDir = Vector2.zero;
        return false;
    }
}

[HarmonyPatch]
static class P6LegacyPointerAndChatInput {
    static IEnumerable<MethodBase> TargetMethods() {
        yield return AccessTools.Method(typeof(PlayerCamera), "HandleDragging");
        yield return AccessTools.Method(typeof(UIInGame), "_GUI_PlayerInteractionGui");
        yield return AccessTools.Method(typeof(UIInGame), nameof(UIInGame.StartPlayerInteractionMenu));
        yield return AccessTools.Method(typeof(UIInGame), "_UpdateCheckInteractKeybinds");
        yield return AccessTools.Method(typeof(NetBody), nameof(NetBody.TryDuneKeybindBite));
        yield return AccessTools.Method(typeof(FriendThrow), nameof(FriendThrow.Tick));
        yield return AccessTools.Method(typeof(Chat), "Update");
        yield return AccessTools.Method(typeof(Chat), nameof(Chat._GUI_DrawChat));
    }

    [HarmonyPriority(Priority.First)]
    static bool Prefix() => !P6Screens.OwnsInput;
}
#endif

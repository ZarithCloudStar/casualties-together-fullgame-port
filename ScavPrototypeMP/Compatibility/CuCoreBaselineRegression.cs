#if FULLGAME && TESTING
using CasualtiesTogetherUtils;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using System;
using System.Collections;
using System.IO;
using System.Linq;
using TMPro;
using Together.UI.P6;
using UnityEngine;
using UnityEngine.UI;

namespace Together;

[HarmonyPatch(typeof(Plugin), "Update")]
internal static class CuCoreBaselineRegression {
    const string Channel = "together.preview.baseline.sender";
    const string OptionId = "CasualtiesMP.preview_baseline_toggle";
    static bool started;
    static string Folder => Environment.GetEnvironmentVariable("CT_ENDING_TEST_SAVE");

    static bool Prepare() => Environment.GetCommandLineArgs().Contains("--mp-cucore-baseline-test");

    static void Postfix() {
        if (Net.IsClient && CharacterLobby.ShouldShowPanel) CharacterLobby.ConfirmPanel();
        if (started || PreRunScript.instance == null || !Net.IsRunning || !MpBody.IsActive) return;
        started = true;
        Util.StartCoroutine(Run());
    }

    static void Check(bool success, string message) {
        log.l($"[ccl-probe] {(success ? "PASS" : "FAIL")} {message}");
        if (!success) throw new InvalidOperationException(message);
    }

    static string Signal(string name) => Path.Combine(Folder, name);

    static IEnumerator WaitFor(Func<bool> condition, string message) {
        float until = Time.realtimeSinceStartup + 35;
        while (!condition() && Time.realtimeSinceStartup < until) yield return null;
        Check(condition(), message);
    }

    static IEnumerator Run() {
        var core = CuCoreRuntime.Assembly;
        Check(core?.GetName().Version == new Version(1, 2, 0, 0), "loaded CUCoreLib assembly is 1.2.0.0");
        var field = AccessTools.Field(core.GetType("CUCoreLib.Helpers.ResourceCache"), "_isInitialized");
        yield return WaitFor(() => field != null && (bool)field.GetValue(null), "ResourceCache is warm");
        Check(Util.GameIsFull(), "game reports Fullgame");

        Check(ModOptionsRegistry.Register(ModOptionDefinition.Bool(OptionId, "CUCore baseline", "Preview test",
            "CUCore baseline", false, _ => { }).LocalOnly()), "registered temporary CCL settings category");
        Util.OpenSettingsPanel(true);
        yield return null;
        yield return null;
        var menu = SettingsMenu.instance;
        Check(menu != null, "settings menu exists");
        var row = Settings.settings.OfType<SettingBool>().SingleOrDefault(setting => setting.name == OptionId);
        Check(row != null && (int)row.category >= 100, "CCL created its custom settings category");
        menu.SelectTab(row.category);
        Check(Util.GetSettingsPanelOpenedCategory() == row.category, "selected the CCL category");
        row.value = true;
        row.Apply();
        SettingsMenu_Start_MultiplayerPatch.OnMultiplayerTabClick();
        Check((int)Util.GetSettingsPanelOpenedCategory() == SettingsMenu_Start_MultiplayerPatch.multiplayerSettingsMenuTabIndex,
            "Together selected a separate settings category");
        string oldLocale = Locale.currentLangName;
        try {
            Locale.currentLangName = "zh-CN";
            Check(Lang.Get("mmst_chatkeybind") == "聊天按键" && Lang.Get("mmst_vckeybind") == "语音发言按键",
                "Chinese chat and voice shortcut labels resolve");
            Check(Settings.Get<SettingKeybind>(CoopKeybinds.chat) != null &&
                Settings.Get<SettingKeybind>(CoopKeybinds.voicechat) != null, "shortcut settings are bound");
        } finally {
            Locale.currentLangName = oldLocale;
        }
        menu.ResetToDefault();
        Check(row.value && (int)Util.GetSettingsPanelOpenedCategory() == SettingsMenu_Start_MultiplayerPatch.multiplayerSettingsMenuTabIndex,
            "Together reset left the CCL option alone");

        var report = menu.content.Find(P6Screens.IdPrefix + "bug-report")?.GetComponent<Button>();
        Check(report != null, "local ZIP export is in the stock multiplayer settings");
        report.onClick.Invoke();
        P6BugReport.Tick();
        var reportScreen = CUCoreUI.OpenScreens.SingleOrDefault(screen => screen.Name == P6Screens.IdPrefix + "bug-report");
        Check(reportScreen?.IsOpen == true && reportScreen.Get<Button>("export")
            .GetComponentInChildren<TMP_Text>(true)?.text == Lang.Get("p6_ui_bug-report.export"),
            "bug report opens above settings and shows its export caption");
        reportScreen.Get<Button>("close").onClick.Invoke();
        Check(!reportScreen.IsOpen && menu.isActiveAndEnabled, "closing the report returns to settings");

        menu.SelectTab(row.category);
        menu.ResetToDefault();
        Check(!row.value && Util.GetSettingsPanelOpenedCategory() == row.category, "CUCoreLib reset its own option");
        Util.OpenSettingsPanel(false);
        yield return null;

        var backpack = PreRunScript.instance.transform.Find("MenuBackground/TogetherMenuBigpack/Clickable")?.GetComponent<Image>();
        Check(backpack != null && backpack.sprite != null, "upstream Skin Browser hotspot has embedded art");
        Check(ChatItemLinks.LinkButton(true, false, false) == 0 &&
            ChatItemLinks.LinkButton(false, true, true) == 1 &&
            ChatItemLinks.LinkButton(false, true, false) == -1, "item link gesture preserves right-click outside a draft");
        Check(P6Screens.TryOpen(PlayerProfilePanel.Id, null, out var profile), "player profile layout opened");
        foreach (string id in new[] { "trusted", "neutral", "untrusted", "forget", "report", "ban" }) {
            string label = Lang.Get(P6Screens.LocaleKey(PlayerProfilePanel.Id, id));
            P6Screens.BindButton(profile, id, label, () => { });
            Check(profile.Get<Button>(id)?.GetComponentInChildren<TMP_Text>(true)?.text == label, $"profile caption {id}");
        }
        profile.Close();
        yield return null;

        Check(PlayerRadial.OpenOverlay(), "upstream player radial opens through CUCoreUI");
        var radial = CUCoreUI.OpenScreens.Single(screen => screen.Name == "PlayerRadial");
        var radialCanvas = radial.Root.GetComponentInParent<Canvas>();
        Check(!P6Screens.OwnsInput && radialCanvas.transform.Find("P6 Input Shield") == null,
            "radial leaves the P6 camera-input gate inactive and creates no input shield");
        Check(radialCanvas.GetComponentsInChildren<Graphic>(true).Where(graphic => graphic.raycastTarget)
            .All(graphic => graphic.GetComponent<WedgeSlice>() != null), "only wedge graphics take pointer input");
        Check(radialCanvas.GetComponent<CanvasScaler>().referenceResolution == new Vector2(1920, 1080),
            "radial uses the upstream canvas reference resolution");
        Check(radial.Get<WedgeSlice>("wounds") != null && radial.Get<RadialPop>("radial") != null,
            "upstream wedge input and animation components are installed");
        foreach (var (id, size) in new[] { ("wounds", 420), ("hub", 200), ("pointer", 240) }) {
            var image = radial.Get<Image>(id);
            Check(image != null && image.sprite != null && image.sprite.texture.width == size &&
                image.sprite.texture.height == size && image.sprite.texture.filterMode == FilterMode.Point,
                $"upstream {id} uses point-filtered embedded art");
        }
        Check(PlayerRadial.CloseForEscape() &&
            AccessTools.Field(typeof(CUCoreUI), "lastEscapeFrame")?.GetValue(null) is int frame && frame == Time.frameCount,
            "radial consumes Escape before the game pause action");
        yield return WaitFor(() => !PlayerRadial.IsOpen && !radial.IsOpen,
            "upstream close animation releases the overlay");

        SkinMenuUI.OpenPopup();
        Check(SkinMenuUI.IsPopupOpen, "skin popup opened");
        AccessTools.Method(typeof(SkinMenuUI), "ClosePopup").Invoke(null, null);

        var registered = AccessTools.Field(typeof(MpSkinSync), "_handlers");
        yield return WaitFor(() => (bool)registered.GetValue(null), "sender-aware skin handlers are registered");
        if (Net.IsServer) {
            MultiplayerBridge.RegisterServerHandler(Channel, (uint sender, JToken _) => new JValue(sender));
            File.WriteAllText(Signal("ccl-host-ready"), "ready");
            yield return WaitFor(() => File.Exists(Signal("ccl-client-ready")), "client registered and exercised the bridge");
            SkinLock.SetLocked(true);
            yield return WaitFor(() => File.Exists(Signal("ccl-lock-received")), "guest received the skin lock");
            SkinLock.SetLocked(false);
            yield return WaitFor(() => File.Exists(Signal("ccl-unlock-received")), "guest received the skin unlock");
        } else {
            yield return WaitFor(() => File.Exists(Signal("ccl-host-ready")), "host registered the sender probe");
            uint? sender = null;
            Check(MultiplayerApi.RequestServer(Channel, new JObject(), result => sender = result.Value<uint>(), true),
                "client sent the sender probe");
            yield return WaitFor(() => sender.HasValue, "host replied to the sender probe");
            Check(sender == (uint)ScavPlayer.LocalPlayer.playerId && sender > 0, "host resolved the actual sender");
            File.WriteAllText(Signal("ccl-client-ready"), "ready");
            yield return WaitFor(() => SkinLock.IsLocked, "network skin lock arrived");
            File.WriteAllText(Signal("ccl-lock-received"), "ready");
            yield return WaitFor(() => !SkinLock.IsLocked, "network skin unlock arrived");
            File.WriteAllText(Signal("ccl-unlock-received"), "ready");
        }
        yield return CheckProfileConsent();
        yield return CheckSkinCatalog();
        log.l("[ccl-probe] COMPLETE");
    }
    static IEnumerator CheckProfileConsent() {
        uint sample = ProfilePreferences.Put(0, ConsentAction.Amputate, ConsentChoice.InfectedOnly);
        Check(ProfilePreferences.Valid(sample) &&
            !ProfilePreferences.Valid(ProfilePreferences.Put(0, ConsentAction.Push, ConsentChoice.Prompt)) &&
            ProfilePreferences.Get(sample, ConsentAction.Amputate) == ConsentChoice.InfectedOnly &&
            ProfilePreferences.Get(sample, ConsentAction.Inject) == ConsentChoice.Existing,
            "profile wire choices validate independently");
        yield return WaitFor(() => ScavPlayer.AllPlayers.Any(player => player != null && !player.IsLocal),
            "profile policy has a remote peer");
        ScavPlayer self = ScavPlayer.LocalPlayer;
        ScavPlayer other = ScavPlayer.AllPlayers.First(player => player != null && !player.IsLocal);
        string otherId = TrustList.IdFor(other);
        TrustLevel? oldTrust = TrustList.Entries.TryGetValue(otherId, out var trust) ? trust : null;
        var sleep = ProfilePreferences.Sleep;
        var oldStrangerPush = ProfilePreferences.Get(ProfilePreferences.For(TrustLevel.Neutral), ConsentAction.Push);
        var oldTrustedPush = ProfilePreferences.Get(ProfilePreferences.For(TrustLevel.Trusted), ConsentAction.Push);
        var oldFeed = ProfilePreferences.Get(ProfilePreferences.For(TrustLevel.Neutral), ConsentAction.Feed);

        try {
            if (Net.IsServer) {
                Check(ProfilePreferences.Set(ConsentAction.Feed, false, ConsentChoice.Prompt), "host saved a feed prompt preference");
                yield return WaitFor(() => TrustPermissions.ChoiceFor(self, other, ConsentAction.Push) == ConsentChoice.Never &&
                    !TrustPermissions.SleepAllowed(other) && File.Exists(Signal("profile-guest-ready")),
                    "host received stranger refusal and sleep opt-out");
                Check(!TrustPermissions.Permit(self, other, ConsentAction.Push, alert: false), "host denies push under stranger preference");
                File.WriteAllText(Signal("profile-stranger-checked"), "");
                yield return WaitFor(() => TrustPermissions.ChoiceFor(self, other, ConsentAction.Push) == ConsentChoice.Always,
                    "host received the trusted override");
                Check(TrustPermissions.Permit(self, other, ConsentAction.Push, alert: false), "host allows push under trusted override");
                File.WriteAllText(Signal("profile-trusted-checked"), "");
            } else {
                Check(TrustList.Set(otherId, TrustLevel.Neutral) &&
                    ProfilePreferences.Set(ConsentAction.Push, false, ConsentChoice.Never) &&
                    ProfilePreferences.Set(ConsentAction.Push, true, ConsentChoice.Always) &&
                    ProfilePreferences.SetSleep(ProfileSleep.Disabled), "guest saved independent stranger, trusted and sleep choices");
                yield return WaitFor(() => TrustPermissions.ChoiceFor(self, other, ConsentAction.Feed) == ConsentChoice.Prompt,
                    "guest received host feed prompt in its policy view");
                File.WriteAllText(Signal("profile-guest-ready"), "");
                yield return WaitFor(() => File.Exists(Signal("profile-stranger-checked")), "host enforced the guest stranger preference");
                Check(TrustList.Set(otherId, TrustLevel.Trusted), "guest updated existing TrustList");
                yield return WaitFor(() => File.Exists(Signal("profile-trusted-checked")), "host enforced the guest trusted preference");
            }
        } finally {
            if (Net.IsServer)
                ProfilePreferences.Set(ConsentAction.Feed, false, oldFeed);
            else {
                TrustList.Set(otherId, oldTrust);
                ProfilePreferences.Set(ConsentAction.Push, false, oldStrangerPush);
                ProfilePreferences.Set(ConsentAction.Push, true, oldTrustedPush);
                ProfilePreferences.SetSleep(sleep);
            }
        }
    }
    static IEnumerator CheckSkinCatalog() {
        const string json = "{\"skinProtocol\":\"1.1\",\"skins\":{\"expie\":[[null,[[\"#FFFFFF\",\"#FFFFFF\"],[\"#FFFFFF\",\"#FFFFFF\"]]]]}}";
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
        string hash = MpSkinPackage.HashHex(bytes);
        Check(SkinCatalogSource.VerifySkin(bytes, hash, false) == hash &&
            SkinCatalogSource.VerifySkin(bytes, null, false) == null,
            "catalog distinguishes verified and digest-free editor payloads");
        bool badHash = false;
        try { SkinCatalogSource.VerifySkin(bytes, new string('0', 64), false); }
        catch (IOException) { badHash = true; }
        Check(badHash, "catalog rejects a mismatched advertised SHA-256");
        Check(SkinCatalogSource.OfficialUri("/api/skins/1/preview").Host == "casutogether.com" &&
            SkinPreviewJumpClip.GetClip(0) != null, "catalog preview route and embedded jump track load");
        Check(SkinEditorArtwork.TryReadPayload(bytes, 0, out var art, out _), "editor fixture decodes head art");
        var previewUri = SkinCatalogSource.OfficialUri("/api/skins/1/preview?fixture=core");
        var png = art["Head/experimentHeadBack.png"];
        CatalogThumbCache.Store(previewUri, png, "\"core-fixture\"");
        var cached = CatalogThumbCache.Read(previewUri);
        Check(cached.ETag == "\"core-fixture\"" && cached.Bytes.SequenceEqual(png), "thumbnail cache preserves PNG bytes and ETag");

        string name = "catalog-test-" + Guid.NewGuid().ToString("N");
        var library = SkinCatalogFiles.Library(0);
        Directory.CreateDirectory(library);
        string file = Path.Combine(library, name + ".json");
        var canvas = new GameObject("Catalog regression canvas", typeof(Canvas), typeof(GraphicRaycaster));
        try {
            SkinCatalogFiles.WriteNew(file, bytes);
            Check(SkinCatalogBrowser.Open(canvas.transform, 0, null, startInLocalLibrary: true),
                "upstream catalog opens with the fork local library");
            var shield = canvas.transform.Find("SkinCatalogInputShield").GetComponent<Image>();
            Check(shield.raycastTarget && shield.rectTransform.anchorMin == Vector2.zero &&
                shield.rectTransform.anchorMax == Vector2.one && shield.rectTransform.offsetMin == Vector2.zero &&
                shield.rectTransform.offsetMax == Vector2.zero && !shield.canvasRenderer.cullTransparentMesh,
                "catalog shield covers the canvas and remains a raycast target when transparent");
            var previewHost = SkinCatalogBrowser.PreviewHostObject();
            Check(previewHost != null && previewHost.GetComponent<Image>() == null,
                "catalog preview has no placeholder Image layer");
            var card = canvas.GetComponentsInChildren<TMP_Text>(true).SingleOrDefault(text => text.text == name);
            Check(card != null && card.GetComponentInParent<Button>() != null, "local editor skin produces a catalog card");
            card.GetComponentInParent<Button>().onClick.Invoke();
            yield return WaitFor(() => SkinPreviewBooth.HasAnimatedCharacter, "selected skin arms the upstream character booth");
            var raw = previewHost.GetComponent<RawImage>();
            Check(raw != null && raw.enabled && raw.texture is RenderTexture && raw.color == Color.white &&
                !raw.raycastTarget, "animated preview uses a single untinted render texture");
            var apply = canvas.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(text =>
                text.text == Lang.Get("skin_catalog_apply"));
            Check(apply != null && apply.GetComponentInParent<Button>().interactable, "valid editor skin enables Apply");
            apply.GetComponentInParent<Button>().onClick.Invoke();
            Check(canvas.GetComponentsInChildren<TMP_Text>(true).Any(text =>
                text.text == string.Format(Lang.Get("skin_catalog_slot"), 1)), "upstream slot picker spawns custom slots");
            SkinCatalogBrowser.Close();
            Check(!shield.gameObject.activeSelf, "catalog close releases the input shield immediately");
        } finally {
            SkinCatalogBrowser.Close();
            File.Delete(file);
            UnityEngine.Object.Destroy(canvas);
        }
    }
}
#endif

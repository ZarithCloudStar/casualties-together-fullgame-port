using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CasualtiesTogetherUtils;
using CUCoreLib.Helpers;
using HarmonyLib;
using TMPro;
using Together;
using UnityEngine;
using UnityEngine.UI;

internal sealed class SkinCatalogBrowser {
    const string Layout = "SkinBrowser.cclui.json";
    const string SlotsLayout = "SkinApplySlots.cclui.json";
    const int LocalPageSize = 24;
    const int MaxVisibleCards = 180;
    static SkinCatalogBrowser active;

    readonly HashSet<int> officialIds = new();
    readonly HashSet<string> localPaths = new(StringComparer.OrdinalIgnoreCase);
    CancellationTokenSource pageRequests = new(), selectionRequests = new();
    readonly Queue<(SkinCatalogSource.Entry Entry, Image Image)> thumbQueue = new();
    readonly List<Sprite> cardThumbnails = new(), slotThumbnails = new();
    CUCoreUIScreen screen, slotPicker;
    GameObject inputShield;
    bool thumbWorker;
    Action restoreMenu;
    object transport;
    int species, page, pages, cards;
    bool official = true, loading, choosing, installing;
    string slot;
    byte[] selectedBytes;
    SkinCatalogSource.Entry selected;


    internal static bool IsOpen => active?.screen != null && active.screen.IsOpen;

    internal static bool Open(Transform parent, int species, Action restoreMenu, bool startInLocalLibrary = false) {
#if FULLGAME
        if (LoadReconnectLoading.BlocksInput) return false;
#endif
        if (IsOpen || Together.Net.IsDedicatedServer || parent == null ||
            CuCoreRuntime.Assembly != typeof(CUCoreUI).Assembly || CUCoreUI.OpenScreens.Any(ui => ui.IsOpen))
            return false;
        try {
            string layout = CUCoreUI.LoadEmbedded(Layout, typeof(SkinCatalogBrowser).Assembly);
            if (string.IsNullOrEmpty(layout))
                return false;
            // The lobby menu is IMGUI and would keep receiving clicks behind the
            // CCL canvas; close it while the catalog is modal.
            if (UIMainMenu.IsOpen())
                UIMainMenu.SetOpen(false);
            var browser = new SkinCatalogBrowser {
                species = species, restoreMenu = restoreMenu, transport = Net.Transport, official = !startInLocalLibrary,
            };
            browser.screen = CUCoreUI.Build(layout, parent, browser);
            if (browser.screen == null) {
                browser.Closed();
                return false;
            }
            active = browser;
            browser.screen.Closed += browser.Closed;
            if (browser.screen.Root == null || !browser.screen.IsOpen) {
                Close();
                return false;
            }
            browser.screen.Root.transform.SetAsLastSibling();
            browser.CreateInputShield(parent);
            browser.LabelButtons();
            browser.Reload();
            return true;
        } catch (Exception ex) {
            log.warn("Could not open skin catalog: " + ex.Message);
            Close();
            return false;
        }
    }

    internal static void Close() => active?.screen?.Close();

#if FULLGAME
    internal static void HideForLoad() {
        if (active == null) return;
        LoadReconnectLoading.SuppressUi(active.screen?.Root);
        LoadReconnectLoading.SuppressUi(active.slotPicker?.Root);
        LoadReconnectLoading.SuppressUi(active.inputShield);
    }

    internal static void CloseForSceneDuringLoad() {
        if (active == null) return;
        LoadReconnectLoading.ForgetUi(active.screen?.Root);
        LoadReconnectLoading.ForgetUi(active.slotPicker?.Root);
        LoadReconnectLoading.ForgetUi(active.inputShield);
        active.restoreMenu = null;
        Close();
    }
#endif

    void CreateInputShield(Transform parent) {
        inputShield = new GameObject("SkinCatalogInputShield", typeof(RectTransform), typeof(Image));
        var rect = (RectTransform)inputShield.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        // Put the shield directly under the catalog window, above every other
        // canvas sibling (including the IMGUI menu's UI canvas).
        rect.SetAsLastSibling();
        screen.Root.transform.SetAsLastSibling();
        var image = inputShield.GetComponent<Image>();
        image.color = Color.clear;
        image.raycastTarget = true;
        image.canvasRenderer.cullTransparentMesh = false;
    }

    // Vanilla main-menu buttons poll Input directly, bypassing GraphicRaycaster.
    [HarmonyPatch(typeof(AdaptiveButton), "Update")]
    static class AdaptiveButtonCatalogModalPatch {
        static bool Prefix() => !IsOpen;
    }

    internal static void Tick() {
#if FULLGAME
        if (LoadReconnectLoading.BlocksInput) {
            HideForLoad();
            return;
        }
#endif
        if (!IsOpen)
            return;
        if (Input.GetKeyDown(KeyCode.Escape) && active.slotPicker?.IsOpen == true) {
            active.OnCancel();
            return;
        }
        if (Input.GetKeyDown(KeyCode.Escape) || HostTransferUI.IsModalOpen || !ReferenceEquals(active.transport, Net.Transport)) {
            Close();
            return;
        }
        bool canInstall = SkinCatalogSlot.CanInstall;
        active.screen.SetInteractable("apply", active.selectedBytes != null && !active.choosing && canInstall);
        active.slotPicker?.SetInteractable("confirm", active.choosing && active.slot != null && !active.installing && canInstall);
    }

    void Closed() {
        pageRequests.Cancel();
        selectionRequests.Cancel();
        pageRequests.Dispose();
        selectionRequests.Dispose();
        OnCancel();
        ClearThumbnails();
        SkinPreviewBooth.Teardown();
        if (inputShield != null) {
            inputShield.SetActive(false);
            UnityEngine.Object.Destroy(inputShield);
            inputShield = null;
        }
        screen = null;
        if (ReferenceEquals(active, this))
            active = null;
        restoreMenu?.Invoke();
        restoreMenu = null;
    }

    public void OnClose() => Close();
    public void OnTabExpie() => ChangeSpecies(0);
    public void OnTabMilky() => ChangeSpecies(1);
    public void OnTabDune() => ChangeSpecies(2);
    public void OnMakeSkin() => Application.OpenURL(SkinCatalogSource.Editor);

    public void OnSource() {
        official = !official;
        Reload();
    }

    void ChangeSpecies(int value) {
        if (value == species)
            return;
        species = value;
        Reload();
    }

    void Reload(string fallbackNotice = null) {
        pageRequests.Cancel();
        pageRequests.Dispose();
        pageRequests = new CancellationTokenSource();
        ClearThumbnails();
        officialIds.Clear();
        localPaths.Clear();
        page = cards = 0;
        pages = 1;
        loading = false;
        ClearSelection();
        screen.ClearSpawned("skinCard");
        ButtonText("source", official ? Lang.Get("skin_catalog_local") : Lang.Get("skin_catalog_official"));
        screen.SetText("title", official ? Lang.Get("skin_catalog_title") : Lang.Get("skin_catalog_local_title"));
        for (int i = 0; i < 3; i++) {
            var image = screen.Get<Image>(new[] { "tabExpie", "tabMilky", "tabDune" }[i]);
            if (image != null)
                image.color = i == species ? GameTheme.SuccessColor : Color.gray;
        }
        LoadPage(fallbackNotice);
    }

    public void OnLoadMore() => LoadPage();

    void LoadPage(string fallbackNotice = null) {
        if (loading || page >= pages || cards >= MaxVisibleCards)
            return;
        if (!official) {
            try {
                string[] paths = SkinCatalogFiles.LocalEntries(species);
                pages = Math.Max(1, (paths.Length + LocalPageSize - 1) / LocalPageSize);
                foreach (string path in paths.Skip(page++ * LocalPageSize).Take(LocalPageSize)) {
                    if (localPaths.Add(path))
                        Spawn(new SkinCatalogSource.Entry { Name = Path.GetFileNameWithoutExtension(path), LocalPath = path });
                }
                if (cards == 0) {
                    string hint = Lang.Get("skin_catalog_local_hint") +
                        SkinCatalogFiles.Species[species];
                    SetStatus(fallbackNotice == null ? hint : fallbackNotice + "\n" + hint);
                } else {
                    SetStatus(fallbackNotice ?? Lang.Get("skin_catalog_select_local"));
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                log.warn("Local skin catalog: " + ex.Message);
                SetStatus(Lang.Get("skin_catalog_local_unavailable"));
            }
            UpdateMore();
            return;
        }

        loading = true;
        UpdateMore();
        if (selected == null)
            SetStatus(Lang.Get("skin_catalog_loading"));
        int next = page + 1;
        int requestedSpecies = species;
        var request = pageRequests.Token;
        Run(Task.Run(() => SkinCatalogSource.Page(requestedSpecies, next, request), request), request, result => {
            loading = false;
            page = next;
            pages = result.Pages;
            foreach (var entry in result.Items) {
                if (cards >= MaxVisibleCards)
                    break;
                if (officialIds.Add(entry.Id))
                    Spawn(entry);
            }
            if (selected == null)
                SetStatus(cards == 0 ? Lang.Get("skin_catalog_empty") :
                    Lang.Get("skin_catalog_select"));
            UpdateMore();
        }, failure => {
            log.warn("Official skin catalog: " + failure.Message);
            if (cards == 0) {
                official = false;
                Reload(Lang.Get("skin_catalog_unavailable"));
            } else {
                loading = false;
                UpdateMore();
                SetStatus(Lang.Get("skin_catalog_next_failed"));
            }
        });
    }

    void Spawn(SkinCatalogSource.Entry entry) {
        var card = screen.Spawn("skinCard");
        if (card == null)
            return;
        cards++;
        card.SetText("skinName", SafeName(entry.Name));
        var label = card.Get<TMP_Text>("skinName");
        if (label != null)
            label.richText = false;
        card.SetText("skinMeta", entry.IsLocal ? Lang.Get("skin_catalog_local_json") : "#" + entry.Id + "  ♥ " + entry.Likes);
        var button = card.Root.GetComponent<Button>() ?? card.Root.GetComponentInChildren<Button>(true);
        button?.onClick.AddListener(() => Select(entry));
        if (!entry.IsLocal && card.Get<Image>("skinThumb") is Image thumb && thumb != null) {
            thumbQueue.Enqueue((entry, thumb));
            if (!thumbWorker)
                Util.StartCoroutine(LoadThumbnails(pageRequests.Token));
        }
    }

    IEnumerator LoadThumbnails(CancellationToken token) {
        thumbWorker = true;
        while (!token.IsCancellationRequested && thumbQueue.Count > 0) {
            var (entry, image) = thumbQueue.Dequeue();
            var task = Task.Run(() => SkinCatalogSource.Thumbnail(entry, token), token);
            yield return WaitFor(task, token, bytes => {
                if (image != null)
                    PaintThumb(image, CreatePreview(bytes), cardThumbnails);
            }, error => log.warn($"Catalog thumbnail #{entry.Id}: {error.Message}"));
        }
        if (!token.IsCancellationRequested)
            thumbWorker = false;
    }

    void ClearThumbnails() {
        thumbQueue.Clear();
        thumbWorker = false;
        ReleaseSprites(cardThumbnails);
    }

    static void PaintThumb(Image image, Sprite sprite, List<Sprite> owned) {
        if (sprite == null)
            return;
        if (image != null) {
            image.sprite = sprite;
            image.color = Color.white;
            image.preserveAspect = true;
            owned.Add(sprite);
        } else {
            UnityEngine.Object.Destroy(sprite.texture);
            UnityEngine.Object.Destroy(sprite);
        }
    }

    static void ReleaseSprites(List<Sprite> sprites) {
        foreach (Sprite sprite in sprites) {
            UnityEngine.Object.Destroy(sprite.texture);
            UnityEngine.Object.Destroy(sprite);
        }
        sprites.Clear();
    }

    internal static GameObject PreviewHostObject() => active?.screen?.GetObject("previewImage");

    void Select(SkinCatalogSource.Entry entry) {
        ClearSelection();
        selected = entry;
        screen.SetText("previewName", SafeName(entry.Name));
        SetStatus(Lang.Get("skin_catalog_checking"));
        int requestedSpecies = species;
        var request = selectionRequests.Token;
        if (!entry.IsLocal) {
            Run(Task.Run(() => SkinCatalogSource.Thumbnail(entry, request), request), request, bytes => {
                SkinPreviewBooth.SetStaticPreview(bytes);
            }, _ => { });
        }
        Run(Task.Run(() => SkinCatalogSource.Download(entry, requestedSpecies, request), request), request, result => {
            if (!SkinEditorArtwork.TryReadPayload(result.Bytes, requestedSpecies, out var art, out var error)) {
                log.warn("Catalog skin data: " + error);
                SetStatus(Lang.Get("skin_catalog_invalid"));
                return;
            }
            ShowAnimatedPreview(art, requestedSpecies, SafeName(entry.Name));
            if (result.Hash != null) {
                entry.Hash = result.Hash;
                _ = Task.Run(() => SkinCatalogFiles.RememberVerified(result.Hash, result.Bytes));
            }
            selectedBytes = result.Bytes;
            screen.SetInteractable("apply", SkinCatalogSlot.CanInstall);
            bool shareable = MpSkinPackage.CanShareCatalogArt(art);
            SetStatus(shareable ? Lang.Get("skin_catalog_ready") :
                Lang.Get("skin_catalog_ready_local"));
        }, failure => {
            log.warn("Skin download: " + failure.Message);
            SetStatus(entry.IsLocal ? Lang.Get("skin_catalog_local_read_failed") :
                Lang.Get("skin_catalog_download_failed"));
        });
    }

    internal static void ShowAnimatedPreview(IReadOnlyDictionary<string, byte[]> art, int species, string name) {
        var right = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        var left = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        var owned = new List<UnityEngine.Object>();
        foreach (var entry in art) {
            if (!entry.Key.StartsWith("Body/", StringComparison.Ordinal) && !entry.Key.StartsWith("Head/", StringComparison.Ordinal))
                continue;
            string key = Path.GetFileNameWithoutExtension(entry.Key);
            if (!SkinArt.TryDecode(entry.Value, key, out var sprite, enforceNetworkLimits: false))
                continue;
            owned.Add(sprite);
            (SkinArt.IsLeft(key) ? left : right)[SkinArt.BaseName(key)] = sprite;
        }
        SkinArt.Link(right, left);
        SkinPreviewBooth.Show(species, name, right, null, owned);
    }

    public void OnApplySkin() {
        if (selectedBytes == null || !SkinCatalogSlot.CanInstall || slotPicker != null)
            return;
        string layout = CUCoreUI.LoadEmbedded(SlotsLayout, typeof(SkinCatalogBrowser).Assembly);
        if (string.IsNullOrEmpty(layout))
            return;
        slotPicker = CUCoreUI.Build(layout, screen.Root.transform.parent, this);
        if (slotPicker == null)
            return;
        slotPicker.Root.transform.SetAsLastSibling();
        slotPicker.Closed += ClosePicker;
        choosing = true;
        slot = null;
        slotPicker.SetText("title", SafeName(selected.Name));
        slotPicker.SetText("subtitle", Lang.Get("skin_catalog_select_slot"));
        slotPicker.SetText("confirm", Lang.Get("skin_catalog_install"));
        slotPicker.SetText("cancel", Lang.Get("skin_catalog_cancel"));
        slotPicker.SetInteractable("confirm", false);
        for (int i = 1; i <= SpriteReplacerPlugin.SlotCount; i++) {
            string target = SlotFolders.SlotId(i);
            string label = string.Format(Lang.Get("skin_catalog_slot"), i);
            var card = slotPicker.Spawn("slotCard");
            if (card == null)
                continue;
            card.SetText("slotLabel", label);
            try {
                string root = SpriteReplacerPlugin.SlotDirectory(target, species);
                string path = SkinEditorArtwork.Find(root);
                if (path != null && SkinEditorArtwork.TryRead(path, species, out var art, out _))
                    PaintThumb(card.Get<Image>("slotThumb"), PreviewFromArt(art, species), slotThumbnails);
                else {
                    string head = Path.Combine(root, "Head");
                    if (Directory.Exists(head)) {
                        string png = Directory.EnumerateFiles(head, "*.png").FirstOrDefault();
                        if (png != null) {
                            SkinCatalogFiles.CheckPath(png);
                            using var file = File.OpenRead(png);
                            PaintThumb(card.Get<Image>("slotThumb"), CreatePreview(SkinCatalogFiles.ReadLimited(
                                file, file.Length, MpSkinRules.MaxEntryBytes)), slotThumbnails);
                        }
                    }
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                log.warn("Slot preview: " + ex.Message);
            }
            card.Root.GetComponent<Button>()?.onClick.AddListener(() => {
                slot = target;
                slotPicker.SetText("subtitle", string.Format(Lang.Get("skin_catalog_replace"), label));
            });
        }
    }

    public void OnCancel() => slotPicker?.Close();

    void ClosePicker() {
        choosing = false;
        slot = null;
        slotPicker = null;
        ReleaseSprites(slotThumbnails);
    }

    public void OnConfirm() {
        if (installing || !choosing || slot == null || selectedBytes == null || !SkinCatalogSlot.CanInstall)
            return;
        installing = true;
        try {
            if (!SkinImporter.InstallCatalog(selectedBytes, slot, species, out var error)) {
                log.warn("Skin catalog install: " + error);
                slotPicker?.SetText("subtitle", Lang.Get("skin_catalog_install_failed"));
                return;
            }
            string installed = string.Format(Lang.Get("skin_catalog_slot"), SlotFolders.Index(slot) + 1);
            OnCancel();
            SkinMenuUI.RefreshCatalogSlots();
            SetStatus(string.Format(Lang.Get("skin_catalog_installed"), installed));
        } catch (Exception ex) {
            log.warn("Skin catalog confirmation: " + ex.Message);
            if (choosing)
                slotPicker?.SetText("subtitle", Lang.Get("skin_catalog_install_failed"));
        } finally {
            installing = false;
        }
    }

    void ClearSelection() {
        selectionRequests.Cancel();
        selectionRequests.Dispose();
        selectionRequests = new CancellationTokenSource();
        selected = null;
        selectedBytes = null;
        OnCancel();
        SkinPreviewBooth.Clear();
        screen.SetText("previewName", Lang.Get("skin_catalog_select"));
        screen.SetInteractable("apply", false);
    }

    void SetStatus(string text) => screen.SetText("previewHint", text);
    void UpdateMore() => screen.SetInteractable("more", !loading && page < pages && cards < MaxVisibleCards);

    void LabelButtons() {
        foreach (string id in new[] { "previewName" }) {
            var label = screen.Get<TMP_Text>(id);
            if (label != null)
                label.richText = false;
        }
        ButtonText("makeSkin", Lang.Get("skin_catalog_editor"));
        ButtonText("more", Lang.Get("skin_catalog_more"));
        ButtonText("apply", Lang.Get("skin_catalog_apply"));
    }

    void ButtonText(string id, string text) {
        var label = screen.GetObject(id)?.GetComponentInChildren<TMP_Text>(true);
        if (label != null)
            label.text = text;
    }

    static string SafeName(string name) {
        name = SessionLog.OneLine(name);
        return name.Length <= 72 ? name : name.Substring(0, 71) + "…";
    }

    internal static Sprite PreviewFromArt(IReadOnlyDictionary<string, byte[]> art, int species) {
        foreach (string name in SkinJsonNames.Species[species][0]) {
            if (name != null && art.TryGetValue("Head/" + name + ".png", out var head))
                return CreatePreview(head);
        }
        foreach (var png in art) {
            if (!SkinArt.IsLeft(Path.GetFileNameWithoutExtension(png.Key)))
                return CreatePreview(png.Value);
        }
        return null;
    }

    static Sprite CreatePreview(byte[] bytes) {
        if (!MpSkinRules.EntrySizeOk(bytes.Length) || !MpSkinRules.TryReadPngSize(bytes, out int w, out int h) || w > 1024 || h > 1024)
            return null;
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
        if (ImageConversion.LoadImage(texture, bytes, true) && texture.width == w && texture.height == h)
            return Sprite.Create(texture, new Rect(0, 0, w, h), Vector2.one * 0.5f);
        UnityEngine.Object.Destroy(texture);
        return null;
    }

    void Run<T>(Task<T> task, CancellationToken token, Action<T> done, Action<Exception> failed) =>
        Util.StartCoroutine(WaitFor(task, token, done, failed));

    IEnumerator WaitFor<T>(Task<T> task, CancellationToken token, Action<T> done, Action<Exception> failed) {
        while (!task.IsCompleted)
            yield return null;
        // Always observe background failures, including requests from a closed screen.
        var error = task.Exception?.GetBaseException();
        if (token.IsCancellationRequested || task.IsCanceled || screen == null || !screen.IsOpen)
            yield break;
        if (error != null) {
            failed(error);
            yield break;
        }
        try {
            done(task.Result);
        } catch (Exception ex) {
            failed(ex);
        }
    }
}

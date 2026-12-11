#if FULLGAME
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Together;

internal static class LoadReconnectLoading {
    static GameObject cacheRoot, template, activeLoading;
    static TextMeshProUGUI label;
    static bool cloned, ownedActivation;
    static int fontSize, displayedSeconds;
    static Image menuCover;
    static Color coverColor;
    static bool holdMenuCover;
    static TMP_FontAsset cachedFont;
    static GameObject inputShield, inputRoot, previousSelection;
    static CanvasGroup loadingInput;
    static bool addedLoadingInput, wasEnabled, wasBlocking, wasInteractable, generationInput;
    static readonly List<(Animator animator, AnimatorUpdateMode mode)> previewAnimators = new();
    static readonly List<AudioSource> previewAudio = new();
    static AudioSource podPreviewAudio;
    static RectTransform pod, character, scanlines;
    static Vector2 podPosition, characterPosition, scanlinePosition;
    static AudioClip cachedPodClip;
    static AudioMixerGroup cachedPodMixer;
    static float cachedPodVolume, cachedPodPitch;
    static bool cachedPodLoop, cachedPodMute, cachedPodScene;
    static bool reportedMissingView;
    static readonly LoadUiVisibility<GameObject> modUi = new(
        root => root != null, root => root.activeSelf, (root, show) => root.SetActive(show));

    static string countdownFormat;
    internal static bool BlocksInput => inputShield != null || LoadReconnect.Waiting || LoadReconnect.HostLoading || SteamLobbyRecovery.Waiting;
    internal static void SuppressUi(GameObject root) => modUi.Suppress(root);
    internal static void ForgetUi(GameObject root) => modUi.Forget(root);

    internal static void RefreshModUi() {
        if (!BlocksInput) {
            modUi.Restore();
            return;
        }
        SuppressUi(UIManager.MP_MENU_BUTTON);
        SuppressUi(UIManager.MP_LINK_BUTTON);
        MenuBigpackHotspot.HideForLoad();
        SkinMenuUI.HideForLoad();
        SkinCatalogBrowser.HideForLoad();
        SkinPreviewBooth.HideForLoad();
    }

    // When the host returns the group to PreGen, retain the stock view for
    // subsequent loads. The live world, canvas and input remain scene-owned.
    internal static void CacheWorldLoading() {
        var world = WorldGeneration.world;
        if (world?.loadingObject == null || world.loadingText == null) return;
        if (cacheRoot == null) {
            cacheRoot = new GameObject("Together native loading template");
            cacheRoot.SetActive(false);
            Object.DontDestroyOnLoad(cacheRoot);
        }
        if (template != null) Object.Destroy(template);
        template = Object.Instantiate(world.loadingObject, cacheRoot.transform, false);
        cachedFont = world.loadingText.font;
        fontSize = (int)world.loadingText.fontSize;
        cachedPodScene = world.biomeDepth == 0 && world.biomeOverride == WorldGeneration.OverrideSceneType.None;
        var audio = world.genPodSource;
        cachedPodClip = audio != null && audio.enabled && cachedPodScene ? audio.clip : null;
        if (cachedPodClip != null) {
            cachedPodMixer = audio.outputAudioMixerGroup;
            cachedPodVolume = audio.volume;
            cachedPodPitch = audio.pitch;
            cachedPodLoop = audio.loop;
            cachedPodMute = audio.mute;
        }
    }

    internal static void Show(int remaining = LoadReconnectWindow.Seconds, string format = null) {
        Hide();
        countdownFormat = format;
        RefreshModUi();
        var world = WorldGeneration.world;
        Transform parent;
        TMP_Text stockText;
        if (world?.loadingObject != null) {
            activeLoading = world.loadingObject;
            ownedActivation = !activeLoading.activeSelf;
            stockText = world.loadingText;
            parent = activeLoading.transform;
        } else {
            var menu = PreRunScript.instance;
            if (menu?.mainCanvas == null) return;
            stockText = menu.saveTimeText != null ? menu.saveTimeText : menu.versionText;
            parent = menu.mainCanvas.transform;
            menuCover = menu.cover;
            if (menuCover != null) coverColor = menuCover.color;
            if (template != null) {
                activeLoading = Object.Instantiate(template, parent, false);
                activeLoading.transform.SetAsLastSibling();
                parent = activeLoading.transform;
                cloned = true;
            } else if (menuCover != null) {
                // A client that has never entered a world has no SampleScene
                // loading hierarchy. Use the menu's stock fade for this wait.
                holdMenuCover = true;
                KeepMenuCover();
            }
        }
        if (activeLoading != null) {
            activeLoading.SetActive(true);
            StartPreview();
        } else if (!reportedMissingView) {
            reportedMissingView = true;
            log.l("LOAD RECONNECT: this menu has no cached world loading view or its generation media; using the stock menu cover.");
        }
        BlockInput(activeLoading != null ? activeLoading : parent.gameObject);

        CreateLabel(parent, cloned && cachedFont != null ? cachedFont : stockText?.font,
            cloned ? fontSize : stockText?.fontSize ?? 20f);
        SetCountdown(remaining);
    }

    static void CreateLabel(Transform parent, TMP_FontAsset font, float size) {
        var hint = new GameObject("Together load countdown", typeof(RectTransform), typeof(TextMeshProUGUI));
        hint.transform.SetParent(parent, false);
        var rect = (RectTransform)hint.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);
        rect.anchoredPosition = new Vector2(-24f, 24f);
        rect.sizeDelta = new Vector2(500f, 40f);
        label = hint.GetComponent<TextMeshProUGUI>();
        label.font = font != null ? font : TMP_Settings.defaultFontAsset;
        label.fontSize = Mathf.Clamp(size, 16f, 24f);
        label.alignment = TextAlignmentOptions.BottomRight;
        label.raycastTarget = false;
        displayedSeconds = -1;
    }

    internal static void Update(int remaining) {
        if (label == null) {
            // The previous scene can unload after the notice arrives. Pick up
            // the stock view in the new scene with the original deadline.
            Show(remaining);
            return;
        }
        SetCountdown(remaining);
    }

    static void StartPreview() {
        foreach (var animator in activeLoading.GetComponentsInChildren<Animator>()) {
            if (!animator.enabled || animator.runtimeAnimatorController == null) continue;
            previewAnimators.Add((animator, animator.updateMode));
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
        }
        foreach (var audio in activeLoading.GetComponentsInChildren<AudioSource>()) {
            if (!audio.enabled || audio.clip == null || audio.isPlaying) continue;
            audio.Play();
            previewAudio.Add(audio);
        }
        // The stock layer-zero pod scene animates these images in WorldGeneration.Update.
        // Drive only the visible rects while the old simulation is paused.
        if (!cachedPodScene) return;
        pod = activeLoading.transform.Find("GenPod") as RectTransform;
        character = activeLoading.transform.Find("GenCharacter") as RectTransform;
        scanlines = activeLoading.transform.Find("GenOver") as RectTransform;
        if (pod != null) podPosition = pod.anchoredPosition;
        if (character != null) characterPosition = character.anchoredPosition;
        if (scanlines != null) scanlinePosition = scanlines.anchoredPosition;
        if (cachedPodClip != null) {
            // GenAudio is a separate stock object, driven by worldgen. Use its clip and mix
            // settings on the preview so the paused World's Update cannot stop the sound.
            podPreviewAudio = activeLoading.AddComponent<AudioSource>();
            podPreviewAudio.playOnAwake = false;
            podPreviewAudio.clip = cachedPodClip;
            podPreviewAudio.outputAudioMixerGroup = cachedPodMixer;
            podPreviewAudio.volume = cachedPodVolume;
            podPreviewAudio.pitch = cachedPodPitch;
            podPreviewAudio.loop = cachedPodLoop;
            podPreviewAudio.mute = cachedPodMute;
            podPreviewAudio.Play();
        }
    }

    static void StopPreview() {
        foreach (var (animator, mode) in previewAnimators)
            if (animator != null) animator.updateMode = mode;
        previewAnimators.Clear();
        foreach (var audio in previewAudio)
            if (audio != null) audio.Stop();
        previewAudio.Clear();
        if (podPreviewAudio != null) {
            podPreviewAudio.Stop();
            Object.Destroy(podPreviewAudio);
        }
        podPreviewAudio = null;
        if (pod != null) pod.anchoredPosition = podPosition;
        if (character != null) character.anchoredPosition = characterPosition;
        if (scanlines != null) scanlines.anchoredPosition = scanlinePosition;
        pod = character = scanlines = null;
    }

    internal static void Tick() {
        if (inputShield != null && (inputRoot == null || (generationInput && !inputRoot.activeSelf))) ClearInput();
        RefreshModUi();
        if (activeLoading == null || !cachedPodScene) return;
        float time = Time.unscaledTime;
        float shake = -4.5f + 4.5f * Mathf.Sin(time * 83f);
        if (pod != null) pod.anchoredPosition = new Vector2(shake, podPosition.y);
        if (character != null) character.anchoredPosition = new Vector2(shake, characterPosition.y);
        if (scanlines != null)
            scanlines.anchoredPosition = new Vector2(scanlinePosition.x, scanlines.sizeDelta.y * .4f * Mathf.Sin(time * 57f));
    }

    internal static void BlockHostMenuInput() {
        RefreshModUi();
        var menu = PreRunScript.instance;
        if (menu != null && menu.mainCanvas != null) BlockInput(menu.mainCanvas.gameObject);
    }

    internal static void BlockInput(GameObject root, bool duringGeneration = false) {
        if (root == inputRoot && inputShield != null) {
            generationInput = duringGeneration;
            return;
        }
        ClearInput();
        if (root == null) return;
        ReturnToSingleplayerUI.Close(playSound: false);
        inputRoot = root;
        generationInput = duringGeneration;
        loadingInput = root.GetComponent<CanvasGroup>();
        addedLoadingInput = loadingInput == null;
        if (addedLoadingInput) loadingInput = root.AddComponent<CanvasGroup>();
        wasEnabled = loadingInput.enabled;
        wasBlocking = loadingInput.blocksRaycasts;
        wasInteractable = loadingInput.interactable;
        loadingInput.enabled = loadingInput.blocksRaycasts = true;
        loadingInput.interactable = false;

        if (EventSystem.current != null) {
            previousSelection = EventSystem.current.currentSelectedGameObject;
            EventSystem.current.SetSelectedGameObject(null);
        }
        inputShield = new GameObject("Together loading input shield", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
        var canvas = inputShield.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = short.MaxValue;
        var blocker = new GameObject("Raycast target", typeof(RectTransform), typeof(Image));
        var rect = blocker.GetComponent<RectTransform>();
        rect.SetParent(inputShield.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var image = blocker.GetComponent<Image>();
        image.color = Color.clear;
        image.raycastTarget = true;
        image.canvasRenderer.cullTransparentMesh = false;
        RefreshModUi();
    }

    static void ClearInput() {
        if (inputShield != null) {
            inputShield.SetActive(false);
            Object.Destroy(inputShield);
        }
        if (loadingInput != null) {
            loadingInput.interactable = wasInteractable;
            loadingInput.blocksRaycasts = wasBlocking;
            loadingInput.enabled = wasEnabled;
            if (addedLoadingInput) {
                loadingInput.enabled = false;
                Object.Destroy(loadingInput);
            }
        }
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject == null &&
            previousSelection != null && previousSelection.activeInHierarchy)
            EventSystem.current.SetSelectedGameObject(previousSelection);
        inputRoot = inputShield = previousSelection = null;
        loadingInput = null;
        generationInput = false;
    }

    static void SetCountdown(int remaining) {
        if (displayedSeconds == remaining) return;
        displayedSeconds = remaining;
        if (label != null) label.text = string.Format(countdownFormat ?? Lang.Get("load_reconnect_countdown"), remaining);
    }

    internal static void HideLabel() {
        if (label != null) {
            label.gameObject.SetActive(false);
            Object.Destroy(label.gameObject);
        }
        label = null;
    }

    internal static void HandOff(GameObject nextWorldLoading, TMP_Text stockText, bool waitingForBaseline, int remaining) {
        var hint = label;
        label = null;
        Hide(nextWorldLoading);
        BlockInput(nextWorldLoading, duringGeneration: true);
        if (!waitingForBaseline) {
            if (hint != null) Object.Destroy(hint.gameObject);
            return;
        }
        if (hint == null) CreateLabel(nextWorldLoading.transform, stockText?.font, stockText?.fontSize ?? 20f);
        else {
            hint.rectTransform.SetParent(nextWorldLoading.transform, false);
            hint.rectTransform.anchoredPosition = new Vector2(-24f, 24f);
            label = hint;
        }
        Update(remaining);
    }

    internal static void Hide(GameObject nextWorldLoading = null, bool keepGenerationInput = false) {
        HideLabel();
        StopPreview();
        if (!(keepGenerationInput && generationInput)) ClearInput();
        if (menuCover != null) menuCover.color = coverColor;
        menuCover = null;
        holdMenuCover = false;
        if (activeLoading != null && activeLoading != nextWorldLoading) {
            if (cloned) {
                activeLoading.SetActive(false);
                Object.Destroy(activeLoading);
            } else if (ownedActivation) activeLoading.SetActive(false);
        }
        activeLoading = null;
        cloned = ownedActivation = false;
    }

    [HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.Update))]
    static class HoldStockMenuCover {
        static void Postfix() => KeepMenuCover();
    }

    static void KeepMenuCover() {
        if (holdMenuCover && menuCover != null) menuCover.color = Color.black;
    }
}
#endif

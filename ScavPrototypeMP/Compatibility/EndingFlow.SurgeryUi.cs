#if FULLGAME
using System.Diagnostics;
using UnityEngine;

namespace Together;

internal static partial class EndingFlow {
    const string SurgeryScreenPath = "Special/CargoMinigame";
    static WorldGeneration surgeryUiWorld;
    static MinigameBase surgeryUiBase;
    static ResourceRequest surgeryPreload;
    static GameObject surgeryPrefab, surgeryStagingRoot, stagedSurgeryScreen;
    static long surgeryLoadStarted, surgeryFrameTick;
    static int surgeryOpenQueuedAt = -1;

    static void ResetSurgeryUi() {
        if (surgeryStagingRoot != null) Object.Destroy(surgeryStagingRoot);
        surgeryStagingRoot = stagedSurgeryScreen = surgeryPrefab = null;
        surgeryPreload = null;
        surgeryUiBase = null;
        surgeryUiWorld = null;
        surgeryFrameTick = 0;
        surgeryOpenQueuedAt = -1;
    }

    static void TickSurgeryUi() {
        var world = WorldGeneration.world;
        var game = MinigameBase.main;
        if (world.biomeDepth != 11 || world.doingRegen || world.instantiatingWorld ||
            State.completed || State.phase == EndingPhase.Finished || State.phase == EndingPhase.Failed || PlayerCamera.main == null ||
            game == null || game.minigameScreen == null) {
            ResetSurgeryUi();
            return;
        }

        if (surgeryUiWorld != world || surgeryUiBase != game) {
            ResetSurgeryUi();
            surgeryUiWorld = world;
            surgeryUiBase = game;
            surgeryLoadStarted = Stopwatch.GetTimestamp();
            surgeryPreload = Resources.LoadAsync<GameObject>(SurgeryScreenPath);
            LogSurgeryStall("preload-request", surgeryLoadStarted);
            return;
        }

        if (Net.IsServer && State.phase == EndingPhase.Surgery) {
            long previous = surgeryFrameTick;
            surgeryFrameTick = Stopwatch.GetTimestamp();
            if (previous != 0) LogSurgeryStall("frame-gap", previous, surgeryFrameTick);
        } else surgeryFrameTick = 0;

        if (surgeryPreload != null) {
            if (!surgeryPreload.isDone) return;
            surgeryPrefab = surgeryPreload.asset as GameObject;
            surgeryPreload = null;
            if (surgeryPrefab == null) {
                log.warn($"[surgery] preload failed resource={SurgeryScreenPath}");
                return;
            }
            long started = Stopwatch.GetTimestamp();
            surgeryStagingRoot = new GameObject("TogetherSurgeryStaging", typeof(RectTransform));
            surgeryStagingRoot.SetActive(false);
            surgeryStagingRoot.transform.SetParent(game.minigameScreen, false);
            stagedSurgeryScreen = Object.Instantiate(surgeryPrefab, surgeryStagingRoot.transform, false);
            LogSurgeryStall("prepare-screen", started);
            log.l($"[surgery] preload complete elapsedMs={ElapsedSurgeryMs(surgeryLoadStarted, started):F1}");
            return;
        }

        var patient = LocalSurgeon ? KeyPlayer?.body : null;
        if (patient == null || !patient.alive || EndLabScript.instance == null || surgeryPrefab == null ||
            game.currentMinigame != null || UIInGame.SpectatorModeActive) {
            surgeryOpenQueuedAt = -1;
            return;
        }
        // Give the Steam and network Update loops a normal turn between authorization and opening.
        if (surgeryOpenQueuedAt < 0) { surgeryOpenQueuedAt = Time.frameCount; return; }
        if (surgeryOpenQueuedAt == Time.frameCount) return;
        surgeryOpenQueuedAt = -1;
        long openStarted = Stopwatch.GetTimestamp();
        try { game.StartMinigame(new CargoMinigame(patient.limbs[2]), null); }
        finally { LogSurgeryStall("open-screen", openStarted); }
    }

    internal static bool TryCreateSurgeryScreen(MinigameBase game, string resourceId) {
        if (!Active || resourceId != SurgeryScreenPath || game != surgeryUiBase || surgeryPrefab == null ||
            game.currentMinigame is not CargoMinigame) return false;

        var screen = stagedSurgeryScreen;
        if (screen != null) {
            stagedSurgeryScreen = null;
            screen.transform.SetParent(game.minigameScreen, false);
            Object.Destroy(surgeryStagingRoot);
            surgeryStagingRoot = null;
        } else screen = Object.Instantiate(surgeryPrefab, game.minigameScreen, false);
        screen.transform.SetSiblingIndex(0);
        game.spawnedMiniGame = screen.transform;
        return true;
    }

    static double ElapsedSurgeryMs(long start, long end) => (end - start) * 1000d / Stopwatch.Frequency;

    static void LogSurgeryStall(string step, long started, long ended = 0) {
        if (!Net.IsServer) return;
        double ms = ElapsedSurgeryMs(started, ended == 0 ? Stopwatch.GetTimestamp() : ended);
        if (ms < 250d) return;
        string detail = $"ui stall={ms:F1}ms step={step} phase={State.phase}";
        log.warn("[surgery] " + detail);
        SessionLog.Event("SURGERY STALL", detail);
    }
}
#endif

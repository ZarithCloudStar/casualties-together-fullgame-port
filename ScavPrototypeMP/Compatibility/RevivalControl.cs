#if FULLGAME
using System.Collections.Generic;
using CasualtiesTogetherUtils;
using UnityEngine;

namespace Together;

internal static class RevivalControl {
    internal enum Path { NewBody, Revive, Heal, Merchant, Respawn, LayerTransition, Laboratory }
    static readonly Dictionary<ScavPlayer, (Body body, Path path)> pending = new();
    static readonly List<ScavPlayer> processed = new();
    static Body observedBody;
    static WorldGeneration observedWorld;
    static int observedDepth;
    static bool observedAlive, observedStable, observedLaboratory, restoreLocal;
    static Path localPath;

    internal static void Queue(ScavPlayer player, Path path) {
        if (!Util.GameIsFull() || !Net.IsServer || player?.body == null) return;
        pending[player] = (player.body, path);
    }

    static bool Stable(WorldGeneration world) => world != null && Util.IsInWorld() &&
        !world.generatingWorld && !world.instantiatingWorld && !world.doingRegen &&
        !SharedMain.LocalWorldIsGenerating && !DeferredPlayerSaveRestore.InProgress;

    static void RestoreMovement(Body body) {
        body.forceNoMovement = false;
        body.forceWalk = false;
        body.moveDir = Vector2.zero;
        body.SetVelocity(Vector2.zero);
        body.ForceStand();
    }

    internal static void Tick() {
        if (!Net.IsRunning || !Util.GameIsFull()) {
            pending.Clear();
            observedBody = null;
            observedWorld = null;
            observedAlive = observedStable = observedLaboratory = restoreLocal = false;
            return;
        }
        var world = WorldGeneration.world;
        var player = ScavPlayer.LocalPlayer;
        var body = player?.body;
        bool alive = body != null && body.alive;
        bool stable = Stable(world);
        int depth = world != null ? world.biomeDepth : 0;
        bool layerChanged = observedWorld != world || observedDepth != depth || (stable && !observedStable && observedAlive);
        if (alive && (!observedAlive || observedBody != body || layerChanged)) {
            localPath = observedBody != body ? Path.NewBody : layerChanged ? Path.LayerTransition : Path.Revive;
            restoreLocal = true;
        }
        observedWorld = world;
        observedDepth = depth;
        observedBody = body;
        observedAlive = alive;
        observedStable = stable;
        if (!alive) restoreLocal = false;

        if (!stable || EndingFlow.BlocksRevivalControl || LoadReconnect.HoldClientSimulation ||
            SteamLobbyRecovery.Waiting) return;
        foreach (var entry in pending) {
            var target = entry.Key;
            var queued = entry.Value;
            processed.Add(target);
            if (target == null || target.body != queued.body || !queued.body.alive) continue;
            if (target == player) {
                localPath = queued.path;
                restoreLocal = true;
            } else {
                RestoreMovement(queued.body);
                Log(queued.path, queued.body, null, world);
            }
        }
        foreach (var target in processed) pending.Remove(target);
        processed.Clear();

        var cam = PlayerCamera.main;
        bool laboratory = EndingFlow.State.phase == EndingPhase.Laboratory && world.biomeDepth == 11;
        if (!alive || cam == null) { observedLaboratory = false; return; }
        bool enteredLaboratory = laboratory && !observedLaboratory;
        observedLaboratory = laboratory;
        if (laboratory && (enteredLaboratory || restoreLocal || cam.didDeathScreen || world.cutsceneActive ||
            (!UIInGame.SpectatorModeActive && cam.body != body)))
            RestoreLocal(Path.Laboratory, body, cam, world);
        else if (restoreLocal) RestoreLocal(localPath, body, cam, world);
    }

    static void RestoreLocal(Path path, Body body, PlayerCamera cam, WorldGeneration world) {
        restoreLocal = false;
        if (UIInGame.SpectatorModeActive) UIInGame.StopSpectatorMode();
        cam.body = body;
        if (cam.didDeathScreen) cam.HandleDeathScreen();
        RestoreMovement(body);
        world.cutsceneActive = false;
        ScrollableText.ForceClose();
        if (world.cutsceneUnder != null) world.cutsceneUnder.gameObject.SetActive(false);
        if (world.cutsceneOver != null) world.cutsceneOver.gameObject.SetActive(false);
        var dark = GlobalDark.main;
        if (dark != null) {
            dark.SetStayDark(false);
            dark.SetSpeedMultiplier(1f);
            dark.darkening = false;
            if (dark.image != null) dark.SetDarkAmount(0f);
            else dark.darkProgress = 0f;
        }
        Log(path, body, cam, world);
    }

    static void Log(Path path, Body body, PlayerCamera cam, WorldGeneration world) =>
        log.l($"[revival] path={path} alive={body.alive} forceNoMovement={body.forceNoMovement} forceWalk={body.forceWalk} didDeathScreen={cam?.didDeathScreen} spectator={cam != null && UIInGame.SpectatorModeActive} cutsceneActive={world.cutsceneActive} dark={GlobalDark.main?.image?.color.a}");
}
#endif

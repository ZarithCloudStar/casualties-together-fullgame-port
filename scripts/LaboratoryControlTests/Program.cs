using System;
using UnityEngine;

namespace UnityEngine {
    struct Vector2 {
        internal int value;
        internal static Vector2 zero => default;
    }
}

// Test doubles for the game's state and UI operations used by the shipping method.
namespace CasualtiesTogetherUtils {
    static class Util {
        internal static bool InWorld = true;
        internal static bool IsInWorld() => InWorld;
        internal static bool GameIsFull() => true;
    }
}

namespace Together {
    enum EndingPhase { Exploring, Breach, Laboratory, Escape, Surgery, Escaping, Narrative, Finished }
    sealed class EndingState {
        internal EndingPhase phase;
        internal bool completed;
    }

    static partial class EndingFlow {
        internal static EndingState State = new();
        internal static bool BlocksRevivalControl => State.completed || State.phase is EndingPhase.Breach or
            EndingPhase.Escape or EndingPhase.Surgery or EndingPhase.Escaping or EndingPhase.Narrative or EndingPhase.Finished;
        internal static void ApplyForTest() => RevivalControl.Tick();
    }

    static class Net {
        internal static bool IsRunning = true, IsServer = true;
    }
    static class DeferredPlayerSaveRestore {
        internal static bool InProgress => false;
    }
    static class LoadReconnect {
        internal static bool HoldClientSimulation => false;
    }
    static class SteamLobbyRecovery {
        internal static bool Waiting => false;
    }
    sealed class Body {
        internal bool alive, forceNoMovement, forceWalk;
        internal Vector2 moveDir, velocity;
        internal int stands;
        internal void SetVelocity(Vector2 next) => velocity = next;
        internal void ForceStand() => stands++;
    }
    sealed class ScavPlayer {
        internal static ScavPlayer LocalPlayer = new();
        internal Body body;
    }
    sealed class PlayerCamera {
        internal static PlayerCamera main = new();
        internal Body body;
        internal bool didDeathScreen;
        internal int deathScreenExits;
        internal void HandleDeathScreen() {
            if (!body.alive || UIInGame.SpectatorModeActive)
                throw new InvalidOperationException("Camera must follow the living local body before death-screen exit.");
            didDeathScreen = false;
            deathScreenExits++;
        }
    }
    static class UIInGame {
        internal static bool SpectatorModeActive;
        internal static void StopSpectatorMode() => SpectatorModeActive = false;
    }
    static class SharedMain {
        internal static bool LocalWorldIsGenerating;
    }
    sealed class WorldGeneration {
        internal static WorldGeneration world = new();
        internal int biomeDepth = 11;
        internal bool generatingWorld, doingRegen, instantiatingWorld, cutsceneActive;
        internal Layer cutsceneUnder = new(), cutsceneOver = new();
    }
    sealed class Layer {
        internal Layer gameObject => this;
        internal bool active = true;
        internal void SetActive(bool value) => active = value;
    }
    static class ScrollableText {
        internal static int CloseCount;
        internal static void ForceClose() => CloseCount++;
    }
    sealed class GlobalDark {
        internal static GlobalDark main = new();
        internal bool stayDark = true, darkening = true;
        internal float speed = .05f, darkProgress = 1f;
        internal Image image = new();
        internal void SetStayDark(bool value) => stayDark = value;
        internal void SetSpeedMultiplier(float value) => speed = value;
        internal void SetDarkAmount(float value) => darkProgress = image.color.a = value;
    }
    sealed class Image {
        internal Color color = new();
    }
    sealed class Color {
        internal float a = 1f;
    }
    static class log {
        internal static int Writes;
        internal static int Heals;
        internal static string Last;
        internal static void l(string message) {
            Writes++;
            Last = message;
            if (message.Contains("path=Heal ")) Heals++;
        }
    }

    static class Program {
        static void Check(bool condition, string message) {
            if (!condition) throw new Exception(message);
        }

        static void Main() {
            var cam = PlayerCamera.main;
            var world = WorldGeneration.world;
            var dark = GlobalDark.main;
            var local = ScavPlayer.LocalPlayer;
            var dead = new Body { forceNoMovement = true };
            local.body = dead;
            cam.body = dead;
            cam.didDeathScreen = UIInGame.SpectatorModeActive = world.cutsceneActive = true;

            EndingFlow.State.phase = EndingPhase.Laboratory;
            EndingFlow.ApplyForTest();
            Check(dead.forceNoMovement && cam.didDeathScreen && dark.stayDark && log.Writes == 0,
                "A phase packet must not restore a still-dead guest.");
            local.body = new Body { alive = true, forceNoMovement = true };
            var revived = local.body;
            world.generatingWorld = true;
            EndingFlow.ApplyForTest();
            world.generatingWorld = false;
            CasualtiesTogetherUtils.Util.InWorld = false;
            EndingFlow.ApplyForTest();
            CasualtiesTogetherUtils.Util.InWorld = true;
            world.doingRegen = true;
            EndingFlow.ApplyForTest();
            world.doingRegen = false;
            world.instantiatingWorld = true;
            EndingFlow.ApplyForTest();
            world.instantiatingWorld = false;
            SharedMain.LocalWorldIsGenerating = true;
            EndingFlow.ApplyForTest();
            SharedMain.LocalWorldIsGenerating = false;
            Check(revived.forceNoMovement && cam.body == dead && log.Writes == 0,
                "Recovery must wait until Layer 11 is stable and in world.");

            EndingFlow.ApplyForTest();
            Check(cam.body == revived && !revived.forceNoMovement && !revived.forceWalk && dead.forceNoMovement,
                "Restore input on the revived local body and leave the old body alone.");
            Check(!cam.didDeathScreen && !UIInGame.SpectatorModeActive && cam.deathScreenExits == 1,
                "Exit spectator and run the vanilla death-screen cleanup.");
            Check(!world.cutsceneActive && !world.cutsceneUnder.active && !world.cutsceneOver.active &&
                ScrollableText.CloseCount == 1, "Clear the residual cutscene and close its cover.");
            Check(!dark.stayDark && !dark.darkening && dark.speed == 1f &&
                dark.darkProgress == 0f && dark.image.color.a == 0f, "Clear both the fade animation and its visible alpha.");

            revived.forceWalk = true;
            dark.darkening = true;
            EndingFlow.ApplyForTest();
            Check(revived.forceWalk && !revived.forceNoMovement && dark.darkening &&
                ScrollableText.CloseCount == 1 && log.Writes == 1,
                "Ordinary lab ticks preserve a later intentional flag without resetting overlays or repeating the log.");

            // The reported client had already closed its death screen before the repair.
            revived = local.body = new Body { alive = true, forceNoMovement = true };
            EndingFlow.ApplyForTest();
            Check(cam.body == revived && !revived.forceNoMovement && cam.deathScreenExits == 1 &&
                !dark.darkening && log.Writes == 2, "Restore a replacement body even after native death-screen exit.");

            cam.didDeathScreen = world.cutsceneActive = true;
            revived.forceNoMovement = true;
            revived.forceWalk = false;
            dark.darkening = true;
            foreach (var phase in new[] { EndingPhase.Escape, EndingPhase.Surgery, EndingPhase.Escaping,
                EndingPhase.Narrative, EndingPhase.Finished }) {
                EndingFlow.State.phase = phase;
                EndingFlow.ApplyForTest();
                Check(revived.forceNoMovement && !revived.forceWalk && cam.didDeathScreen &&
                    world.cutsceneActive && dark.darkening && log.Writes == 2, $"Recovery must leave {phase} alone.");
            }
            EndingFlow.State.phase = EndingPhase.Laboratory;
            EndingFlow.State.completed = true;
            EndingFlow.ApplyForTest();
            Check(revived.forceNoMovement && world.cutsceneActive && log.Writes == 2,
                "A completed ending must stay locked even with a Laboratory phase value.");

            EndingFlow.State.completed = false;
            EndingFlow.State.phase = EndingPhase.Exploring;
            world.biomeDepth = 6;
            revived.alive = false;
            EndingFlow.ApplyForTest();
            revived.alive = true;
            EndingFlow.ApplyForTest();
            Check(cam.body == revived && !revived.forceNoMovement && !revived.forceWalk &&
                !world.cutsceneActive && !cam.didDeathScreen && !dark.darkening, "A normal same-body revival restores local control.");
            Check(log.Last.Contains("path=Revive"), "Report same-body revival.");

            var guest = new ScavPlayer {
                body = new Body { alive = true, forceNoMovement = true, forceWalk = true,
                    moveDir = new Vector2 { value = 2 }, velocity = new Vector2 { value = 3 } }
            };
            RevivalControl.Queue(guest, RevivalControl.Path.Heal);
            world.doingRegen = true;
            EndingFlow.ApplyForTest();
            Check(guest.body.forceNoMovement && guest.body.stands == 0, "Defer server recovery until world generation finishes.");
            world.doingRegen = false;
            EndingFlow.ApplyForTest();
            Check(!guest.body.forceNoMovement && !guest.body.forceWalk && guest.body.moveDir.value == 0 &&
                guest.body.velocity.value == 0 && guest.body.stands == 1 && log.Heals == 1,
                "A healed guest must regain movement with zero input and momentum.");
            guest.body.forceNoMovement = true;
            RevivalControl.Queue(guest, RevivalControl.Path.Merchant);
            EndingFlow.ApplyForTest();
            Check(!guest.body.forceNoMovement && log.Last.Contains("path=Merchant"), "Apply the merchant respawn path.");

            world.generatingWorld = true;
            EndingFlow.ApplyForTest();
            revived.forceWalk = revived.forceNoMovement = true;
            world.generatingWorld = false;
            EndingFlow.ApplyForTest();
            Check(!revived.forceWalk && !revived.forceNoMovement && log.Last.Contains("path=LayerTransition"),
                "An ordinary layer transition restores movement, including jumping, even on the same body.");
            revived = local.body = new Body { alive = true, forceWalk = true, forceNoMovement = true };
            EndingFlow.ApplyForTest();
            Check(cam.body == revived && !revived.forceWalk && !revived.forceNoMovement &&
                log.Last.Contains("path=NewBody"), "A newly bound body outside the laboratory must gain local control.");
            Console.WriteLine("Laboratory and general revival control regressions passed.");
        }
    }
}

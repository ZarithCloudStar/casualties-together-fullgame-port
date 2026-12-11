using System;
using System.Diagnostics;
using UnityEngine;

namespace UnityEngine {
    internal class Object {
        internal static int Clones;
        internal static GameObject Instantiate(GameObject prefab, Transform parent, bool worldPositionStays) {
            Clones++;
            var clone = new GameObject(prefab.Name);
            clone.transform.SetParent(parent, worldPositionStays);
            return clone;
        }
        internal static void Destroy(GameObject target) => target.Destroyed = true;
    }
    internal sealed class GameObject : Object {
        internal readonly string Name;
        internal readonly Transform transform;
        internal bool Active = true, Destroyed;
        internal GameObject(string name, params Type[] components) {
            Name = name;
            transform = new Transform(this);
        }
        internal void SetActive(bool active) => Active = active;
    }
    internal class Transform {
        internal readonly GameObject Owner;
        internal Transform Parent;
        internal int Index = -1;
        internal Transform(GameObject owner) => Owner = owner;
        internal void SetParent(Transform parent, bool worldPositionStays) => Parent = parent;
        internal void SetSiblingIndex(int index) => Index = index;
    }
    internal sealed class RectTransform : Transform {
        internal RectTransform(GameObject owner) : base(owner) { }
    }
    internal sealed class ResourceRequest {
        internal bool isDone;
        internal Object asset;
    }
    internal static class Resources {
        internal static int Loads;
        internal static ResourceRequest Pending;
        internal static ResourceRequest LoadAsync<T>(string path) {
            if (path != "Special/CargoMinigame") throw new InvalidOperationException(path);
            Loads++;
            return Pending = new ResourceRequest();
        }
    }
    internal static class Time {
        internal static int frameCount;
    }
}

namespace Together {
    internal enum EndingPhase { Laboratory, Surgery, Finished, Failed }
    internal sealed class StateData {
        internal EndingPhase phase;
        internal bool completed;
    }
    internal static partial class EndingFlow {
        internal static StateData State = new();
        internal static bool Active = true, LocalSurgeon;
        internal static ScavPlayer KeyPlayer = new();
        internal static void TickForTest() => TickSurgeryUi();
        internal static void ResetForTest() => ResetSurgeryUi();
        internal static void MeasureForTest(int milliseconds) {
            const long started = 1;
            LogSurgeryStall("test", started, started + (long)(milliseconds * (Stopwatch.Frequency / 1000d)));
        }
    }
    internal sealed class WorldGeneration {
        internal static WorldGeneration world = new();
        internal int biomeDepth = 10;
        internal bool doingRegen, instantiatingWorld;
    }
    internal sealed class PlayerCamera {
        internal static PlayerCamera main = new();
    }
    internal sealed class EndLabScript {
        internal static EndLabScript instance = new();
    }
    internal sealed class ScavPlayer {
        internal Body body = new();
    }
    internal sealed class Body {
        internal bool alive = true;
        internal object[] limbs = { new(), new(), new() };
    }
    internal sealed class CargoMinigame {
        internal readonly object Limb;
        internal CargoMinigame(object limb) => Limb = limb;
    }
    internal sealed class MinigameBase {
        internal static MinigameBase main = new();
        internal Transform minigameScreen = new GameObject("Minigame").transform;
        internal object currentMinigame;
        internal Transform spawnedMiniGame;
        internal int Opens;
        internal void StartMinigame(CargoMinigame game, object item) {
            currentMinigame = game;
            if (!EndingFlow.TryCreateSurgeryScreen(this, "Special/CargoMinigame"))
                throw new InvalidOperationException("Cold CreateScreen fallback reached.");
            Opens++;
        }
    }
    internal static class UIInGame {
        internal static bool SpectatorModeActive;
    }
    internal static class Net {
        internal static bool IsServer = true;
    }
    internal static class SessionLog {
        internal static int Stalls;
        internal static void Event(string name, string detail) => Stalls++;
    }
    internal static class log {
        internal static string LastWarning;
        internal static void l(string message) { }
        internal static void warn(string message) => LastWarning = message;
    }

    static class Program {
        static void Check(bool condition, string message) {
            if (!condition) throw new Exception(message);
        }

        static void NextFrame() {
            Time.frameCount++;
            EndingFlow.TickForTest();
        }

        static void Main() {
            var world = WorldGeneration.world;
            var game = MinigameBase.main;
            NextFrame();
            Check(Resources.Loads == 0, "Layer 10 must not load the surgery resource.");
            world.biomeDepth = 11;
            world.instantiatingWorld = true;
            NextFrame();
            world.instantiatingWorld = false;
            world.doingRegen = true;
            NextFrame();
            Check(Resources.Loads == 0, "World transitions must not start warming the screen.");
            world.doingRegen = false;
            NextFrame();
            Check(Resources.Loads == 1 && game.Opens == 0, "Laboratory entry must request the asset before authorization.");

            EndingFlow.LocalSurgeon = true;
            EndingFlow.State.phase = EndingPhase.Surgery;
            NextFrame();
            Check(Resources.Loads == 1 && game.Opens == 0, "Do not load synchronously or start while async loading is pending.");
            Resources.Pending.asset = new GameObject("Cargo prefab");
            Resources.Pending.isDone = true;
            NextFrame();
            Check(UnityEngine.Object.Clones == 1 && game.Opens == 0, "Warm exactly one screen before opening.");
            Check(!EndingFlow.TryCreateSurgeryScreen(game, "Special/CargoMinigame") &&
                !EndingFlow.TryCreateSurgeryScreen(game, "Special/OtherMinigame"), "Leave unrelated CreateScreen calls alone.");
            NextFrame();
            EndingFlow.TickForTest();
            Check(game.Opens == 0, "Do not open in the frame that queues the screen.");
            UIInGame.SpectatorModeActive = true;
            NextFrame();
            Check(game.Opens == 0, "Spectating invalidates the queued open.");
            UIInGame.SpectatorModeActive = false;
            NextFrame();
            NextFrame();
            Check(game.Opens == 1 && UnityEngine.Object.Clones == 1 && game.spawnedMiniGame.Index == 0 &&
                game.spawnedMiniGame.Parent == game.minigameScreen &&
                ((CargoMinigame)game.currentMinigame).Limb == EndingFlow.KeyPlayer.body.limbs[2],
                "Reuse the prepared screen, parent it to the native UI and bind the authorized patient.");
            NextFrame();
            Check(game.Opens == 1, "A live screen must not open twice.");
            game.currentMinigame = null;
            NextFrame();
            NextFrame();
            Check(game.Opens == 2 && UnityEngine.Object.Clones == 2 && Resources.Loads == 1,
                "Reopening needs a fresh instance from the cached prefab.");

            game.currentMinigame = null;
            NextFrame();
            EndingFlow.LocalSurgeon = false;
            NextFrame();
            Check(game.Opens == 2, "Revoked authorization cancels the queued opening.");
            EndingFlow.State.phase = EndingPhase.Finished;
            EndingFlow.State.completed = true;
            NextFrame();
            EndingFlow.State.completed = false;
            EndingFlow.State.phase = EndingPhase.Laboratory;
            NextFrame();
            Check(Resources.Loads == 2, "Settlement released the cached screen.");
            EndingFlow.ResetForTest();

            int stalls = SessionLog.Stalls;
            EndingFlow.MeasureForTest(100);
            Check(SessionLog.Stalls == stalls, "Ordinary frames must not generate stall logs.");
            EndingFlow.MeasureForTest(300);
            Check(SessionLog.Stalls == stalls + 1 && log.LastWarning.Contains("ui stall=") &&
                log.LastWarning.Contains("step=test"), "Record the host stall with its step in both logs.");
            Net.IsServer = false;
            EndingFlow.MeasureForTest(300);
            Check(SessionLog.Stalls == stalls + 1, "Do not emit host watchdog diagnostics on guests.");
            Console.WriteLine("Surgery UI preload, deferred opening and host watchdog checks passed.");
        }
    }
}

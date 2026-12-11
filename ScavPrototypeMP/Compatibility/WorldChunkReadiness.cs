#if FULLGAME
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CasualtiesTogetherUtils;
using HarmonyLib;
using UnityEngine;

namespace Together;

internal static class WorldChunkReadiness {
    sealed class Deferred {
        internal ushort[,] Grid;
        internal readonly HashSet<Vector2Int> Chunks = new();
    }

    static readonly ConditionalWeakTable<WorldGeneration, Deferred> Pending = new();
    static bool MultiplayerWorld => Net.IsRunning && Util.GameIsFull();

    static bool Ready(WorldGeneration world, Vector2Int chunk) {
        int x = chunk.x, y = chunk.y, size = WorldGeneration.CHUNKSIZE;
        var grid = world.worldBlocks;
        var chunks = world.chunks;
        var events = world.ChunkUpdated;
        return x >= 0 && y >= 0 && grid != null && world.tiles is { Length: > 0 } &&
            x < grid.GetLength(0) / size && y < grid.GetLength(1) / size &&
            chunks != null && x < chunks.GetLength(0) && y < chunks.GetLength(1) && chunks[x, y] != null &&
            events != null && x < events.GetLength(0) && y < events.GetLength(1) && events[x, y] != null;
    }

    [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.UpdateChunk))]
    static class Guard {
        static bool Prefix(WorldGeneration __instance, Vector2Int chunk) {
            if (!MultiplayerWorld || Ready(__instance, chunk)) return true;
            if (chunk.x < 0 || chunk.y < 0 || chunk.x >= __instance.chunkWidth || chunk.y >= __instance.chunkHeight)
                return false;
            var work = Pending.GetValue(__instance, static _ => new Deferred());
            if (!ReferenceEquals(work.Grid, __instance.worldBlocks)) work.Chunks.Clear();
            work.Grid = __instance.worldBlocks;
            if (work.Chunks.Count == 0)
                log.l($"[chunk readiness] deferred refresh layer={__instance.biomeDepth} chunk={chunk} tilesReady={__instance.tiles != null}");
            work.Chunks.Add(chunk);
            return false;
        }
    }

    // The vanilla earthquake runs before Update's generation checks. Keep its
    // tile writes out of a world whose new grid or tile catalog is incomplete.
    [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Update))]
    static class Update {
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
            var native = AccessTools.Method(typeof(WorldGeneration), nameof(WorldGeneration.SetBlock),
                new[] { typeof(Vector2Int), typeof(ushort) });
            var guarded = AccessTools.Method(typeof(Update), nameof(SetQuakeBlock));
            foreach (var instruction in instructions) {
                if (instruction.Calls(native)) {
                    instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                    instruction.operand = guarded;
                }
                yield return instruction;
            }
        }

        static void SetQuakeBlock(WorldGeneration world, Vector2Int pos, ushort block) {
            if (!MultiplayerWorld || CanApplyEarthquake(world)) world.SetBlock(pos, block);
        }

        static void Postfix(WorldGeneration __instance) {
            if (!Pending.TryGetValue(__instance, out var work)) return;
            if (!MultiplayerWorld || !ReferenceEquals(work.Grid, __instance.worldBlocks)) {
                Pending.Remove(__instance);
                return;
            }
            if (__instance.instantiatingWorld || __instance.generatingWorld || __instance.tiles == null) return;
            int count = 0;
            foreach (var chunk in new List<Vector2Int>(work.Chunks)) {
                if (!Ready(__instance, chunk)) continue;
                work.Chunks.Remove(chunk);
                __instance.UpdateChunk(chunk);
                count++;
            }
            if (count > 0 && work.Chunks.Count == 0) {
                Pending.Remove(__instance);
                log.l($"[chunk readiness] refreshed deferred chunks layer={__instance.biomeDepth} count={count}");
            }
        }
    }

    internal static bool CanApplyEarthquake(WorldGeneration world) => world != null && world.worldExists &&
        !world.instantiatingWorld && !world.generatingWorld && world.worldBlocks != null && world.tiles is { Length: > 0 };
}
#endif

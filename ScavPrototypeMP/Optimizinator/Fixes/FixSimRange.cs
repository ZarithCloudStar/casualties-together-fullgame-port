using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Together;
using UnityEngine;

namespace KrokV5Optimization {

/// <summary>
/// stock sim was a 6x6 stamp, and the host renderer's 5x5 still counted past it.
/// spiders and grabber plants ignored the stamp and stopped when the host chunk renderer turned off, two chunks from the camera.
/// each player now stamps their chunk plus the eight around it. in mp that union is the only sim test, and the spider and grabber use it too.
/// </summary>
internal static class FixSimRange {
internal static long Grids;

static FieldInfo _table;
static bool _gateMiss;

// this file's counters on the 10s report.
internal static string Evidence() => "simGrid=" + Grids;

// false skips stock _UpdatePlayerVisibleChunks. we clear the table and stamp a 3x3 per player ourselves.
internal static bool Rebuild() {
WorldGeneration world = WorldGeneration.world;
Fit(world);
bool[,] table = Table();
if (table == null)
return true;
int width = table.GetLength(0);
int height = table.GetLength(1);
for (int y = 0; y < height; y++) {
for (int x = 0; x < width; x++)
table[x, y] = false;
}
if (world == null || !world.worldExists)
return false;
int players = 0;
foreach (KeyValuePair<Body, ScavPlayer> pair in ScavPlayer.BodyToPlayerDict) {
if (pair.Value == null)
continue;
// anchor on the client-reported position so a far player's window stays
// stamped even when the server copy's transform lags the client.
Vector2 anchor = pair.Value.ServerPlayerState?.last_client_position ?? pair.Value.pos;
Mark(table, world, anchor);
players++;
}
// menu or a tick with no bodies yet. stamp the camera so the local world still simulates.
if (players == 0 && Camera.main != null)
Mark(table, world, Camera.main.transform.position);
// thrown stuff, a fired hook, and a lit stick of dynamite stamp the same 3x3 a player would.
SimKeep.Stamp(table, world);
Grids++;
return false;
}

// in mp, ignore the host renderer. offline returns true and stock keeps its own test.
internal static bool Range(Vector2 pos, ref bool __result) {
if (!Net.IsRunning)
return true;
if (WorldGeneration.world == null) {
__result = false;
return false;
}
__result = SharedMain.PositionIsInSimulatedChunk(pos);
return false;
}

// first get_enabled in the spider update was "is my chunk renderer on". replace that with WorldInSimRange.
[HarmonyPatch(typeof(SpiderHandler), "Update")]
[HarmonyTranspiler]
static IEnumerable<CodeInstruction> Spider(IEnumerable<CodeInstruction> instructions) {
return Gate(instructions, "SpiderHandler.Update");
}

// same renderer check as the spider.
[HarmonyPatch(typeof(GrabberPlant), "Update")]
[HarmonyTranspiler]
static IEnumerable<CodeInstruction> Plant(IEnumerable<CodeInstruction> instructions) {
return Gate(instructions, "GrabberPlant.Update");
}

// upstream PR #66: distant Shadecrawler/Thornback IK lines stayed at stale
// positions because IKHandle.Update stopped solving with the chunk renderer.
[HarmonyPatch(typeof(IKHandle), "Update")]
[HarmonyTranspiler]
static IEnumerable<CodeInstruction> IKHandle_Update(IEnumerable<CodeInstruction> instructions) {
return Gate(instructions, "IKHandle.Update");
}

// Rebuild runs on every visible-chunk update, including generation/layer changes/teleports.
internal static void Fit(WorldGeneration world) {
if (world == null || !world.worldExists) return;
int width = (int)world.chunkWidth, height = (int)world.chunkHeight;
if (width < 1 || height < 1) return;
if (_table == null) _table = AccessTools.Field(typeof(SharedMain), "CHUNKS_VISIBLE_TO_PLAYERS");
if (_table != null && (!(_table.GetValue(null) is bool[,] grid) || grid.GetLength(0) != width || grid.GetLength(1) != height))
_table.SetValue(null, new bool[width, height]);
}

// CHUNKS_VISIBLE_TO_PLAYERS is the bool grid stock already consults.
static bool[,] Table() {
if (_table == null)
_table = AccessTools.Field(typeof(SharedMain), "CHUNKS_VISIBLE_TO_PLAYERS");
return _table != null ? _table.GetValue(null) as bool[,] : null;
}

// chunk under pos, plus one chunk each way. out of range indexes are skipped.
internal static void Mark(bool[,] table, WorldGeneration world, Vector2 pos) {
Vector2Int chunk = world.BlockToChunkPos(world.WorldToBlockPos(pos));
int maxX = table.GetLength(0) - 1;
int maxY = table.GetLength(1) - 1;
for (int y = chunk.y - 1; y <= chunk.y + 1; y++) {
if ((uint)y > (uint)maxY)
continue;
for (int x = chunk.x - 1; x <= chunk.x + 1; x++) {
if ((uint)x > (uint)maxX)
continue;
table[x, y] = true;
}
}
}

// pop the renderer, push WorldInSimRange(transform.position). only the first get_enabled is the chunk check.
static IEnumerable<CodeInstruction> Gate(IEnumerable<CodeInstruction> instructions, string name) {
var list = new List<CodeInstruction>(instructions);
for (int i = 0; i < list.Count; i++) {
if (list[i].opcode != OpCodes.Callvirt || list[i].operand is not MethodInfo method)
continue;
if (method.Name != "get_enabled")
continue;
var swap = new CodeInstruction(OpCodes.Pop);
if (list[i].labels != null)
swap.labels.AddRange(list[i].labels);
if (list[i].blocks != null)
swap.blocks.AddRange(list[i].blocks);
list[i] = swap;
list.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_0));
list.Insert(i + 2, new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Component), "transform")));
list.Insert(i + 3, new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Transform), "position")));
list.Insert(i + 4, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Vector2), "op_Implicit", new[] { typeof(Vector3) })));
list.Insert(i + 5, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SharedMain), nameof(SharedMain.WorldInSimRange))));
return list;
}
if (!_gateMiss) {
_gateMiss = true;
OptimizerMain.Log.LogWarning("[KrokV5Opt] sim range gate missed " + name);
}
return list;
}
}
}

// The plugin discovers these patches in the Together namespace.
namespace Together {
    // A spider that moved since the last solve can still have a foot target far from its hip.
    [HarmonyPatch(typeof(IKHandle), nameof(IKHandle.UpdateIK))]
    static class IKHandle_UpdateIK_PinSpider {
        static void Prefix(IKHandle __instance) {
            if (!Net.IsRunning || __instance == null)
                return;
            if (__instance.GetComponentInParent<SpiderHandler>() == null)
                return;
            Vector2 hip = __instance.transform.position;
            __instance.rootPos = hip;
            float reach = __instance.maxLength;
            if (reach < 0.05f)
                return;
            Vector2 delta = __instance.targetPos - hip;
            float limit = reach * 1.4f;
            if (delta.sqrMagnitude <= limit * limit)
                return;
            __instance.targetPos = hip + delta.normalized * reach;
        }
    }

    // Keep physics movement inside the simulation range used by the spider's Update.
    [HarmonyPatch(typeof(SpiderHandler), "FixedUpdate")]
    static class SpiderHandler_FixedUpdate_StayWithLegs {
        static bool Prefix(SpiderHandler __instance) {
            if (!Net.IsRunning || __instance == null)
                return true;
            WorldGeneration world = WorldGeneration.world;
            if (world == null || !world.worldExists)
                return true;
            BuildingEntity build = __instance.GetComponent<BuildingEntity>();
            if (build != null && build.ignoreBodyOptimize)
                return true;
            return SharedMain.WorldInSimRange(__instance.transform.position);
        }
    }
}

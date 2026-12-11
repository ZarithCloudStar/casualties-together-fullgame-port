#if FULLGAME
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace Together;

internal static class LifepodPumpSync {
    // Zero also covers backgrounds without a pump in their prefab.
    internal const byte Unspecified = 0, Present = 1, Absent = 2;

    internal static bool HasPump(GameObject root) {
        foreach (var pump in root.GetComponentsInChildren<LifepodPump>(true))
            if (pump.enabled) return true;
        return false;
    }

    internal static void Apply(GameObject root, bool present) {
        foreach (var pump in root.GetComponentsInChildren<LifepodPump>(true)) {
            if (present) {
                InitializeBounds(pump);
            } else {
                Retire(pump);
            }
        }
    }

    internal static void Retire(LifepodPump pump) {
        pump.enabled = false;
        pump.gameObject.SetActive(false);
        Object.Destroy(pump.gameObject);
    }

    internal static void InitializeBounds(LifepodPump pump) {
        var world = WorldGeneration.world;
        if (world == null) return;
        Vector2 pos = pump.transform.position;
        pump.pumpMin = world.WorldToBlockPos(pos + new Vector2(-8.5f, -.5f));
        pump.pumpMax = world.WorldToBlockPos(pos + new Vector2(.5f, -.5f));
        pump.pumpOut = world.WorldToBlockPos(pos + new Vector2(2.5f, -2.5f));
    }

    internal static void KeepHostBuilding(BuildingEntity building) {
        if (building != null && ChunkSleep.RegisterIgnoredObject(building.gameObject) && log.verbose)
            log.l($"[lifepod-pump] protected building={building.GetInstanceID()} pos={building.transform.position}");
    }
}

[HarmonyPatch(typeof(LifepodPump), nameof(LifepodPump.Awake))]
static class LifepodPump_Awake_MultiplayerPatch {
    static bool Prefix(LifepodPump __instance) {
        if (Net.IsClient) return false;
        bool restore = WorldObjectSnapshot.Instantiating;
#if TESTING
        restore |= StructureCoverageRegression.Placing;
#endif
        if (!Net.IsServer) return !restore;
        if (!restore && Random.value < .2f) {
            LifepodPumpSync.Retire(__instance);
        } else {
            LifepodPumpSync.KeepHostBuilding(__instance.GetComponentInParent<BuildingEntity>(true));
        }
        return false;
    }
}

[HarmonyPatch(typeof(LifepodPump), nameof(LifepodPump.PumpLoop))]
static class LifepodPump_PumpLoop_MultiplayerPatch {
    static bool Prefix(ref IEnumerator __result) {
        if (!Net.IsClient) return true;
        __result = Empty();
        return false;
    }

    static void Postfix(LifepodPump __instance, ref IEnumerator __result) {
        if (Net.IsServer)
            __result = WaitForFluidGrid(__instance, __result, WorldGeneration.world, Net.ServerEntityManager);
    }

    static IEnumerator WaitForFluidGrid(LifepodPump pump, IEnumerator loop, WorldGeneration world, object server) {
        bool started = false, reportedRemoteDrain = false;
        var building = pump.GetComponentInParent<BuildingEntity>(true);
        while (pump != null && world != null && world == WorldGeneration.world &&
               ReferenceEquals(server, Net.ServerEntityManager)) {
            var fluid = FluidManager.main != null ? FluidManager.main.fluid : null;
            if (world.generatingWorld || fluid == null ||
                fluid.GetLength(0) != world.width || fluid.GetLength(1) != world.height) {
                yield return null;
                continue;
            }
            if (!started && log.verbose)
                log.l($"[lifepod-pump] host loop started layer={world.biomeDepth} inlet={pump.pumpMin}..{pump.pumpMax} outlet={pump.pumpOut}");
            started = true;
            bool checkDrain = !reportedRemoteDrain && log.verbose && building != null &&
                building.gameObject.activeInHierarchy && !ChunkSleep.IsSleeping(building.gameObject) &&
                !SharedMain.PositionIsInSimulatedChunk(building.transform.position);
            int before = checkDrain ? WetInlets(pump) : 0;
            if (!loop.MoveNext()) yield break;
            int after = before != 0 ? WetInlets(pump) : before;
            if (after < before) {
                reportedRemoteDrain = true;
                log.l($"[lifepod-pump] remote drain layer={world.biomeDepth} building={building.GetInstanceID()} active=true outsideSim=true inletWet={before}->{after} outlet={FluidManager.main.GetLiquid(pump.pumpOut.x, pump.pumpOut.y)}");
            }
            yield return loop.Current;
        }
    }

    static int WetInlets(LifepodPump pump) {
        int count = 0;
        for (int x = pump.pumpMin.x; x <= pump.pumpMax.x; x++)
            if (FluidManager.main.GetLiquid(x, pump.pumpMax.y) != 0) count++;
        return count;
    }

    static IEnumerator Empty() { yield break; }
}
#endif

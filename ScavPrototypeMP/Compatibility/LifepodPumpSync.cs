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
}

[HarmonyPatch(typeof(LifepodPump), nameof(LifepodPump.Awake))]
static class LifepodPump_Awake_MultiplayerPatch {
    static bool Prefix(LifepodPump __instance) {
#if TESTING
        if (StructureCoverageRegression.Placing) return false;
#endif
        if (WorldObjectSnapshot.Instantiating || Net.IsClient) return false;
        if (!Net.IsServer) return true;
        if (Random.value < .2f) LifepodPumpSync.Retire(__instance);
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
        while (pump != null && world != null && world == WorldGeneration.world &&
               ReferenceEquals(server, Net.ServerEntityManager)) {
            var fluid = FluidManager.main != null ? FluidManager.main.fluid : null;
            if (world.generatingWorld || fluid == null ||
                fluid.GetLength(0) != world.width || fluid.GetLength(1) != world.height) {
                yield return null;
                continue;
            }
            if (!loop.MoveNext()) yield break;
            yield return loop.Current;
        }
    }

    static IEnumerator Empty() { yield break; }
}
#endif

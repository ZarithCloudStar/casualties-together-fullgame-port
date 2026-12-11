#if FULLGAME
using CasualtiesTogetherUtils;
using HarmonyLib;
using System;
using System.Reflection;
using UnityEngine;

namespace Together;

// CUCoreLib replaces CheckDamage for built-in drop pools with a Prefix
// that returns false. FreshDropRelevance's vanilla transpiler cannot run there.
// Both its built-in pools and custom buildings use this shared spawn helper.
internal static class CuCoreFreshDropCompatibility {
    internal static MethodInfo FindTarget() {
        var type = CuCoreRuntime.Assembly?.GetType("CUCoreLib.Registries.BuildingEntityRegistry", false);
        if (type == null) return null;
        return AccessTools.DeclaredMethod(type, "SpawnDrop", new[] {
            typeof(Vector3), typeof(string), typeof(Quaternion), typeof(float?),
            typeof(float), typeof(float), typeof(bool)
        });
    }

    internal static void Install(Harmony harmony) {
        if (CuCoreRuntime.Assembly == null) return;
        var method = FindTarget();
        if (method == null) {
            log.warn("[drop] CUCoreLib SpawnDrop signature not supported; multiplayer floating compatibility was not installed");
            return;
        }
        try {
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(CuCoreFreshDropCompatibility), nameof(Prefix)));
            log.l("[drop] CUCoreLib SpawnDrop uses nearest living player (native radius/lifetime preserved)");
        } catch (Exception e) {
            log.error($"[drop] Failed to patch CUCoreLib SpawnDrop: {e}");
        }
    }

#if TESTING
    internal static int ServerDropsSeen;
#endif

    // Positional bindings avoid depending on CUCoreLib's parameter names.
    static void Prefix(Vector3 __0, ref bool __6) {
        if (!Net.IsRunning || !Net.IsServer) return;
#if TESTING
        ServerDropsSeen++;
#endif
        var nearest = ScavPlayer.GetDistanceToNearestLivingPlayer(__0);
        bool validatedCapsule = FreshDropRelevance.IsValidatedCapsuleDrop(__0);
        bool near = nearest.Item2 < 8f * 8f || validatedCapsule;
        if (log.verbose && near != __6)
            log.l($"[drop] CUCoreLib source={(Vector2)__0} nearestLiving={Mathf.Sqrt(nearest.Item2):0.00} hostFlag={__6} multiplayerFlag={near} validatedCapsule={validatedCapsule}");
        __6 = near;
        // Leave loot rolls, network registration, Item.itemFloating and the
        // native FreshItemDrop component's ten-second lifetime to the producer.
    }
}
#endif

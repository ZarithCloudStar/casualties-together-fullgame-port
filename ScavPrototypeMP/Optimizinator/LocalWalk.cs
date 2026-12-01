using CasualtiesTogetherUtils;
using HarmonyLib;
using UnityEngine;

namespace Together;

// The catch-up cap leaves less simulation time on slow frames. Scale the
// local standing body's movement while its fixed step is running.
static class LocalWalk {
    private static float scale = 1f;
    private static int depth;

    internal static void Note(float real, float cap) {
        depth = 0;
        scale = 1f;
        if (real > 0.5f || cap < 0.001f || real <= cap + 0.0001f)
            return;
        scale = Mathf.Min(real / cap, 4f);
    }

    [HarmonyPatch(typeof(Body), "FixedUpdate")]
    static class Step {
        static void Prefix(Body __instance, ref bool __state) {
            __state = scale > 1.001f && __instance != null && __instance.standing
                && PlayerCamera.main != null && __instance.IsBodyLocal();
            if (__state)
                depth++;
        }

        static void Postfix(ref bool __state) {
            if (__state && depth > 0)
                depth--;
        }
    }

    [HarmonyPatch(typeof(Body), "actualMaxSpeed", MethodType.Getter)]
    static class MaxSpeed {
        static void Postfix(Body __instance, ref float __result) {
            if (depth > 0 && __instance.IsBodyLocal())
                __result *= scale;
        }
    }

    [HarmonyPatch(typeof(Body), "actualMoveForce", MethodType.Getter)]
    static class MoveForce {
        static void Postfix(Body __instance, ref float __result) {
            if (depth > 0 && __instance.IsBodyLocal())
                __result *= scale;
        }
    }
}

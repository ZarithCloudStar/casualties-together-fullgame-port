using HarmonyLib;
using UnityEngine;

namespace Together;

// Vanilla Body.FootStep() falls back to RandomStepSound("Cocrete") when the body has
// no standingOn block. Remote bodies never replicate standingOn, so every relayed
// remote jump hit that fallback: WorldGeneration.footstepDict has no "Cocrete" entry
// (possibleFootSteps comes from the prefab), KeyNotFoundException escaped through
// Body.Jump() before rb.velocity was applied, and the client receiver aborted.
// One client log carried 1819 `CLIENT_PlayerJumpRelay` errors and the host logged a
// failing `SERVER_PlayerJump` for the same reason. Substitute a real footstep key
// instead of throwing; the normal path (a key that exists) is untouched.
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.RandomStepSound))]
internal static class WorldGeneration_RandomStepSound_SafePatch {
    static readonly string[] Preferred = { "Concrete", "Rock", "Metal", "Dirt" };
    static string lastMissing;

    static bool Prefix(WorldGeneration __instance, string step, ref AudioClip __result) {
        if (__instance == null)
            return true;
        var dict = __instance.footstepDict;
        if (dict == null || dict.Count == 0)
            return true;
        if (step != null && dict.TryGetValue(step, out var exact) && exact != null && exact.Length > 0)
            return true;

        string fallback = null;
        for (int i = 0; i < Preferred.Length && fallback == null; i++) {
            if (dict.TryGetValue(Preferred[i], out var list) && list != null && list.Length > 0)
                fallback = Preferred[i];
        }
        if (fallback == null) {
            foreach (var pair in dict) {
                if (pair.Value != null && pair.Value.Length > 0) {
                    fallback = pair.Key;
                    break;
                }
            }
        }
        if (fallback == null)
            return true;

        if (lastMissing != step) {
            lastMissing = step;
            log.warn($"[step] no footstep set for '{step}'; using '{fallback}'");
        }
        var pool = dict[fallback];
        __result = pool[UnityEngine.Random.Range(0, pool.Length)];
        return false;
    }
}

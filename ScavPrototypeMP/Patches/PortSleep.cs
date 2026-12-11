using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
namespace Together;
[HarmonyPatch(typeof(Body), "HandleBody")]
static class Body_HandleBody_MpSleepSpeed {
        static void Prefix(Body __instance, out float __state) {
            __state = __instance != null ? __instance.sleepCycleSpeed : 0f;
            if (!Net.IsRunning || __instance == null || !__instance.alive || !__instance.TryGetNetBody(out NetBody nb)) {
                PiggybackSleep.RestoreSurface(__instance);
                return;
            }

            // HandleBody uses curSleep before the ground check in Body.Update.
            PiggybackSleep.UpdateRider(nb);
            if (!nb.IsPlayer) {
                return;
            }

            float mult = 1f;
            if (__instance.charType != 1 && ServerMain.TryGetLivingEnergyMedian(out float median)) {
                float offset = (__instance.energy - median) * 0.01f;
                if (!__instance.conscious) {
                    offset = -offset;
                }
                mult *= Mathf.Clamp(1f + offset, 0.01f, 3f);
            }

            if (TrustPermissions.SleepAllowed(__instance) && __instance.sleeping && !__instance.conscious && !ServerMain.CheckIfEveryoneIsSleeping()) {
                float ramp = 0f;
                if (nb.soloSleepBonusStart >= 0f) {
                    ramp = Mathf.Clamp01((Time.realtimeSinceStartup - nb.soloSleepBonusStart) / ServerMain.SoloSleepBonusRampSeconds);
                }
                mult *= Mathf.Lerp(1f, 3f, ramp);
            }

            if (mult != 1f) {
                __instance.sleepCycleSpeed = __state * mult;
            }
        }

        static void Postfix(Body __instance, float __state) {
            if (__instance != null) {
                __instance.sleepCycleSpeed = __state;
            }
        }
    }

[HarmonyPatch]
static class PiggybackSleep {
    sealed class Surface {
        public Body.SleepQuality Quality;
    }

    static readonly ConditionalWeakTable<Body, Surface> surfaces = new();

    internal static void UpdateRider(NetBody nb) {
        Body body = nb.body;
        if (!nb.IsPiggybacking()) {
            RestoreSurface(body);
            return;
        }

        surfaces.GetValue(body, b => new Surface { Quality = b.curSleep });
        body.curSleep = Body.SleepQuality.Okay;
    }

    internal static void RestoreSurface(Body body) {
        if (body != null && surfaces.TryGetValue(body, out var surface)) {
            body.curSleep = surface.Quality;
            surfaces.Remove(body);
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(NetBody), nameof(NetBody.StartPiggyback))]
    static void OnPickup(NetBody __instance, bool __result) {
        if (__result && Net.IsRunning && __instance.body != null && __instance.body.alive)
            UpdateRider(__instance);
    }

    // Both the public release and the keepPose sync path call this overload.
    [HarmonyPostfix, HarmonyPatch(typeof(NetBody), nameof(NetBody.StopPiggyback), new[] { typeof(bool), typeof(bool) })]
    static void OnRelease(NetBody __instance, bool __result) {
        if (__result)
            RestoreSurface(__instance.body);
    }

    // Start from the last surface score because a ground check can miss in midair.
    [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyPatch(typeof(Body), "HandleGroundedState")]
    static void BeforeGround(Body __instance) {
        if (surfaces.TryGetValue(__instance, out var surface))
            __instance.curSleep = surface.Quality;
    }

    [HarmonyPostfix, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(Body), "HandleGroundedState")]
    static void AfterGround(Body __instance) {
        if (surfaces.TryGetValue(__instance, out var surface)) {
            surface.Quality = __instance.curSleep;
            __instance.curSleep = Body.SleepQuality.Okay;
        }
    }
}

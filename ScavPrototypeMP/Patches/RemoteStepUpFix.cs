#if FULLGAME
using CasualtiesTogetherUtils;
using HarmonyLib;

namespace Together;

// The authoritative root already contains the host's step-up correction. On a
// pure client the vanilla copy runs TryStepUp again on the interpolated root,
// adding a second visual offset exactly on stairs. Let the replicated position
// own the root for remote players; the local body still steps normally.
[HarmonyPatch(typeof(Body), nameof(Body.TryStepUp))]
internal static class Body_TryStepUp_RemoteFix {
    static bool Prefix(Body __instance) {
        if (!Net.IsRunning || !Net.IsClient || Net.IsServer || __instance == null)
            return true;
        if (!__instance.TryGetNetBody(out NetBody nb) || nb == null || !nb.IsPlayer || nb.IsLocal)
            return true;
        return false;
    }
}
#endif

using HarmonyLib;

namespace Together;

// BuildingEntity.CheckDamage returns early once didDestroyRoutine is set. An
// indestructible building (guards, scientists, etc.) is pinned to zero health
// on the first hit, but later damage then writes a negative value and nothing
// clamps it. Other scripts that scale health (the laser drone's Open/Close
// halves/doubles it) can carry that negative through as well. Floor the value
// before the vanilla check runs so every property-setter path stays >= 0; the
// mod's own SetHealth and snapshot/network writes clamp separately.
[HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.CheckDamage))]
internal static class BuildingEntity_CheckDamage_HealthFloorPatch {
    static void Prefix(BuildingEntity __instance) {
        if (__instance != null && __instance.GetHealth() < 0f)
            __instance.SetHealth(0f, false);
    }
}

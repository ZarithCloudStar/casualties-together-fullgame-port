using HarmonyLib;

namespace Together;

// BuildingEntity.CheckDamage returns early once didDestroyRoutine is set. An
// indestructible building (guards, scientists, etc.) is pinned to zero health
// on the first hit, but later damage then writes a negative value and nothing
// clamps it. A destructible building can hit the same stale-negative path when
// a script scales health (the laser drone's Open/Close halves/doubles it) or
// when an old snapshot/copy is applied. Floor the value before the vanilla
// check runs so every property-setter path stays >= 0. Destructible buildings
// then still reach vanilla CheckDamage and run the normal destroy/loot path;
// only truly indestructible ones remain at zero.
[HarmonyPatch(typeof(BuildingEntity), nameof(BuildingEntity.CheckDamage))]
internal static class BuildingEntity_CheckDamage_HealthFloorPatch {
    static void Prefix(BuildingEntity __instance) {
        if (__instance != null && __instance.GetHealth() < 0f)
            __instance.SetHealth(0f, false);
    }
}

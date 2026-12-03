#if FULLGAME
using UnityEngine;

namespace Together;

internal static class LayerBuildingStream {
    internal const string TurretId = "ceilingturret";
    internal const string SlimTurretId = "ceilingturretslim";
    internal const string BloodsuckerId = "bloodsuckerden";

    internal static void RegisterNearby() {
        var world = WorldGeneration.world;
        if (!Net.IsRunning || !Net.IsServer || world == null || !world.worldExists) return;

        foreach (var turret in Object.FindObjectsOfType<CeilingTurret>(true))
            Register(turret, IsSlimTurret(turret) ? SlimTurretId : TurretId);
        foreach (var bloodsucker in Object.FindObjectsOfType<BloodSuckerScript>(true))
            Register(bloodsucker, BloodsuckerId);

        // Our ending state owns the cargo scene and its removal after pickup.
    }

    // The lab gun is a slim mesh nested in the structure, not a standalone Resources
    // prefab. Stamping the normal id makes the client load the wide turret instead.
    internal static bool IsSlimTurret(CeilingTurret gun) {
        if (gun == null) return false;
        var go = gun.gameObject;
        if (go != null && go.name != null && go.name.StartsWith(SlimTurretId)) return true;
        // the lab gun keeps alwaysSee after registration renames the object.
        return gun.alwaysSee;
    }

    // join clear must not destroy the client's scene copy before the sync entity claims it.
    internal static bool KeepSlimTurret(GameObject go) {
        if (go == null) return false;
        if (go.name != null && go.name.StartsWith(SlimTurretId)) return true;
        var gun = go.GetComponent<CeilingTurret>();
        if (gun == null) gun = go.GetComponentInChildren<CeilingTurret>(true);
        return IsSlimTurret(gun);
    }

    private static void Register(Component source, string id) {
        if (source == null) return;
        var build = source.GetComponentInParent<BuildingEntity>(true);
        if (build == null) return;
        if (id == SlimTurretId) build.id = SlimTurretId;
        else if (string.IsNullOrEmpty(build.id)) build.id = id;
        if (NetObjectRegistry.IsRegistered(build) || !SharedMain.WorldInSimRange(build.transform.position)) return;
        NetObjectRegistry.SafeNewGO(build.gameObject);
    }
}
#endif

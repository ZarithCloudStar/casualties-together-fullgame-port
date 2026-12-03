using System;
using System.Globalization;
using UnityEngine;

namespace Together;

// Preserve the bounded swing estimate while the host owns the accumulated damage and the break.
internal static class BlockDamageAuthority {
    const float MaxClientToHostRatio = 3f;
    const float MaxBlockDamage = 2000f;
    const float LogDifferenceFraction = 0.01f;

    static float localBlockDamageThisSwing;

    public static void RecordLocalDamage(float damage) {
        localBlockDamageThisSwing += damage;
    }

    // damage the world applied since the last swing (an explosion, say) must not ride along with this swing
    public static void BeginLocalSwing() {
        localBlockDamageThisSwing = 0f;
    }

    public static float TakeLocalBlockDamage() {
        float taken = localBlockDamageThisSwing;
        localBlockDamageThisSwing = 0f;
        return taken;
    }

    public static float ChooseBlockDamage(float hostOwnDamage, float clientReportedDamage, knetid clientId) {
        bool usable = !float.IsNaN(clientReportedDamage) && !float.IsInfinity(clientReportedDamage)
            && clientReportedDamage > 0f && clientReportedDamage <= MaxBlockDamage
            && clientReportedDamage <= hostOwnDamage * MaxClientToHostRatio;
        float chosen = usable ? clientReportedDamage : hostOwnDamage;
        if (!usable || Mathf.Abs(clientReportedDamage - hostOwnDamage) > hostOwnDamage * LogDifferenceFraction) {
            log.l($"BLOCKDMG client={clientId} hostOwn={Format(hostOwnDamage)} clientReported={Format(clientReportedDamage)}"
                + $" used={Format(chosen)} {(usable ? "client figure used" : "client figure rejected")}", false);
        }
        return chosen;
    }

    static string Format(float value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    internal static void RemoveDamage(WorldGeneration world, Vector2Int pos) {
        var damage = world.GetBlockDamage(pos);
        if (damage == null) return;
        damage.DestroySprite();
        world.blockDamages.Remove(damage);
    }

    internal static void ApplyDamage(WorldGeneration world, Vector2Int pos, float amount) {
        var damage = world.GetBlockDamage(pos);
        if (damage == null) {
            if (world.blockDamages.Count >= 128) {
                world.blockDamages[0].DestroySprite();
                world.blockDamages.RemoveAt(0);
            }
            damage = new BlockDamage { pos = pos };
            world.blockDamages.Add(damage);
        }
        damage.damage = amount;
        damage.UpdateSprite();
    }
}

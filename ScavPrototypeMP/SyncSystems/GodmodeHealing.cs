using CasualtiesTogetherUtils;
using UnityEngine;

namespace Together;

internal static class GodmodeHealing {
    internal static bool IsActive {
        get {
            if (!Con._DEV_GODMODE || !Con.CanCheat()) return false;
            var world = WorldGeneration.world;
            if (world == null || !world.worldExists || world.generatingWorld || world.doingRegen) return false;
#if FULLGAME
            return !LoadReconnectLoading.BlocksInput;
#else
            return true;
#endif
        }
    }

    internal static bool NeedsRecovery(Body body, bool local) {
        if (body.limbs == null) return false;
        if (GodmodeHealPolicy.NeedsVitalRecovery(body.brainHealth, body.bloodVolume, body.bloodOxygen,
                body.consciousness, body.hunger, body.thirst, body.stamina, body.energy) ||
            body.internalBleeding > .05f || body.hemothorax > .05f || body.septicShock > 1f ||
            body.radiationSickness > 1f || body.sicknessAmount > 1f || body.painShock > 1f ||
            body.traumaAmount > 1f || body.venomCurrent > 0f || body.overdoseIndex > 1f ||
            body.strokeAmount > 1f || body.hasPulmonaryEmbolism || body.fibrillationProgress > 5f ||
            body.temperature < 34f || body.temperature > 40f || body.eyeGone || body.bothEyesGone ||
            (local && body.TryGetComponent<MindwipeScript>(out _))) return true;

        foreach (var limb in body.limbs) {
            if (limb != null && (limb.dismembered || limb.skinHealth < 99f || limb.muscleHealth < 99f ||
                limb.bleedAmount > .02f || limb.pain > 5f || limb.infected || limb.shrapnel > 0 ||
                (limb.broken && limb.boneHealTimer > 0f) || (limb.dislocated && limb.dislocationTimer > 0f)))
                return true;
        }
        return false;
    }

    internal static void ProtectFromDeath(NetBody player, bool wasAlive) {
        var body = player.body;
        if (!wasAlive || !player.IsPlayer || body == null || body.alive ||
            (!Net.IsServer && !Util.IsBodyLocal(body)) || !IsActive) return;
        body.brainHealth = GodmodeHealPolicy.ProtectLife(body.brainHealth, wasAlive, active: true);
    }
}

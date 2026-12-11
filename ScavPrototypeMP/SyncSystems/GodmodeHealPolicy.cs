namespace Together;

internal sealed class GodmodeHealPolicy {
    internal const double Interval = .35;
    double nextCheck = double.NegativeInfinity;

    internal bool TryCheck(double now, bool active) {
        if (!active) {
            nextCheck = double.NegativeInfinity;
            return false;
        }
        if (now < nextCheck) return false;
        nextCheck = now + Interval;
        return true;
    }

    internal static bool NeedsVitalRecovery(float brain, float blood, float oxygen, float consciousness,
        float hunger, float thirst, float stamina, float energy) =>
        brain < 99f || blood < 97f || oxygen < 90f || consciousness < 95f ||
        hunger < 90f || thirst < 90f || stamina < 90f || energy < 90f;

    // Maintain life until the next scheduled full heal. This is not a
    // ResetHealth call and does not replay treatment or revive events.
    internal static float ProtectLife(float brain, bool wasAlive, bool active) =>
        active && wasAlive && brain <= 0f ? 1f : brain;
}

internal sealed class BattleRoyaleGodmode {
    internal bool EnabledByWarmup { get; private set; }

    internal BattleRoyaleGodmode(ref bool enabled) {
        EnabledByWarmup = !enabled;
        if (EnabledByWarmup) enabled = true;
    }

    internal bool Restore(ref bool enabled) {
        if (!EnabledByWarmup) return false;
        EnabledByWarmup = false;
        enabled = false;
        return true;
    }
}

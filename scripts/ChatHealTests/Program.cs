using System;
using Together;

static class Program {
    static int checks;

    static void Check(bool condition, string message) {
        if (!condition) throw new InvalidOperationException(message);
        checks++;
        Console.WriteLine("PASS " + message);
    }

    static void Main() {
        bool enabled = false;
        var scope = new BattleRoyaleGodmode(ref enabled);
        Check(enabled && scope.EnabledByWarmup, "warmup owns godmode only when it enables it");
        Check(scope.Restore(ref enabled) && !enabled, "aborted warmup clears its godmode");
        var nextRound = new BattleRoyaleGodmode(ref enabled);
        Check(!scope.Restore(ref enabled) && enabled, "late cleanup cannot clear a new warmup");
        Check(nextRound.Restore(ref enabled) && !enabled, "normal end restores the previous off state");
        enabled = true;
        scope = new BattleRoyaleGodmode(ref enabled);
        Check(!scope.EnabledByWarmup && !scope.Restore(ref enabled) && enabled,
            "manually enabled godmode stays on after Battle Royale");
        scope = new BattleRoyaleGodmode(ref enabled);
        enabled = false;
        Check(!scope.Restore(ref enabled) && !enabled, "manual disable is not undone on cleanup");

        var policy = new GodmodeHealPolicy();
        Check(!policy.TryCheck(0, false), "ordinary play never enters godmode healing");
        Check(policy.TryCheck(0, true), "first active update checks immediately");
        Check(!policy.TryCheck(.01, true) && !policy.TryCheck(.349, true) && policy.TryCheck(.35, true),
            "subsequent checks are limited to one every 350 ms");
        Check(!policy.TryCheck(.36, false) && policy.TryCheck(.37, true), "stopping and restarting godmode resets the gate");
        bool Healthy() => !GodmodeHealPolicy.NeedsVitalRecovery(99.9f, 99.9f, 99f, 100f, 99.9f, 98f, 97f, 100f);
        int heals = 0;
        for (int frame = 0; frame < 120; frame++)
            if (policy.TryCheck(1 + frame / 60d, true) && !Healthy()) heals++;
        Check(heals == 0, "healthy players and minor physiological fluctuations cause no heals");
        Check(GodmodeHealPolicy.NeedsVitalRecovery(85f, 100f, 100f, 100f, 100f, 100f, 100f, 100f) &&
            GodmodeHealPolicy.NeedsVitalRecovery(100f, 100f, 85f, 100f, 100f, 100f, 100f, 100f),
            "injury and oxygen loss still trigger recovery");
        var injured = new GodmodeHealPolicy();
        int treatmentTicks = 0;
        for (int frame = 0; frame < 120; frame++)
            if (injured.TryCheck(frame / 60d, true)) treatmentTicks++;
        Check(treatmentTicks == 6, "continuous damage at 60 fps leaves only six treatment checks in two seconds");
        Check(GodmodeHealPolicy.ProtectLife(0, wasAlive: true, active: true) > 0 &&
            GodmodeHealPolicy.ProtectLife(20, wasAlive: true, active: true) == 20,
            "lethal protection keeps a living player alive without resetting healthy values");
        Check(GodmodeHealPolicy.ProtectLife(0, wasAlive: true, active: false) == 0 &&
            GodmodeHealPolicy.ProtectLife(0, wasAlive: false, active: true) == 0,
            "disabled protection leaves ordinary deaths alone and the floor is not a revive");
        Console.WriteLine($"Chat and godmode healing: {checks} checks passed. No sockets.");
    }
}

using System;

namespace Together;

// Leaving a room must not carry multiplayer rules or run settings into the
// single-player main menu/run. Chip and character choices are also MP-only.
internal static class SinglePlayerIsolation {
    internal static void Reset() {
        try {
            Multiplayer.rules = new MultiplayerGameRules();
            Multiplayer.ApplyGameRules();
        } catch (Exception ex) {
            log.warn("SP-ISOLATION: rule reset warning: " + ex.Message);
        }
        WorldGeneration.runSettings = null;
#if FULLGAME
        // The room hides the vanilla "unchipped" row while per-player chip
        // choice is on. Restore it now that Net.IsRunning is false so the
        // single-player difficulty screen keeps the checkbox.
        try { ChipState.ApplyVanillaRunSettingVisibility(); }
        catch (Exception ex) { log.warn("SP-ISOLATION: chip setting restore warning: " + ex.Message); }
#endif
        log.l("SP-ISOLATION: cleared multiplayer rules/run settings");
    }
}

using System.Linq;

namespace Together;

// LiteEntitySystem reuses a NetPlayer id immediately when RemovePlayer runs.
// Every per-player table keyed by that id must be cleared before the id goes
// back to the pool, otherwise the next player admitted with the same id can
// inherit the previous player's state.
internal static class PlayerSessionState {
    static int _forgetSerial;

    internal static void Forget(ScavPlayer plr) {
        if (plr == null)
            return;

        // Diagnostics: correlate a disconnect with the state cleanup that
        // happened before the id was recycled.
        int serial = ++_forgetSerial;
        log.l($"[session] forget id={plr.playerId} persistent={plr.GetPersistentId()} serial={serial}");

        CraftCommit.Forget(plr.playerId);
        MoveCommit.Forget(plr.playerId);
        FallCatch.Forget(plr.playerId.id);
        Body_Attack_MultiplayerPatch.Forget(plr.playerId);
        HeadpatSession.Forget(plr.playerId.id);
#if FULLGAME
        FriendThrow.Forget(plr.playerId.id);
#endif
        MP3MultiLibrary.Forget(plr.playerId);
    }

    // Fallback for destruction paths that do not go through Net.RemoveServerPlayer.
    // The caller still owns the current dict entry, so clearing by id here cannot
    // touch a different player.
    internal static void ForgetCurrent(ScavPlayer plr) {
        Forget(plr);
    }
}

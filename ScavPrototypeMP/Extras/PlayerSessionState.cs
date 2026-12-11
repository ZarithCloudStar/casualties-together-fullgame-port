using KrokV5Optimization;
using System.Collections.Generic;
using System.Linq;

namespace Together;

// LiteEntitySystem reuses a NetPlayer id immediately when RemovePlayer runs.
// Clear connection-scoped state before the id goes back to the pool.
internal static class PlayerSessionState {
    internal static void Forget(knetid id) {
        CraftCommit.Forget(id);
        MoveCommit.Forget(id);
        FallCatch.Forget(id.id);
        Body_Attack_MultiplayerPatch.Forget(id);
        HeadpatSession.Forget(id.id);
        NetBody.HugSession.Forget(id.id);
        NetBody.DuneBiteSession.Forget(id.id);
#if FULLGAME
        FriendThrow.Forget(id.id);
        CrystalSync.ForgetPendingState(id);
        WorldSnapshotTransfer.ForgetRecipient(id);
#endif
        MP3MultiLibrary.Forget(id);
        RecipeProgress.ForgetRecipient(id);
        FixRejoinBaseline.Forget(id);
    }

    internal static void ForgetPrompts(Dictionary<ScavPlayer, ScavPlayer> prompts, ushort id) {
        foreach (var target in prompts.Where(pair => pair.Key.playerId.id == id || pair.Value.playerId.id == id)
                     .Select(pair => pair.Key).ToArray())
            prompts.Remove(target);
    }
}

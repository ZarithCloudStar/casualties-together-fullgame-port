#if FULLGAME
using System;

namespace Together;

internal sealed class SteamLobbyRecoveryWindow {
    internal const int Seconds = 25;
    internal ulong Owner { get; private set; }
    internal ulong OldLobby { get; private set; }
    internal Guid Session { get; private set; }
    internal ulong Joining { get; private set; }
    internal double Deadline { get; private set; }
    internal bool Waiting => Owner != 0;

    internal bool Begin(ulong owner, ulong lobby, Guid session, double now, bool intentional) {
        if (Waiting || intentional || owner == 0 || lobby == 0 || session == Guid.Empty) return false;
        Owner = owner;
        OldLobby = lobby;
        Session = session;
        Deadline = now + Seconds;
        return true;
    }

    internal bool Expired(double now) => Waiting && now >= Deadline;

    internal bool Matches(ulong lobby, ulong owner, Guid session, double now) =>
        Waiting && !Expired(now) && lobby != 0 && lobby != OldLobby && owner == Owner && session == Session;

    internal bool TryJoin(ulong lobby, ulong owner, Guid session, double now) {
        if (Joining != 0 || !Matches(lobby, owner, session, now)) return false;
        Joining = lobby;
        return true;
    }

    internal void Retry() => Joining = 0;
}
#endif

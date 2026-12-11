using System;
using Together;

static class Program {
    static int checks;

    static void Check(bool condition, string label) {
        if (!condition) throw new InvalidOperationException(label);
        checks++;
        Console.WriteLine("PASS " + label);
    }

    static void Main() {
        var member = Guid.NewGuid();
        var other = Guid.NewGuid();
        var secret = Guid.NewGuid();
        var otherSecret = Guid.NewGuid();
        var window = new LoadReconnectWindow();
        const int start = 100;
        const ushort player = 12;
        const ulong steam = 76561198000000012;
        window.Begin(start, new[] { member, other });
        var token = window.Token;
        var ticket = LoadReconnectWindow.Sign(secret, token, player, steam);
        bool Allows(double now, ulong connectionSteam = steam, ushort claimedPlayer = player) =>
            window.CanUse(member, secret, token, ticket, now, connectionSteam, steam, claimedPlayer, player);

        Check(window.State == LoadReconnectState.Loading && !Allows(start), "loading does not accept reconnects");
        Check(window.SuppressesPresence(member, start) && !window.SuppressesPresence(Guid.NewGuid(), start),
            "loading suppresses presence only for an original load member");
        Check(LoadReconnectWindow.Remaining(window.Deadline, start) == 90, "countdown starts at 90");
        Check(LoadReconnectWindow.Remaining(window.Deadline, 189.999) == 1, "countdown rounds up");
        Check(LoadReconnectWindow.Remaining(window.Deadline, 190) == 0, "countdown ends on the hard deadline");
        Check(LoadReconnectWindow.Remaining(window.Deadline, 193) == 0, "countdown never goes negative");
        Check(!window.Ready(110, false, true, true, true, true), "saved state required");
        Check(!window.Ready(110, true, false, true, true, true), "live world required");
        Check(!window.Ready(110, true, true, false, true, true), "native worldgen completion required");
        Check(!window.Ready(110, true, true, true, false, true), "host body required");
        Check(!window.Ready(110, true, true, true, true, false), "joinable host required");
        Check(!window.Ready(190, true, true, true, true, true), "ready refused at expiry");
        Check(window.Ready(125, true, true, true, true, true), "ready publishes when all conditions hold");
        Check(window.SuppressesPresence(member, 125) && !window.SuppressesPresence(member, 190),
            "returner presence stays quiet in ready state and resumes at expiry");
        Check(Allows(125) && Allows(189.999) && !Allows(190), "ticket expires at exactly 90 seconds");
        Check(!Allows(125, steam + 1), "different authenticated SteamID rejected");
        Check(!Allows(125, steam, player + 1), "different original player ID rejected");
        Check(!window.CanUse(other, otherSecret, token, ticket, 125, steam, steam, player, player),
            "other member cannot reuse ticket");
        Check(!window.CanUse(member, secret, Guid.NewGuid(), ticket, 125, steam, steam, player, player), "wrong load token rejected");
        Check(LoadReconnectWindow.PasswordAccepted(Allows(125), "new password", "old password"), "existing player bypasses changed password");
        Check(!LoadReconnectWindow.PasswordAccepted(false, "new password", "old password"), "new player cannot use old password");
        Check(LoadReconnectWindow.PasswordAccepted(false, "new password", "new password"), "new player with current password accepted");
        window.Revoke(member);
        Check(!Allows(125) && window.Reservations(125) == 1, "accepted ticket is one-use and releases its seat");
        Check(!window.SuppressesPresence(member, 125) && window.SuppressesPresence(other, 125),
            "an accepted player can leave normally while the other returner stays quiet");

        var otherTicket = LoadReconnectWindow.Sign(otherSecret, token, 13, 0);
        bool AllowsDirect(double now) => window.CanUse(other, otherSecret, token, otherTicket, now, 0, 0, 13, 13);
        Check(AllowsDirect(126), "direct ticket binds to its original player ID");
        window.Revoke(other);
        Check(!AllowsDirect(126), "voluntary room exit revokes direct ticket");
        Check(!window.SuppressesPresence(other, 126) && window.Reservations(126) == 0,
            "normal presence resumes after the last member accepts or leaves");

        window.Begin(200, new[] { member, other });
        var failed = window.Token;
        window.Fail();
        Check(window.State == LoadReconnectState.Failed && window.Reservations(200) == 0, "failure clears all available tickets");
        Check(!window.SuppressesPresence(member, 200), "failure or cancellation releases the presence window");
        foreach (double guestTime in new[] { 203.0, 215.0 }) {
            var failure = LoadReconnectWindow.FailureAt(window.State, guestTime, 290);
            Check(failure == LoadReconnectFailure.HostFailed && LoadReconnectWindow.KeepRoom(failure),
                "host failure immediately returns this guest to the same room");
        }
        Check(LoadReconnectWindow.FailureAt(LoadReconnectState.Loading, 289.999, 290) == LoadReconnectFailure.None,
            "no failure before the deadline while host loads");
        Check(LoadReconnectWindow.FailureAt(LoadReconnectState.Loading, 290, 290) == LoadReconnectFailure.HostTimeout &&
            LoadReconnectWindow.FailureAt(LoadReconnectState.Ready, 290, 290) == LoadReconnectFailure.ConnectionTimeout &&
            !LoadReconnectWindow.KeepRoom(LoadReconnectFailure.HostTimeout), "timeout exits with the current phase as its reason");
        Check(!window.Ready(201, true, true, true, true, true), "failure cannot become ready");
        window.Begin(202, new[] { member, other });
        Check(LoadReconnectWindow.IsRetry(failed, window.Token, failed, LoadReconnectState.Loading),
            "failed waiting member recognizes the next load in the same room");
        Check(LoadReconnectWindow.IsRetry(failed, window.Token, failed, LoadReconnectState.Ready),
            "client can catch up if it missed the failed state and host already retried");
        Check(!LoadReconnectWindow.IsRetry(failed, token, Guid.Empty, LoadReconnectState.Ready),
            "stale room metadata cannot replace even a failed load");
        Check(!LoadReconnectWindow.IsRetry(failed, Guid.Empty, failed, LoadReconnectState.Loading),
            "an empty retry token cannot replace the failed load");
        Check(window.Ready(203, true, true, true, true, true), "retry can reach ready");
        var retryTicket = LoadReconnectWindow.Sign(secret, window.Token, player, steam);
        Check(window.CanUse(member, secret, window.Token, retryTicket, 203, steam, steam, player, player) &&
            !window.CanUse(member, secret, window.Token, ticket, 203, steam, steam, player, player), "retained member gets a fresh ticket on retry");
        var nonce = Guid.NewGuid();
        var proof = LoadReconnectWindow.SignControl(secret, 2, nonce, window.Token, failed);
        Check(!LoadReconnectWindow.SameProof(proof, LoadReconnectWindow.SignControl(secret, 3, nonce, window.Token, failed)),
            "direct status proof authenticates the state");
        Check(!LoadReconnectWindow.SameProof(proof, LoadReconnectWindow.SignControl(secret, 2, nonce, token, failed)),
            "direct status proof authenticates the token");
        Check(!LoadReconnectWindow.SameProof(retryTicket, LoadReconnectWindow.SignControl(secret, player, window.Token)),
            "status messages and tickets use separate signatures");

        Console.WriteLine($"Load reconnect: {checks} checks passed. No sockets.");
    }
}


using System;

namespace Together {
    static class Program {
        static void Check(bool condition, string message) {
            if (!condition) throw new Exception(message);
        }

        static void Main() {
            var session = Guid.NewGuid();
            var window = new SteamLobbyRecoveryWindow();
            Check(!window.Begin(7, 100, session, 1, intentional: true) &&
                !window.Waiting, "An intentional host close must not start recovery.");
            Check(!window.Begin(7, 100, Guid.Empty, 1, intentional: false), "An unknown session cannot auto-rejoin.");
            Check(window.Begin(7, 100, session, 1, intentional: false) && window.Waiting && window.Joining == 0,
                "Owner loss enters the search grace.");
            Check(!window.Begin(7, 100, session, 10, intentional: false) && window.Deadline == 26,
                "A duplicate owner-loss event must not extend the grace.");
            Check(!window.TryJoin(100, 7, session, 4), "The old lobby cannot be the replacement.");
            Check(!window.TryJoin(101, 8, session, 4), "A different Steam owner cannot receive this client.");
            Check(!window.TryJoin(101, 7, Guid.NewGuid(), 4), "A different session of the same owner cannot receive this client.");
            Check(window.TryJoin(101, 7, session, 4) && window.Joining == 101 && window.Matches(101, 7, session, 5),
                "An exact replacement is eligible for rejoin and revalidation.");
            Check(!window.Matches(101, 8, session, 5),
                "Matching search metadata does not authorize a lobby whose actual owner differs after joining.");
            Check(!window.TryJoin(102, 7, session, 5), "Only one JoinLobby can be pending.");
            window.Retry();
            Check(window.TryJoin(102, 7, session, 25.9), "A failed join can be retried while in grace.");
            Check(window.Expired(26) && !window.Matches(102, 7, session, 26),
                "A late join must be rejected so the controller can return to menu.");
            Console.WriteLine("Steam lobby recovery state checks passed.");
        }
    }
}

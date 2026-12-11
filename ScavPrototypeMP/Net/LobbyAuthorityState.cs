using System;

namespace Together;

// Privately carried to the confirmed successor, independently of the save archive.
internal static class LobbyAuthorityState {
    internal static Func<ulong, string> Capture;
    internal static Func<string, object> Decode;
    internal static Func<ulong, object, Action> Apply;
    internal static bool IsFrozen { get; set; }
}

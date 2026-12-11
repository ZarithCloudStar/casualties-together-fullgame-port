#if FULLGAME
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Together;

internal enum LoadReconnectState : byte { None, Loading, Ready, Failed }
internal enum LoadReconnectFailure { None, HostFailed, HostTimeout, ConnectionTimeout, Ticket, Lobby, ConnectionInterrupted }

internal sealed class LoadReconnectWindow {
    internal const int Seconds = 90;
    internal Guid Token { get; private set; }
    internal double Deadline { get; private set; }
    internal LoadReconnectState State { get; private set; }
    readonly HashSet<Guid> available = new();

    internal void Begin(double now, IEnumerable<Guid> members) {
        Token = Guid.NewGuid();
        Deadline = now + Seconds;
        available.Clear();
        foreach (var member in members) available.Add(member);
        State = LoadReconnectState.Loading;
    }

    internal bool Ready(double now, bool save, bool world, bool generation, bool body, bool joinable) {
        if (State != LoadReconnectState.Loading || now >= Deadline ||
            !(save && world && generation && body && joinable)) return false;
        State = LoadReconnectState.Ready;
        return true;
    }

    internal void Fail() {
        State = LoadReconnectState.Failed;
        available.Clear();
    }

    internal bool CanUse(Guid member, Guid secret, Guid token, Guid ticket, double now,
        ulong steam, ulong expectedSteam, ushort player, ushort expectedPlayer) =>
        State == LoadReconnectState.Ready && now < Deadline && token == Token &&
        steam == expectedSteam && player == expectedPlayer && available.Contains(member) &&
        SameProof(ticket, Sign(secret, token, player, steam));

    internal static LoadReconnectFailure FailureAt(LoadReconnectState state, double now, double deadline) {
        if (state == LoadReconnectState.Failed) return LoadReconnectFailure.HostFailed;
        if (now < deadline) return LoadReconnectFailure.None;
        return state == LoadReconnectState.Ready ? LoadReconnectFailure.ConnectionTimeout : LoadReconnectFailure.HostTimeout;
    }

    internal static bool KeepRoom(LoadReconnectFailure failure) => failure == LoadReconnectFailure.HostFailed;

    internal static bool PasswordAccepted(bool validTicket, string password, string supplied) =>
        validTicket || string.IsNullOrEmpty(password) || string.Equals(password, supplied, StringComparison.Ordinal);

    internal static bool IsRetry(Guid current, Guid incoming, Guid previousFailure, LoadReconnectState state) =>
        incoming != Guid.Empty && current != incoming && current == previousFailure &&
        (state == LoadReconnectState.Loading || state == LoadReconnectState.Ready);

    internal void Revoke(Guid member) => available.Remove(member);
    internal int Reservations(double now) => now < Deadline ? available.Count : 0;
    internal bool SuppressesPresence(Guid member, double now) =>
        now < Deadline && (State == LoadReconnectState.Loading || State == LoadReconnectState.Ready) &&
        available.Contains(member);
    internal static int Remaining(double deadline, double now) =>
        (int)Math.Ceiling(Math.Max(0, deadline - now));

    internal static bool SameProof(Guid left, Guid right) =>
        CryptographicOperations.FixedTimeEquals(left.ToByteArray(), right.ToByteArray());

    internal static Guid Sign(Guid secret, Guid token, ushort player, ulong steam) =>
        Hash(secret, new byte[] { 1 }.Concat(token.ToByteArray())
            .Concat(BitConverter.GetBytes(player)).Concat(BitConverter.GetBytes(steam)));

    internal static Guid SignControl(Guid secret, ushort action, Guid nonce, Guid token = default, Guid previous = default) =>
        Hash(secret, new byte[] { 2 }.Concat(BitConverter.GetBytes(action))
            .Concat(nonce.ToByteArray()).Concat(token.ToByteArray()).Concat(previous.ToByteArray()));

    static Guid Hash(Guid secret, IEnumerable<byte> bytes) {
        using var hmac = new HMACSHA256(secret.ToByteArray());
        return new Guid(hmac.ComputeHash(bytes.ToArray()).Take(16).ToArray());
    }
}
#endif

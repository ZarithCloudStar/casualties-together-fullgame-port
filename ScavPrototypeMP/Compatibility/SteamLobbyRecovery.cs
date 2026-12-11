#if FULLGAME
using System;
using System.Collections.Generic;
using CasualtiesTogetherUtils;
using Steamworks;
using UnityEngine;

namespace Together;

internal static class SteamLobbyRecovery {
    internal const string SessionKey = "ct_run_session";
    internal const string OwnerKey = "ct_run_host";
    internal const string ClosedKey = "ct_run_closed";
    internal const string PrivateRecoveryKey = "ct_private_recovery";
    internal const int IntentionalEnd = 1011;
    internal const string WaitLabel = "房主 Steam 掉线，正在重连（{0} 秒）";
    internal const string TimeoutMessage = "房主 Steam 重连超时，未找到或无法加入原会话的新大厅。";
    internal const string EndedMessage = "房主已结束 Steam 会话，或连接已被拒绝。";

    static SteamLobbyRecoveryWindow window = new();
    static readonly HashSet<ulong> rejected = new();
    static TransportSteamworks transport;
    static CallResult<LobbyMatchList_t> search;
    static CallResult<LobbyEnter_t> join;
    static ulong pendingJoin;
    static double nextSearch, joinEnds;
    static bool searchPending, releasedOldLobby;
    static float savedTimeScale;
    internal static bool Waiting => window.Waiting;
    static double Now => Time.realtimeSinceStartupAsDouble;
    internal static int Remaining => Math.Max(0, (int)Math.Ceiling(window.Deadline - Now));

    internal static bool OnOwnerLost(TransportSteamworks steam, ulong lobby, ulong owner, bool intentional) {
        if (Waiting) return !intentional && transport == steam && window.Owner == owner;
        if (pendingJoin != 0 || !Util.GameIsFull() || !Net.IsClient || !Util.IsInWorld() || ScavPlayer.LocalPlayer == null ||
            KSteam.LobbyId.m_SteamID != lobby || steam.RecoveryOwner != owner ||
            LoadReconnect.Waiting || LobbyHostTransfer.Busy || MultiplayerQuit.Quitting ||
            !window.Begin(owner, lobby, steam.RecoverySession, Now, intentional)) return false;

        transport = steam;
        savedTimeScale = Time.timeScale;
        Time.timeScale = 0f;
        UIMainMenu.SetOpen(false);
        LoadReconnectLoading.Show(Remaining, WaitLabel);
        nextSearch = Now;
        log.l($"[steam-recovery] waiting owner={owner} oldLobby={lobby}");
        return true;
    }

    internal static bool HandleConnectionLoss(TransportSteamworks steam, ulong owner, bool intentional, bool alreadyClosed) {
        if (!Waiting || transport != steam || owner != window.Owner) return false;
        if (intentional) {
            Fail(EndedMessage);
            return true;
        }
        steam.DetachRecoveryPeer(alreadyClosed);
        return true;
    }

    internal static void Tick() {
        if (!Waiting) {
            if (pendingJoin != 0 && Now >= joinEnds) {
                join?.Cancel();
                pendingJoin = 0;
            }
            return;
        }
        if (!Net.IsClient || Net.Transport != transport || !Util.IsInWorld()) { Reset(); return; }
        if (window.Expired(Now)) { Fail(TimeoutMessage); return; }
        LoadReconnectLoading.Update(Remaining);
        if (!KSteam.Loaded || window.Joining != 0 || Now < nextSearch) return;
        nextSearch = Now + 6; // Steam cancels the older request when a new one is made.
        try {
            SteamMatchmaking.AddRequestLobbyListStringFilter(SessionKey, window.Session.ToString("N"), ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListStringFilter(OwnerKey, window.Owner.ToString(), ELobbyComparison.k_ELobbyComparisonEqual);
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            search ??= CallResult<LobbyMatchList_t>.Create(OnSearch);
            var call = SteamMatchmaking.RequestLobbyList();
            searchPending = call != SteamAPICall_t.Invalid;
            if (searchPending) search.Set(call);
        } catch (InvalidOperationException ex) { log.warn($"[steam-recovery] search unavailable: {ex.Message}"); }
    }

    static Guid ReadSession(CSteamID lobby) =>
        Guid.TryParseExact(SteamMatchmaking.GetLobbyData(lobby, SessionKey), "N", out var id) ? id : Guid.Empty;

    internal static bool IsSessionClosed(CSteamID lobby) => SteamMatchmaking.GetLobbyData(lobby, ClosedKey) == "1";

    static void OnSearch(LobbyMatchList_t result, bool ioFailure) {
        searchPending = false;
        nextSearch = Now + 1;
        if (!Waiting || ioFailure || window.Expired(Now)) return;
        for (int i = 0; i < result.m_nLobbiesMatching; i++) {
            var lobby = SteamMatchmaking.GetLobbyByIndex(i);
            // Steam only exposes the authoritative owner after entering.
            if (rejected.Contains(lobby.m_SteamID) || IsSessionClosed(lobby) ||
                SteamMatchmaking.GetLobbyData(lobby, KSteam.LOBBYDATAKEY_VERSION) != Multiplayer.FULL_VERSION_TAG ||
                !ulong.TryParse(SteamMatchmaking.GetLobbyData(lobby, OwnerKey), out ulong advertisedOwner) ||
                !window.TryJoin(lobby.m_SteamID, advertisedOwner, ReadSession(lobby), Now)) continue;
            join ??= CallResult<LobbyEnter_t>.Create(OnJoin);
            // Steam allows only one regular lobby. Release the stale membership, leaving the P2P peer intact.
            if (!releasedOldLobby) {
                releasedOldLobby = true;
                SteamMatchmaking.LeaveLobby(new CSteamID(window.OldLobby));
            }
            var call = SteamMatchmaking.JoinLobby(lobby);
            if (call == SteamAPICall_t.Invalid) { window.Retry(); return; }
            pendingJoin = lobby.m_SteamID;
            joinEnds = Now + 60;
            join.Set(call);
            log.l($"[steam-recovery] joining replacement lobby={lobby}");
            return;
        }
    }

    // The separate recovery call result owns joining without replacing the current transport.
    internal static bool OwnsLobbyEnter(ulong lobby) => lobby != 0 && lobby == pendingJoin;
    internal static bool ReleasedOldLobby(ulong lobby) => Waiting && releasedOldLobby && window.OldLobby == lobby;

    static void OnJoin(LobbyEnter_t result, bool ioFailure) {
        ulong target = pendingJoin;
        pendingJoin = 0;
        var lobby = new CSteamID(result.m_ulSteamIDLobby);
        bool entered = !ioFailure && result.m_EChatRoomEnterResponse == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess;
        if (!entered) { if (Waiting) window.Retry(); return; }
        if (!Waiting || target != lobby.m_SteamID || window.Joining != target ||
            IsSessionClosed(lobby) ||
            !window.Matches(target, SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID, ReadSession(lobby), Now)) {
            if (lobby != KSteam.LobbyId) SteamMatchmaking.LeaveLobby(lobby);
            if (Waiting) {
                rejected.Add(lobby.m_SteamID);
                window.Retry();
            }
            return;
        }

        var steam = transport;
        ulong owner = window.Owner;
        KSteam.AdoptRecoveredLobby(lobby);
        steam.RememberRecoveryLobby(lobby);
        bool live = steam.HasLiveRecoveryPeer(owner);
        Reset();
        KSteam.UpdateRichPresence();
        log.l($"[steam-recovery] replacement joined lobby={lobby} existingPeer={live}");
        if (live) Multiplayer.DoMultiplayerStatusMessageLog("已重新加入房主的 Steam 大厅。");
        else {
            steam.DetachRecoveryPeer(alreadyClosed: false);
            LoadReconnect.ResumeRecoveredSteamLobby(lobby.m_SteamID, owner);
        }
    }

    internal static void Fail(string reason) {
        Reset();
        log.l($"[steam-recovery] {reason}");
        try { LoadReconnect.ReturnToMenu(); }
        finally {
            Net.ShutdownReset();
            Multiplayer.DoMultiplayerStatusMessageError(reason);
        }
    }

    internal static void Reset() {
        if (!Waiting) return;
        if (searchPending) search?.Cancel();
        searchPending = false;
        releasedOldLobby = false;
        rejected.Clear();
        // Keep the in-flight join callback to leave a late-arriving membership after cancellation.
        window = new();
        transport = null;
        Time.timeScale = savedTimeScale;
        LoadReconnectLoading.Hide();
    }
}
#endif

#if FULLGAME
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using CasualtiesTogetherUtils;
using LiteNetLib;
using LiteNetLib.Utils;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Together;

internal static class LoadReconnect {
    const string StateKey = "loadState", TokenKey = "loadToken", WindowKey = "loadWindow";
    const uint ProbeMagic = 0x314c5443;
    const ushort Poll = 10, Leave = 11;
    const string HostFailedRejection = "Host load failed.";
    const string InvalidTicketRejection = "Load rejoin ticket is invalid or expired.";
    internal const string DetachReason = "Load reconnect: replacing previous connection";
    const int StartPayloadBytes = 4 * 16 + sizeof(ushort) + 2 * sizeof(ulong) + sizeof(int);
    static readonly int[] DirectDelays = { 1, 2, 3, 5 };

    internal sealed class Member {
        internal Guid Id = Guid.NewGuid(), Secret = Guid.NewGuid();
        internal ulong Steam;
        internal ushort Player;
        internal string Name;
        internal Color24 Color;
        internal byte Character;
        internal bool Unchipped;
        internal ScavPlayer OldPlayer;
        internal bool QuietlyDetached;
        internal IPEndPoint ProbeEndpoint;
        internal Guid ProbeNonce;
    }

    sealed class ClientWait {
        internal Guid Id, Secret, Token, Ticket, Probe;
        internal ulong Steam, Lobby, Owner;
        internal ushort Player;
        internal IPEndPoint Address;
        internal double Deadline, NextPoll, NextDial;
        internal int PollIndex, DialIndex, OldScene;
        internal bool Ready, Dialing, Failed, PendingDetach, Baseline;
        internal bool HadWorld, SceneQueued, WorldLoading, LobbyRecovery;
        internal readonly List<byte[]> DeferredLes = new();
        internal int DeferredBytes;
        internal LoadReconnectFailure Failure;
        internal string FailureDetail;
    }

    static LoadReconnectWindow window = new();
    static readonly Dictionary<Guid, Member> members = new();
    static ClientWait client;
    static bool saveCompleted;
    static float? previousTimeScale;
    static Guid previousFailedToken;
    static CSteamID hostLobby;
    static UnityEngine.UI.Image hostMenuCover;
    static Color hostMenuCoverColor;
    static bool returningHostToMenu;
    internal static bool HostLoading => window.State == LoadReconnectState.Loading;
    internal static bool SuppressReturnBroadcast => returningHostToMenu;
    internal static bool HostFailed => window.State == LoadReconnectState.Failed;
    internal static bool Returning => client?.Dialing == true;
    internal static bool Waiting => client != null && !client.Failed;
    internal static bool HoldClientSimulation => Waiting && client.HadWorld &&
        client.OldScene == SceneManager.GetActiveScene().handle;
    internal static bool Detached => client != null && !client.Dialing;
    static double Now => Time.realtimeSinceStartupAsDouble;

    internal static bool RetainsSteamMember(ulong steam) => members.Values.Any(member => member.Steam == steam);
    internal static void SteamMemberLeft(ulong steam) {
        foreach (var member in members.Values.Where(member => member.Steam == steam).ToArray())
            MemberExited(member);
    }

    static void MemberExited(Member member) {
        Remove(member);
        // The old player object has already gone away on a planned detach.
        if (member.QuietlyDetached) ScavPlayer.AnnounceDeparture(member.Name, member.Color);
    }

    internal static void MarkPlannedDetach(ScavPlayer player, string reason) {
        if (player == null || reason != DetachReason) return;
        var member = members.Values.FirstOrDefault(entry => ReferenceEquals(entry.OldPlayer, player));
        // A failure notice can overtake the old peer's close callback.
        if (member == null || !(HostFailed || window.SuppressesPresence(member.Id, Now))) return;
        player.QuietLoadDeparture = member.QuietlyDetached = true;
        member.OldPlayer = null;
    }

    internal static bool QuietLoadArrival(Member member) =>
        member != null && window.SuppressesPresence(member.Id, Now);
    static void Remove(Member member) {
        window.Revoke(member.Id);
        members.Remove(member.Id);
    }

    internal static void Begin(IEnumerable<ScavPlayer> players) {
        if (HostLoading || !Net.IsHost) return;
        previousFailedToken = HostFailed ? window.Token : Guid.Empty;
        if (!HostFailed) members.Clear();
        bool steam = Net.TryGetSteamTransport(out _);
        var connected = new List<Member>();
        foreach (var player in players) {
            var member = new Member {
                Steam = steam ? player.SteamId : 0, Player = player.playerId.id, Name = player.playerName,
                Color = player.playerColor, Character = player.characterSelected, Unchipped = player.modUnchipped,
                OldPlayer = player
            };
            if (steam)
                foreach (var existing in members.Values.Where(entry => entry.Steam == member.Steam).ToArray())
                    Remove(existing);
            members.Add(member.Id, member);
            connected.Add(member);
        }
        window.Begin(Now, members.Keys);
        saveCompleted = false;
        hostLobby = steam ? KSteam.LobbyId : CSteamID.Nil;
        hostMenuCover = PreRunScript.instance != null ? PreRunScript.instance.cover : null;
        if (hostMenuCover != null) hostMenuCoverColor = hostMenuCover.color;
        if (!Publish("loading"))
            throw new InvalidOperationException("Could not publish the load window to the current Steam lobby.");
        LoadReconnectLoading.BlockHostMenuInput();
        foreach (var member in connected) {
            var writer = Net.CreateWriter(PortMsgId.CLIENT_LoadStart);
            writer.Put(window.Token);
            writer.Put(member.Id);
            writer.Put(member.Secret);
            writer.Put(LoadReconnectWindow.Sign(member.Secret, window.Token, member.Player, member.Steam));
            writer.Put(member.Player);
            writer.Put(member.Steam);
            writer.Put(hostLobby.m_SteamID);
            writer.Put(LoadReconnectWindow.Seconds);
            Net.Server_SendToClientsVeryReliable(writer, new knetid[] { member.Player });
        }
        log.l($"LOAD RECONNECT: loading, guests={members.Count}");
    }

    static bool Publish(string state) {
        if (Net.Transport is not TransportSteamworks) return true;
        if (!HasHostLobby()) return false;
        string token = window.Token.ToString("N");
        bool joinable = SteamMatchmaking.SetLobbyJoinable(KSteam.LobbyId, state != "loading");
        bool currentToken = SteamMatchmaking.SetLobbyData(KSteam.LobbyId, TokenKey, token);
        bool currentState = SteamMatchmaking.SetLobbyData(KSteam.LobbyId, StateKey, state);
        // Poll a single atomic value. Individual fields are also exposed for the lobby.
        bool published = SteamMatchmaking.SetLobbyData(KSteam.LobbyId, WindowKey,
            $"{state}:{token}:{previousFailedToken:N}");
        return joinable && currentToken && currentState && published;
    }

    static bool HasHostLobby() => KSteam.IS_IN_LOBBY && hostLobby != CSteamID.Nil &&
        KSteam.LobbyId == hostLobby && SteamMatchmaking.GetLobbyOwner(hostLobby) == KSteam.GetLocalUserSteamID();

    internal static void SaveCompleted(bool success) {
        if (!HostLoading) return;
        if (!success) FailHost();
        else saveCompleted = true;
    }

    internal static void FailHost() {
        if (!HostLoading) return;
        window.Fail();
        if (!Publish("failed")) log.warn("LOAD RECONNECT: could not publish failed to the original lobby");
        foreach (var member in members.Values) {
            if (Net.Transport is TransportLiteNetLib status && member.ProbeEndpoint != null)
                SendDirectState(status, member, member.ProbeEndpoint, member.ProbeNonce);
            var writer = Net.CreateWriter(PortMsgId.CLIENT_LoadFailed);
            writer.Put(window.Token);
            // Guests that haven't detached yet can receive the failure immediately.
            if (ScavPlayer.TryGetPlayerFromClientId(member.Player, out var player) && player != null &&
                (member.Steam == 0 ? Net.Transport is TransportLiteNetLib direct && direct.HasLoadPeer(member.Player, member.Name) :
                    player.SteamId == member.Steam))
                Net.Server_SendToClientsVeryReliable(writer, new knetid[] { member.Player });
        }
        log.warn("LOAD RECONNECT: failed; preserving room");
        Multiplayer.DoMultiplayerStatusMessageError(Lang.Get("load_reconnect_failed"));
        // Defer scene teardown out of save/worldgen coroutines.
        Util.StartCoroutine(ReturnHostToMenu(window.Token));
    }

    static System.Collections.IEnumerator ReturnHostToMenu(Guid token) {
        yield return null;
        if (!HostFailed || token != window.Token || !Net.IsHost || !Net.IsRunning) yield break;
        returningHostToMenu = true;
        try {
            RestoreHostMenuCover();
            LoadReconnectLoading.Hide();
            ReturnToMenu();
        }
        finally { returningHostToMenu = false; }
    }

    static void RestoreHostMenuCover() {
        if (hostMenuCover != null) hostMenuCover.color = hostMenuCoverColor;
        hostMenuCover = null;
    }

    internal static bool Approve(ref Multiplayer.IntroductionPlayerInfo intro, ulong authenticatedSteam, out string reason) {
        reason = null;
        if (intro.loadToken == Guid.Empty) {
            if (HostLoading) reason = "Host is loading a save.";
            return false;
        }
        if (!members.TryGetValue(intro.loadMember, out var member) || authenticatedSteam != member.Steam ||
            intro.loadSteam != member.Steam || intro.loadPlayer != member.Player ||
            (member.Steam != 0 && !IsSteamLobbyMember(member.Steam))) {
            reason = InvalidTicketRejection;
            return false;
        }
        if (HostFailed && intro.loadToken == window.Token) {
            reason = HostFailedRejection;
            return false;
        }
        if (!window.CanUse(member.Id, member.Secret, intro.loadToken, intro.loadTicket, Now,
                authenticatedSteam, member.Steam, intro.loadPlayer, member.Player)) {
            reason = InvalidTicketRejection;
            return false;
        }
        intro.userName = member.Name;
        intro.color = member.Color;
        intro.characterSelected = member.Character;
        intro.loadReturner = member;
        return true;
    }

    internal static bool IsSteamLobbyMember(ulong steam) {
        if (!KSteam.IS_IN_LOBBY) return false;
        var lobby = KSteam.LobbyId;
        int count = SteamMatchmaking.GetNumLobbyMembers(lobby);
        for (int i = 0; i < count; i++)
            if (SteamMatchmaking.GetLobbyMemberByIndex(lobby, i).m_SteamID == steam) return true;
        return false;
    }

    internal static int ReservedSlots => window.Reservations(Now);
    internal static void Accepted(Member member) => Remove(member);

    [ClientReceiver((ushort)PortMsgId.CLIENT_LoadStart)]
    static void ReceiveStart(knetid _, NetDataReader reader) {
        if (!Net.IsClient || client != null || reader.AvailableBytes != StartPayloadBytes) return;
        var next = new ClientWait {
            Token = reader.GetGuid(), Id = reader.GetGuid(), Secret = reader.GetGuid(), Ticket = reader.GetGuid(),
            Player = reader.GetUShort(), Steam = reader.GetULong(), Lobby = reader.GetULong()
        };
        if (reader.GetInt() != LoadReconnectWindow.Seconds || next.Token == Guid.Empty) return;
        if (next.Lobby != 0) {
            if (!KSteam.IS_IN_LOBBY || KSteam.LobbyId.m_SteamID != next.Lobby ||
                next.Steam != KSteam.GetLocalUserSteamID().m_SteamID) return;
            next.Owner = SteamMatchmaking.GetLobbyOwner(KSteam.LobbyId).m_SteamID;
            if (next.Owner == 0) return;
        } else if (Net.Transport is TransportLiteNetLib direct) {
            next.Address = direct.LoadReconnectEndpoint;
            if (next.Address == null || next.Steam != 0) return;
        } else return;
        SteamLobbyRecovery.Reset();
        client = next;
        StartWait(next);
    }

    [ClientReceiver((ushort)PortMsgId.CLIENT_LoadFailed)]
    static void ReceiveFailure(knetid _, NetDataReader reader) {
        if (client != null && reader.AvailableBytes == 16 && client.Token == reader.GetGuid())
            client.Failure = LoadReconnectFailure.HostFailed;
    }

    static void StartWait(ClientWait wait) {
        wait.Deadline = Now + LoadReconnectWindow.Seconds;
        wait.NextPoll = wait.NextDial = 0;
        wait.DeferredLes.Clear();
        wait.DeferredBytes = 0;
        wait.OldScene = SceneManager.GetActiveScene().handle;
        wait.PollIndex = wait.DialIndex = 0;
        wait.Ready = wait.Dialing = wait.Failed = wait.Baseline = wait.SceneQueued = wait.WorldLoading = false;
        wait.PendingDetach = true;
        wait.Failure = LoadReconnectFailure.None;
        wait.FailureDetail = null;
        wait.HadWorld = Util.IsInWorld();
        if (wait.HadWorld) {
            LoadReconnectLoading.CacheWorldLoading();
            previousTimeScale = Time.timeScale;
            Time.timeScale = 0f;
        }
        UIMainMenu.SetOpen(false);
        LoadReconnectLoading.Show(LoadReconnectWindow.Seconds, wait.LobbyRecovery ? SteamLobbyRecovery.WaitLabel : null);
    }

    internal static void ResumeRecoveredSteamLobby(ulong lobby, ulong owner) {
        var wait = new ClientWait { LobbyRecovery = true, Lobby = lobby, Owner = owner };
        client = wait;
        StartWait(wait);
        wait.PendingDetach = false;
        wait.Ready = true;
        wait.NextDial = Now + 1; // Allow the replacement membership update to reach the host.
    }

    internal static void CancelSteamLobbyRecovery() {
        if (client?.LobbyRecovery != true) return;
        client = null;
        ReleaseFreeze();
        LoadReconnectLoading.Hide();
    }

    internal static System.Collections.IEnumerator GuardHostLoad(System.Collections.IEnumerator routine) {
        var token = window.Token;
        return GuardLoad(routine, () => HostLoading && token == window.Token, SaveSlots.CancelLoad);
    }

    internal static System.Collections.IEnumerator GuardClientMenuLoad(System.Collections.IEnumerator routine) {
        var wait = client;
        var token = wait.Token;
        return GuardLoad(routine, () => client == wait && wait.Token == token && wait.Dialing &&
            wait.Failure == LoadReconnectFailure.None && Now < wait.Deadline,
            () => wait.Failure = LoadReconnectFailure.ConnectionInterrupted);
    }

    static System.Collections.IEnumerator GuardLoad(System.Collections.IEnumerator routine, Func<bool> currentLoad, Action onFailure) {
        var stack = new Stack<System.Collections.IEnumerator>();
        stack.Push(routine);
        try {
            while (stack.Count != 0 && currentLoad()) {
                var current = stack.Peek();
                bool more;
                object value;
                try {
                    more = current.MoveNext();
                    value = more ? current.Current : null;
                } catch (Exception ex) {
                    log.error($"LOAD RECONNECT: scene load failed: {ex}");
                    onFailure();
                    yield break;
                }
                if (!more) (stack.Pop() as IDisposable)?.Dispose();
                else if (value is System.Collections.IEnumerator nested && value is not CustomYieldInstruction) stack.Push(nested);
                else yield return value;
            }
        } finally {
            while (stack.Count != 0) (stack.Pop() as IDisposable)?.Dispose();
        }
    }

    static void ReleaseFreeze() {
        if (!previousTimeScale.HasValue) return;
        Time.timeScale = previousTimeScale.Value;
        previousTimeScale = null;
    }

    internal static void WriteIntro(NetDataWriter writer) {
        if (!Returning || client.LobbyRecovery) return;
        writer.Put(client.Token);
        writer.Put(client.Id);
        writer.Put(client.Ticket);
        writer.Put(client.Player);
        writer.Put(client.Steam);
    }

    internal static bool ClientConnectionLost(string reason = null, bool intentional = false) {
        if (client == null) return false;
        if (client.Dialing) {
            if (client.LobbyRecovery && intentional) {
                client.Failure = LoadReconnectFailure.ConnectionInterrupted;
                client.FailureDetail = string.IsNullOrEmpty(reason) ? SteamLobbyRecovery.EndedMessage :
                    $"{SteamLobbyRecovery.EndedMessage} {reason}";
                return true;
            }
            if (reason == HostFailedRejection) {
                client.Failure = LoadReconnectFailure.HostFailed;
                return true;
            }
            if (reason == InvalidTicketRejection) {
                client.Failure = LoadReconnectFailure.Ticket;
                return true;
            }
            if (client.SceneQueued) {
                client.Failure = LoadReconnectFailure.ConnectionInterrupted;
                return true;
            }
            client.Dialing = client.Baseline = false;
            client.DeferredLes.Clear();
            client.DeferredBytes = 0;
            client.NextDial = Now + (client.Lobby == 0 ? DirectDelays[client.DialIndex] : 1);
            if (client.DialIndex < DirectDelays.Length - 1) client.DialIndex++;
        }
        return true;
    }

    internal static bool ClientLobbyLost() {
        if (client == null) return false;
        client.Failure = LoadReconnectFailure.Lobby;
        return true;
    }

    internal static bool ClientWorldFailed(string detail = null) {
        if (!Returning) return false;
        client.Failure = LoadReconnectFailure.ConnectionInterrupted;
        client.FailureDetail = detail;
        return true;
    }

    internal static bool CanAnnounceWorld => !Returning ||
        (!client.SceneQueued && client.Failure == LoadReconnectFailure.None && Now < client.Deadline);

    internal static void WorldAnnouncement() {
        if (!Returning) return;
        client.SceneQueued = true;
    }

    internal static void LocalBaseline() {
        if (!Returning || Now >= client.Deadline) return;
        client.Baseline = true;
        LoadReconnectLoading.HideLabel();
    }

    internal static bool DeferLes(byte[] bytes) {
        if (!Returning || (!HoldClientSimulation && client.DeferredLes.Count == 0)) return false;
        int available = bytes.Length;
        if (client.DeferredBytes > 8 * 1024 * 1024 - available) {
            client.Failure = LoadReconnectFailure.ConnectionInterrupted;
            return true;
        }
        client.DeferredLes.Add(bytes);
        client.DeferredBytes += available;
        return true;
    }

    internal static void WorldLoadingStarted(WorldGeneration world) {
        if (HostLoading) {
            LoadReconnectLoading.BlockInput(world.loadingObject, duringGeneration: true);
            return;
        }
        if (!Returning || !client.SceneQueued || HoldClientSimulation || Now >= client.Deadline) return;
        ReleaseFreeze();
        client.WorldLoading = true;
        LoadReconnectLoading.HandOff(world.loadingObject, world.loadingText, !client.Baseline,
            LoadReconnectWindow.Remaining(client.Deadline, Now));
    }

    internal static void Tick() {
        LoadReconnectLoading.Tick();
        if (HostLoading) {
            double now = Now;
            if (now >= window.Deadline || !Net.IsHost || !Net.IsRunning ||
                Net.Transport is TransportSteamworks && !HasHostLobby() ||
                WorldSnapshotTransfer.Failed && Util.IsInWorld())
                SaveSlots.CancelLoad();
            else if (saveCompleted && Util.IsInWorld() && Util.IsWorldGenerated() && !SharedMain.LocalWorldIsGenerating &&
                ScavPlayer.LocalPlayer?.body != null && WorldGeneration.world?.loadingObject?.activeSelf == false &&
                (Net.Transport is not TransportSteamworks host || host.HasLoadListenSocket) &&
                Publish("ready") && window.Ready(now, true, true, true, true, true)) {
                hostMenuCover = null;
                log.l("LOAD RECONNECT: ready");
            }
        } else if (window.State == LoadReconnectState.Ready && members.Count != 0) {
            if (Now >= window.Deadline) members.Clear();
            else if (!Util.IsInWorld() || !Net.IsRunning) {
                window.Fail();
                Publish("failed");
            }
        }
        if (client == null) return;
        var wait = client;
        if (!HoldClientSimulation) ReleaseFreeze();
        if (wait.PendingDetach) {
            wait.PendingDetach = false;
            DisconnectPeer();
        }
        if (wait.Failure != LoadReconnectFailure.None) {
            FailClient(wait.Failure);
            return;
        }
        if (FinishClientIfReady(wait)) return;
        var failure = LoadReconnectWindow.FailureAt(wait.Ready ? LoadReconnectState.Ready : LoadReconnectState.Loading,
            Now, wait.Deadline);
        if (!wait.Failed && failure != LoadReconnectFailure.None) {
            FailClient(failure);
            return;
        }
        if (wait.Dialing && !HoldClientSimulation && wait.DeferredLes.Count != 0) {
            foreach (var data in wait.DeferredLes)
                ScavEntityTypesMap.ReceiveLesBytes(data);
            wait.DeferredLes.Clear();
            wait.DeferredBytes = 0;
        }
        if (FinishClientIfReady(wait)) return;
        if (!wait.Failed && !wait.Baseline)
            LoadReconnectLoading.Update(LoadReconnectWindow.Remaining(wait.Deadline, Now));
        if (Now >= wait.NextPoll) {
            if (wait.Lobby != 0) {
                wait.NextPoll = Now + 0.5;
                var lobby = new CSteamID(wait.Lobby);
                if (!KSteam.IS_IN_LOBBY || KSteam.LobbyId != lobby ||
                    SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID != wait.Owner) {
                    FailClient(LoadReconnectFailure.Lobby);
                    return;
                }
                if (!wait.LobbyRecovery) {
                    SteamMatchmaking.RequestLobbyData(lobby);
                    string[] state = SteamMatchmaking.GetLobbyData(lobby, WindowKey).Split(':');
                    if (state.Length == 3 && Guid.TryParseExact(state[1], "N", out Guid token) &&
                        Guid.TryParseExact(state[2], "N", out Guid failed))
                        Observe(wait, ParseState(state[0]), token, failed);
                }
            } else if (Net.Transport is TransportLiteNetLib direct) {
                wait.NextPoll = Now + DirectDelays[Math.Min(wait.PollIndex, DirectDelays.Length - 1)];
                if (wait.PollIndex < DirectDelays.Length - 1) wait.PollIndex++;
                wait.Probe = Guid.NewGuid();
                SendProbe(direct, wait, Poll);
            }
        }
        if (wait.Failure != LoadReconnectFailure.None) {
            FailClient(wait.Failure);
            return;
        }
        if (wait.Ready && !wait.Dialing && !wait.PendingDetach &&
            Now < wait.Deadline && Now >= wait.NextDial) {
            wait.Dialing = true;
            // Drop the old session only now. A new peer reaches the normal
            // transport-connected hook and receives its own LES baseline.
            Net.RestartClientSessionForLoad();
            if (Net.Transport is TransportSteamworks steam) {
                if (steam.CreateClientSocket()) steam.SendClientIntroWhenConnected();
                else {
                    steam.DetachLoadPeer();
                    ClientConnectionLost();
                }
            } else if (Net.Transport is TransportLiteNetLib direct) {
                if (!direct.ConnectLoadPeer(wait.Address)) ClientConnectionLost();
            }
        }
    }

    static bool FinishClientIfReady(ClientWait wait) {
        if (!wait.WorldLoading || !wait.Baseline) return false;
        LoadReconnectLoading.Hide(keepGenerationInput: true);
        client = null;
        if (wait.LobbyRecovery) Multiplayer.DoMultiplayerStatusMessageLog("已重新连接房主，正在同步世界。");
        return true;
    }

    static LoadReconnectState ParseState(string state) => state switch {
        "loading" => LoadReconnectState.Loading,
        "ready" => LoadReconnectState.Ready,
        "failed" => LoadReconnectState.Failed,
        _ => LoadReconnectState.None
    };

    static void Observe(ClientWait wait, LoadReconnectState state, Guid token, Guid failed) {
        if (state == LoadReconnectState.Failed && token != Guid.Empty && token != wait.Token && failed == wait.Token) {
            wait.Token = token;
            if (!wait.Failed) wait.Failure = LoadReconnectFailure.HostFailed;
            return;
        }
        if ((wait.Failed || Now < wait.Deadline) && LoadReconnectWindow.IsRetry(wait.Token, token, failed, state)) {
            wait.Token = token;
            wait.Ticket = LoadReconnectWindow.Sign(wait.Secret, token, wait.Player, wait.Steam);
            StartWait(wait);
        }
        if (token != wait.Token || wait.Failed) return;
        if (state == LoadReconnectState.Failed)
            wait.Failure = LoadReconnectWindow.FailureAt(state, Now, wait.Deadline);
        else if (state == LoadReconnectState.Ready) wait.Ready = true;
    }

    static void DisconnectPeer() {
        if (Net.Transport is TransportSteamworks steam) steam.DetachLoadPeer();
        else if (Net.Transport is TransportLiteNetLib direct) direct.DetachLoadPeer();
    }

    static void FailClient(LoadReconnectFailure failure) {
        string detail = failure == LoadReconnectFailure.ConnectionInterrupted ? client.FailureDetail : null;
        bool lobbyRecovery = client.LobbyRecovery;
        client.Failed = true;
        client.Dialing = client.Ready = false;
        client.Failure = LoadReconnectFailure.None;
        client.FailureDetail = null;
        DisconnectPeer();
        ReleaseFreeze();
        LoadReconnectLoading.Hide();
        try { ReturnToMenu(); }
        catch (Exception ex) {
            log.error($"LOAD RECONNECT: could not return via the game camera: {ex}");
            SceneManager.LoadScene("PreGen");
        }
        finally {
            if (lobbyRecovery || !LoadReconnectWindow.KeepRoom(failure)) Net.ShutdownReset();
        }
        string key = failure switch {
            LoadReconnectFailure.HostFailed => "load_reconnect_failed",
            LoadReconnectFailure.HostTimeout => "load_reconnect_timeout",
            LoadReconnectFailure.Ticket => "load_reconnect_ticket",
            LoadReconnectFailure.Lobby => "load_reconnect_lobby",
            LoadReconnectFailure.ConnectionInterrupted => "load_reconnect_interrupted",
            _ => "load_reconnect_connection"
        };
        Multiplayer.DoMultiplayerStatusMessageError(detail ?? (lobbyRecovery ? SteamLobbyRecovery.TimeoutMessage : Lang.Get(key)));
    }

    internal static void ReturnToMenu() {
        Multiplayer.showMultiplayerMenu = true;
        if (!Util.IsInWorld()) {
            UIMainMenu.SetOpen(true);
            return;
        }
        var loading = WorldGeneration.world?.loadingObject;
        if (loading != null) loading.SetActive(false);
        if (PlayerCamera.main != null) PlayerCamera.main.ToMainMenu();
        else SceneManager.LoadScene("PreGen");
    }

    static void SendProbe(TransportLiteNetLib transport, ClientWait wait, ushort action) {
        var writer = new NetDataWriter();
        writer.Put(ProbeMagic);
        writer.Put(action);
        writer.Put(wait.Id);
        writer.Put(wait.Probe);
        writer.Put(LoadReconnectWindow.SignControl(wait.Secret, action, wait.Probe));
        transport.SendLoadControl(writer, wait.Address);
    }

    internal static void DirectControl(TransportLiteNetLib transport, IPEndPoint endpoint, NetDataReader reader) {
        if (reader.AvailableBytes < 6 || reader.GetUInt() != ProbeMagic) return;
        ushort action = reader.GetUShort();
        if (Net.IsServer) {
            if (reader.AvailableBytes != 48 || (action != Poll && action != Leave)) return;
            Guid id = reader.GetGuid(), nonce = reader.GetGuid(), proof = reader.GetGuid();
            if (!members.TryGetValue(id, out var member) || member.Steam != 0 ||
                !LoadReconnectWindow.SameProof(proof, LoadReconnectWindow.SignControl(member.Secret, action, nonce))) return;
            if (action == Leave) { MemberExited(member); return; }
            member.ProbeEndpoint = endpoint;
            member.ProbeNonce = nonce;
            SendDirectState(transport, member, endpoint, nonce);
        } else if (client is { Lobby: 0 } wait && endpoint.Equals(wait.Address) && reader.AvailableBytes == 64 &&
            action >= (ushort)LoadReconnectState.Loading && action <= (ushort)LoadReconnectState.Failed) {
            Guid nonce = reader.GetGuid(), token = reader.GetGuid(), failed = reader.GetGuid(), proof = reader.GetGuid();
            if (nonce != wait.Probe || !LoadReconnectWindow.SameProof(proof,
                LoadReconnectWindow.SignControl(wait.Secret, action, nonce, token, failed))) return;
            Observe(wait, (LoadReconnectState)action, token, failed);
        }
    }

    static void SendDirectState(TransportLiteNetLib transport, Member member, IPEndPoint endpoint, Guid nonce) {
        var writer = new NetDataWriter();
        ushort action = (ushort)window.State;
        writer.Put(ProbeMagic);
        writer.Put(action);
        writer.Put(nonce);
        writer.Put(window.Token);
        writer.Put(previousFailedToken);
        writer.Put(LoadReconnectWindow.SignControl(member.Secret, action, nonce, window.Token, previousFailedToken));
        transport.SendLoadControl(writer, endpoint);
    }

    internal static void Reset() {
        if (client is { Lobby: 0 } wait && Net.Transport is TransportLiteNetLib direct) {
            wait.Probe = Guid.NewGuid();
            for (int i = 0; i < 3; ++i) SendProbe(direct, wait, Leave);
        }
        client = null;
        window = new();
        previousFailedToken = Guid.Empty;
        hostLobby = CSteamID.Nil;
        RestoreHostMenuCover();
        members.Clear();
        ReleaseFreeze();
        LoadReconnectLoading.Hide();
    }
}
#endif



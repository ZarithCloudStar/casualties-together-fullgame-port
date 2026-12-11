using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Together;
using CasualtiesTogetherUtils;
using LiteNetLib;
using LiteNetLib.Utils;
using Steamworks;
using UnityEngine;

namespace Together
{
    internal sealed class LobbyHostTransfer : CasualtiesTogetherSingleton
    {
        internal enum TransferMode : byte { NextLayer, LobbyWithSave, LobbyOnly, LobbyOnlyAuto }
        private enum Phase { Idle, Offered, Accepted, Preparing, Ready, CommitApproved, Switching, Reconnecting, Resuming, RollingBack }
        private enum Message : byte { Offer, Answer, Prepare, Begin, Chunk, Ready, Abort, Arrived, Complete, Commit, CommitAck }
        private const string MessageName = "together.host-transfer.v3";
        private const int Protocol = 3, ChunkSize = 12288;
        private static LobbyHostTransfer instance;
        private static string id, targetName, stage, password, runSettings;
        private static string originalRunSettings;
        private static string authorityPayload;
        private static object stagedAuthority;
        private static int sourceSlot, receiveSlot;
        private static ulong lobby, originalHost, target;
        private static Phase phase;
        private const string ReadyLobbyKey = "together_transfer_ready";
        private const string CompleteLobbyKey = "together_transfer_complete";
        private const string ReturnersLobbyKey = "together_transfer_returners";
        private const string RollbackLobbyKey = "together_transfer_rollback";
        private const double ReconnectGrace = 5;
        private static double reconnectDeadline;
        private static ulong returnLobby, returnHost;
        private static readonly HashSet<ulong> returners = new();
        private static int pendingLoadSlot;
        private static bool detached;
        private static bool sourceCheckpointReady;
        private static MultiplayerGameRules switchRules;
        private static Action rollbackSave;
        private static Action rollbackAuthority;
        private static object trustTransport;
        private static bool oldConnectionClosed;
        private static bool ownershipRequested, rollbackAwaitingOwner;
        private static double nextArrival;
        private static double deadline;
        private static int depth, expectedBytes, received;
        private static string expectedHash;
        private static byte[] incoming;
        private static HashSet<ulong> members = new HashSet<ulong>(), ready = new HashSet<ulong>(), arrived = new HashSet<ulong>();
        private static readonly HashSet<ulong> commitAcks = new HashSet<ulong>();
        private static WorldGeneration queuedWorld;
        private static bool boundaryArmed;
        private static bool pendingTransferredLoad;
        private static ulong pendingLoadLobby;
        private static TransferMode mode;
        private static bool continueWhenAccepted;
        private static bool continuingForTransfer;
        private static double autoResumeDeadline;
        private static bool holdLobbyAutoStart;
        private static ulong heldLobby;
        private static bool reconnectAttemptScheduled;
        private static bool leaveAfterComplete;
        private static Action<bool, string> leaveCompletion;
        private static ulong Local => KSteam.GetLocalUserSteamID().m_SteamID;
        private static string T(string key, string fallback) => Lang.Get("host_transfer_" + key, true) ?? fallback;
        private static bool Accepted => phase >= Phase.Accepted && phase <= Phase.Reconnecting;
        private static bool Preparing => phase >= Phase.Preparing && phase <= Phase.CommitApproved;
        private static bool Switching => phase == Phase.Switching || phase == Phase.Reconnecting || phase == Phase.RollingBack;
        internal static bool HasRequest => id != null;
        internal static bool CanCancel => id != null && Local == originalHost && !Switching && !ownershipRequested;
        internal static bool IncludesSave => mode == TransferMode.NextLayer || mode == TransferMode.LobbyWithSave;
        internal static bool InDebugMap => WorldGeneration.world != null &&
            WorldGeneration.world.biomeOverride == WorldGeneration.OverrideSceneType.Debug;
        internal static bool PauseAutoContinue => HostTransferUI.SelectingAtExit || (id != null && mode == TransferMode.NextLayer && !Accepted);
        internal static string Status => id == null ? (AwaitingTransferredLoad ? T("status_hosting", "You are hosting the transferred expedition. Select Resume Expedition.") : T("status_none", "No transfer queued."))
            : targetName + ": " + (Switching ? T("status_reconnecting", "reconnecting players") : Preparing ? T("status_preparing", "preparing transfer") : Accepted ? T("status_accepted", "accepted; waiting to continue") : T("status_waiting", "waiting for acceptance"));
        internal static bool IsCurrentOffer(string token) => id == token && Local == target && phase == Phase.Offered;
        internal static bool Busy => phase >= Phase.Preparing;
        internal static bool AwaitingTransferredLoad => pendingTransferredLoad && Net.IsRunning && Net.IsHost && KSteam.LobbyId.m_SteamID == pendingLoadLobby;
        internal static bool HoldLobbyAutoStart => holdLobbyAutoStart && Net.IsRunning && Net.IsHost && KSteam.LobbyId.m_SteamID == heldLobby;
        internal static bool RequiresTrustRepublish => Net.IsHost && trustTransport != null &&
            ReferenceEquals(trustTransport, Net.Transport);

        internal static bool CanReturnAfterTransfer(ulong steam) => steam != 0 && Net.IsRunningSteam && Net.IsHost &&
            returnLobby != 0 && KSteam.LobbyId.m_SteamID == returnLobby && Local == returnHost &&
            SteamMatchmaking.GetLobbyOwner(new CSteamID(returnLobby)).m_SteamID == returnHost && returners.Contains(steam);

        internal static bool CanRejoinLobby(KSteam.Lobby room)
        {
            if (!KSteam.Loaded || room?.metadata == null ||
                !room.metadata.TryGetValue(CompleteLobbyKey, out var complete) ||
                !room.metadata.TryGetValue(ReturnersLobbyKey, out var data)) return false;
            if (!Guid.TryParseExact(complete, "N", out _)) return false;
            string[] fields = data.Split(':');
            return fields.Length == 3 && fields[0] == complete &&
                ulong.TryParse(fields[1], out ulong owner) && owner != 0 &&
                (room.ownerID.m_SteamID == 0 || room.ownerID.m_SteamID == owner) &&
                fields[2].Split(',').Contains(FormattableString.Invariant($"{Local}"));
        }

        internal static string ResumeLabel => T("resume", "Resume Expedition");

#if FULLGAME
        internal static bool PrepareResume()
        {
            if (!AwaitingTransferredLoad || Busy || WorldMP.IsMenuLoadPending) return false;
            if (SaveSlots.Enabled && !SaveSlots.LoadPrepared) {
                if (pendingLoadSlot == 0) SaveSlots.PrepareTransferredWorkingLoad();
                else SaveSlots.PrepareTransferredLoad(pendingLoadSlot);
            }
            return true;
        }

        internal static void TransferredLoadCompleted(int slot)
        {
            if (AwaitingTransferredLoad && (pendingLoadSlot == slot || pendingLoadSlot == 0 && slot == -1))
                pendingTransferredLoad = false;
        }
#endif

        // A failed P2P dial during the handoff must not make the client leave
        // the Steam lobby. The lobby is the recovery channel for the next
        // attempt, and the transfer deadline still bounds the retry window.
        internal static bool KeepLobbyForReconnect(ulong peer)
        {
            return (phase == Phase.Reconnecting && peer == target || phase == Phase.RollingBack && peer == originalHost) && Net.IsClient
                && KSteam.IS_IN_LOBBY && KSteam.LobbyId.m_SteamID == lobby;
        }

        internal static void ScheduleReconnect()
        {
            if (reconnectAttemptScheduled || instance == null) return;
            reconnectAttemptScheduled = true;
            instance.StartCoroutine(RetryClientConnection());
        }

        private static IEnumerator RetryClientConnection()
        {
            string transfer = id;
            double delay = 0.75;
            try
            {
                while (id == transfer && (phase == Phase.Reconnecting || phase == Phase.RollingBack) && Net.IsClient
                    && KSteam.IS_IN_LOBBY && KSteam.LobbyId.m_SteamID == lobby)
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                    {
                        Abort("Reconnect timed out. Save/backups preserved; do not assume completion.");
                        yield break;
                    }

                    yield return new WaitForSecondsRealtime((float)delay);
                    if (id != transfer || (phase != Phase.Reconnecting && phase != Phase.RollingBack) || !Net.IsClient) yield break;
                    if (!Net.TryGetSteamTransport(out var transport))
                    {
                        Abort("The Steam transport disappeared during handoff. Save/backups preserved.");
                        yield break;
                    }

                    if (transport.CreateClientSocket())
                    {
                        transport.SendClientIntroWhenConnected();
                        Say("Retrying the connection to the new host.");
                        yield break;
                    }

                    delay = Math.Min(delay * 2, 4);
                }
            }
            finally { reconnectAttemptScheduled = false; }
        }

        private void Awake()
        {
            instance = this;
            Multiplayer.RegisterCustomClientReceiver(MessageName, ClientMessage);
            Multiplayer.RegisterCustomServerReceiver(MessageName, ServerMessage);
            WorldMP.OnWorldgenFinish += OnWorldFinished;
        }
        private static void Say(string text)
        {
            Plugin.Logger?.LogInfo("[LobbyTransfer] " + text);
            LightDiagnostics.HostTransfer(text);
            ConsoleScript.instance?.LogToConsole("[LobbyTransfer] " + text);
            Multiplayer.DoMultiplayerStatusMessageLog("[LobbyTransfer] " + text);
        }
        private static string ReadText(NetDataReader r) => r.GetString(32768);
        private static NetDataWriter Packet(Message kind)
        {
            var w = Multiplayer.CreateNamedWriter(MessageName);
            w.Put(Protocol); w.Put((byte)kind); w.Put(id ?? ""); return w;
        }
        private static NetDataWriter RequestPacket(Message kind)
        {
            var w = Packet(kind);
            w.Put(lobby); w.Put(originalHost); w.Put(target); w.Put(targetName); w.Put((byte)mode);
            return w;
        }
        private static void EnterPhase(Phase next, double timeout)
        {
            phase = next;
            deadline = Time.realtimeSinceStartupAsDouble + timeout;
        }
        private static void SendAll(NetDataWriter w) => Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, w, ServerMain.AllClientIdsExceptHost);
        // Completion can race character admission: the former host may still be a
        // pending connection, not a regular ScavPlayer, so Server_SendToClients
        // has no recipient for it. Send this control packet through Steam directly.
        private static void SendAllControl(NetDataWriter w)
        {
            if (!Net.TryGetSteamTransport(out var transport)) return;
            var bytes = w.AsReadOnlySpan();
            foreach (ulong steam in members)
            {
                if (steam == Local) continue;
                transport.SendThroughSteamSocket(steam, bytes, Steamworks.Constants.k_nSteamNetworkingSend_Reliable);
            }
        }
        private static void Reply(Message kind, bool yes = true)
        {
            var w = Packet(kind); w.Put(yes);
            if (kind == Message.Ready && stagedAuthority != null) w.Put(true);
            Net.Client_Send(DeliveryMethod.ReliableOrdered, w);
        }
        private static ScavPlayer Find(ulong steam) => ScavPlayer.AllPlayers.FirstOrDefault(p => p != null && p.SteamId == steam);
        // Slot-backed saves live beside the working directory, not inside it.
        // Moving the wrong root during install would also move mp_save/slots and
        // make the just-imported receive slot appear empty.
        private static string ActiveSaveRoot {
            get {
#if FULLGAME
                if (SaveSlots.Enabled) return SaveSlots.DirectoryPath;
#endif
                return SavesystemPatch.mpsavefolder;
            }
        }
        private static HashSet<ulong> CurrentMembers() => new HashSet<ulong>(ScavPlayer.AllPlayers.Where(p => p != null).Select(p => p.SteamId));
        internal static void OnReliablePeerFailure(ulong peer, string reason)
        {
            if (id != null && Local == originalHost && peer == target) Abort(reason);
        }
        internal static bool AllowPendingControl => phase == Phase.Reconnecting && Net.IsServer;

        internal static void HandlePendingServerMessage(ulong steam, NetDataReader r)
        {
            try {
                if (!AllowPendingControl || r.GetInt() != Protocol) return;
                var kind = (Message)r.GetByte(); string token = ReadText(r); bool yes = r.GetBool();
                if (kind == Message.Arrived && token == id && Local == target && members.Contains(steam) && yes)
                {
                    if (arrived.Add(steam))
                        Plugin.Logger?.LogInfo($"[LobbyTransfer] arrival {steam} {arrived.Count}/{members.Count - 1}");
                }
            } catch (Exception ex) { Plugin.Logger?.LogWarning("[LobbyTransfer] Rejected pending reply: " + ex.Message); }
        }

        private static void SendArrivalControl()
        {
            if (!Net.TryGetSteamTransport(out var transport)) return;
            var writer = Packet(Message.Arrived); writer.Put(true);
            transport.SendThroughSteamSocket(target, writer.AsReadOnlySpan(), Steamworks.Constants.k_nSteamNetworkingSend_Reliable);
        }

        internal static void Request(ScavPlayer recipient, TransferMode requestedMode, int savedSlot = 0)
        {
            if (!Net.IsRunningSteam || !Net.IsHost || !Net.IsRunning) throw new InvalidOperationException("Only the Steam lobby host can transfer hosting.");
            if (HasRequest || Busy) throw new InvalidOperationException("Wait for or cancel the existing transfer first.");
            if (recipient == null || recipient.IsLocal || recipient.SteamId == 0 || Find(recipient.SteamId) != recipient)
                throw new ArgumentException("Choose a connected player.");
            if (requestedMode == TransferMode.NextLayer)
            {
                if (!Util.IsInWorld() || WorldGeneration.world.generatingWorld || WorldGeneration.world.doPod || WorldGeneration.world.biomeDepth == 10 || SavesystemPatch.PreserveSave || InDebugMap)
                    throw new InvalidOperationException("Transfer from an ordinary expedition layer.");
            }
            else if (!Util.IsInMainMenu()) throw new InvalidOperationException("Lobby transfer requires the main menu.");
            if (requestedMode == TransferMode.LobbyWithSave) {
#if FULLGAME
                if (!SaveSlots.Enabled || savedSlot < 1 || savedSlot > SaveSlotStore.Count || SaveSlots.Store.Read(savedSlot) == null)
                    throw new InvalidOperationException("Choose an existing save slot before transferring the expedition.");
#else
                throw new InvalidOperationException("Save transfer is unavailable in the demo.");
#endif
            }
            mode = requestedMode; continueWhenAccepted = mode == TransferMode.NextLayer;
            sourceSlot = requestedMode == TransferMode.LobbyWithSave ? savedSlot : 0;
            receiveSlot = 0;
            id = Guid.NewGuid().ToString("N"); targetName = recipient.playerName; target = recipient.SteamId;
            originalHost = Local; lobby = KSteam.LobbyId.m_SteamID; queuedWorld = WorldGeneration.world;
            EnterPhase(Phase.Offered, 60);
            Net.Server_SendTo(DeliveryMethod.ReliableOrdered, RequestPacket(Message.Offer), recipient.playerId);
            Say("Waiting for " + targetName + " to accept hosting. Keep your game open until the transfer completes.");
        }

        // Leave-to-single-player handoff: the recipient auto-accepts; the host
        // leaves only after the Complete packet. done(false, reason) on abort.
        internal static void RequestAutoLeave(ScavPlayer recipient, Action<bool, string> done) {
            leaveAfterComplete = true;
            leaveCompletion = done;
            try { Request(recipient, TransferMode.LobbyOnlyAuto); }
            catch (Exception ex) {
                leaveAfterComplete = false;
                leaveCompletion = null;
                if (HasRequest) {
                    try { Reset(false, ex.Message); } catch { }
                }
                done?.Invoke(false, ex.Message);
            }
        }

        internal static bool HasSavedExpedition => File.Exists(Path.Combine(SavesystemPatch.mpsavefolder, "save.sv"))
            && File.Exists(Path.Combine(SavesystemPatch.mpsavefolder, "mp_rules.json"));

        internal static string OfferWarning(TransferMode value) => value == TransferMode.LobbyOnly
            ? T("offer_lobby_only", "You will become the lobby host. Your saved expedition will not be replaced. Everyone will stay in the lobby.")
            : T("offer_replace", "Accepting will replace your active multiplayer expedition with the host's expedition. Your previous multiplayer save will be backed up. Other save slots, including separate QoL slots, are kept.\n\n")
                + T("offer_character", "Your character is restored if it exists in this expedition; otherwise you join with a fresh character.\n\n")
                + (value == TransferMode.NextLayer ? T("offer_resume_next", "After this layer is continued and everyone reconnects, the expedition resumes automatically.") : T("offer_resume_lobby", "Everyone stays in the lobby. Choose Resume Expedition when ready."));

        internal static void AnswerOffer(string token, bool yes)
        {
            AnswerOffer(token, yes, 0);
        }

        internal static void AnswerOffer(string token, bool yes, int savedSlot)
        {
            if (!IsCurrentOffer(token)) throw new InvalidOperationException("This offer is no longer available.");
            if (yes && IncludesSave) {
#if FULLGAME
                if (savedSlot < 1 || savedSlot > SaveSlotStore.Count) throw new InvalidOperationException("Choose a save slot before accepting the transfer.");
#else
                throw new InvalidOperationException("Save transfer is unavailable in the demo.");
#endif
                receiveSlot = savedSlot;
            }
            if (yes) EnterPhase(Phase.Accepted, double.PositiveInfinity);
            Reply(Message.Answer, yes);
            Say(yes ? "Hosting accepted. " + (mode == TransferMode.NextLayer ? "Waiting for the layer to continue." : "Preparing lobby transfer.") : "Hosting declined.");
            if (!yes) Reset();
        }

        internal static void Cancel() { if (!CanCancel) throw new InvalidOperationException("Transfer can no longer be cancelled."); Abort("Cancelled by host."); }

        private static void ClientMessage(NetDataReader r)
        {
            try
            {
                if (r.AvailableBytes > 100000) return;
                if (r.GetInt() != Protocol) return;
                var kind = (Message)r.GetByte(); string token = ReadText(r);
                if (!Guid.TryParseExact(token, "N", out _)) return;
                if (kind == Message.Offer || kind == Message.Prepare)
                {
                    ulong l = r.GetULong(), host = r.GetULong(), t = r.GetULong(); string n = ReadText(r);
                    var requestedMode = (TransferMode)r.GetByte();
                    if (requestedMode > TransferMode.LobbyOnlyAuto) throw new InvalidDataException("Unknown host transfer mode.");
                    if (!Net.IsClient || l != KSteam.LobbyId.m_SteamID || host != SteamMatchmaking.GetLobbyOwner(new CSteamID(l)).m_SteamID) return;
                    if (id != null && id != token) return;
                    if (kind == Message.Offer && t != Local) return;
                    if (kind == Message.Prepare && t == Local && (id != token || !Accepted)) return;
                    if (kind == Message.Prepare && t == Local && mode != requestedMode) throw new InvalidDataException("Save option changed after acceptance.");
                    mode = requestedMode;
                    if (id == null) phase = Phase.Offered;
                    id = token; lobby = l; originalHost = host; target = t; targetName = n;
                    deadline = Time.realtimeSinceStartupAsDouble + (kind == Message.Offer ? 60 : 120);
                    if (kind == Message.Offer)
                    {
                        if (mode == TransferMode.LobbyOnlyAuto) {
                            // The leaving host does not ask the next teammate to click
                            // Accept; the transfer protocol still runs normally.
                            Say("Auto-accepting host transfer for the leaving host.");
                            AnswerOffer(token, true);
                            return;
                        }
                        Say(OfferWarning(mode));
                        HostTransferUI.ShowOffer(token, Find(host)?.playerName ?? "The host", mode);
                        return;
                    }
                    
                    password = ReadText(r); runSettings = ReadText(r); depth = r.GetInt();
                    int count = r.GetInt(); if (count < 2 || count > 200) throw new InvalidDataException("Invalid member count.");
                    members = new HashSet<ulong>(); for (int i = 0; i < count; i++) members.Add(r.GetULong());
                    if (!members.Contains(Local) || !members.Contains(target) || !members.Contains(originalHost) || members.Count != count) throw new InvalidDataException("Invalid members.");
                    if (t == Local && !r.EndOfData) {
                        stagedAuthority = LobbyAuthorityState.Decode?.Invoke(ReadText(r));
                        if (stagedAuthority == null || LobbyAuthorityState.Apply == null)
                            throw new InvalidDataException("Lobby authority state is unsupported.");
                    }
                    if (phase < Phase.Preparing) phase = Phase.Preparing;
                    Say(mode == TransferMode.NextLayer ? "Returning to the lobby to transfer hosting and resume the expedition." : "Transferring lobby hosting. Please wait."); return;
                }
                if (id != token) return;
                if (kind == Message.Abort && !Switching) { Say("Transfer cancelled; the original host remains in control."); Reset(); return; }
                if (kind == Message.Commit && (phase == Phase.Ready || phase == Phase.CommitApproved))
                { phase = Phase.CommitApproved; Reply(Message.CommitAck); return; }
                if (kind == Message.Complete && phase == Phase.Reconnecting && Net.IsClient &&
                    SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)).m_SteamID == target)
                {
                    CompleteClient(); return;
                }
                if (!Preparing || Local != target) return;
                if (kind == Message.Begin)
                {
                    if (incoming != null || stage != null) throw new InvalidDataException("Duplicate checkpoint header.");
                    expectedBytes = r.GetInt(); expectedHash = ReadText(r);
                    if (expectedBytes < 1 || expectedBytes > TransferArchive.MaxBytes || expectedHash.Length != 64) throw new InvalidDataException("Invalid checkpoint size/hash.");
                    incoming = new byte[expectedBytes]; received = 0;
                }
                else if (kind == Message.Chunk)
                {
                    int offset = r.GetInt(), length = r.GetInt();
                    if (incoming == null || offset != received || length < 1 || length > ChunkSize || length > expectedBytes - received || length > r.AvailableBytes)
                        throw new InvalidDataException("Invalid checkpoint chunk.");
                    byte[] bytes = new byte[length]; r.GetBytes(bytes, length);
                    Buffer.BlockCopy(bytes, 0, incoming, received, bytes.Length); received += bytes.Length;
                    if (received == expectedBytes)
                    {
                        if (TransferArchive.Hash(incoming) != expectedHash) throw new InvalidDataException("Checkpoint hash mismatch.");
                        stage = TransferArchive.Stage(incoming, ActiveSaveRoot, id);
                        if (mode == TransferMode.NextLayer) TransferArchive.ValidateCheckpoint(stage, target, depth, members);
                        else TransferArchive.ValidateSaved(stage, target);
#if FULLGAME
                        if (SaveSlots.Enabled) SaveSlots.Validate(stage);
#endif
                        incoming = null; Say("Checkpoint verified and staged; existing saves untouched.");
                    }
                }
            }
            catch (Exception ex)
            {
                Say("Transfer packet rejected: " + ex.Message);
                if (id != null && !Switching) { try { Reply(Message.Ready, false); } catch { } }
                Abort("Transfer packet could not be processed.");
            }
        }
        private static void ServerMessage(ScavPlayer p, NetDataReader r)
        {
            try
            {
                if (r.GetInt() != Protocol) return;
                var kind = (Message)r.GetByte(); string token = ReadText(r); bool yes = r.GetBool();
                if (token != id || id == null || p == null) return;
                if (kind == Message.Answer && p.SteamId == target && (phase == Phase.Offered || phase == Phase.Accepted))
                {
                    if (!yes) { Abort("Recipient declined."); return; }
                    EnterPhase(Phase.Accepted, double.PositiveInfinity);
                    Say(targetName + " accepted. " + (mode == TransferMode.NextLayer ? "Transfer will run when the layer continues." : "Preparing the lobby transfer."));
                    if (mode != TransferMode.NextLayer)
                    {
                        if (!Util.IsInMainMenu()) { Abort("The host left the lobby before acceptance."); return; }
                        EnterPhase(Phase.Preparing, 120);
                        instance.StartCoroutine(Safe(Prepare()));
                    }
                }
                else if (kind == Message.Ready && Preparing && members.Contains(p.SteamId))
                {
                    if (!yes) { Abort("A peer could not prepare."); return; }
                    if (p.SteamId == target && authorityPayload != null && (r.EndOfData || !r.GetBool())) {
                        Abort("The next host did not acknowledge the lobby authority state."); return;
                    }
                    ready.Add(p.SteamId);
                }
                else if (kind == Message.CommitAck && phase == Phase.CommitApproved && members.Contains(p.SteamId) && yes) commitAcks.Add(p.SteamId);
                else if (kind == Message.Arrived && Switching && Local == target && members.Contains(p.SteamId) && yes)
                {
                    if (arrived.Add(p.SteamId))
                        Plugin.Logger?.LogInfo($"[LobbyTransfer] arrival {p.SteamId} {arrived.Count}/{members.Count - 1}");
                }
            }
            catch (Exception ex) { Plugin.Logger?.LogWarning("[LobbyTransfer] Rejected reply: " + ex.Message); }
        }

        private void Update()
        {
            if (returnLobby != 0 && (!Net.IsRunningSteam || !Net.IsHost || KSteam.LobbyId.m_SteamID != returnLobby))
                ClearReturners();
            if (phase == Phase.Resuming)
            {
                if (!AwaitingTransferredLoad) { phase = Phase.Idle; return; }
                if (Util.IsInMainMenu() && PreRunScript.instance != null
#if FULLGAME
                    && CharacterLobby.HostChosen && !CharacterReadyGate.Blocked && CharacterLobby.MissingReadyCount == 0
#endif
                )
                {
                    // Use the normal saved-run path only after all lobby arrivals.
                    // Release the start gate before invoking the game's load hooks.
                    phase = Phase.Idle;
                    try { PreRunScript.instance.LoadRun(); }
                    catch (Exception ex) { Say("Automatic resume failed: " + ex.Message + ". Your transferred save is preserved. Select Resume Expedition."); }
                }
                else if (Time.realtimeSinceStartupAsDouble > autoResumeDeadline)
                { phase = Phase.Idle; Say("The expedition is ready. Select Resume Expedition to continue."); }
                return;
            }
            if (pendingTransferredLoad && (!Net.IsRunning || !Net.IsHost || KSteam.LobbyId.m_SteamID != pendingLoadLobby)) pendingTransferredLoad = false;
            if (id == null) return;
            if (!Switching && (!Net.IsRunningSteam || KSteam.LobbyId.m_SteamID != lobby)) { Reset(); return; }
            if (Switching && (!KSteam.IS_IN_LOBBY || KSteam.LobbyId.m_SteamID != lobby || (phase == Phase.Reconnecting && !Net.IsRunning)))
            { Abort("The lobby disconnected during handoff."); return; }
            var room = new CSteamID(lobby);
            ulong owner = SteamMatchmaking.GetLobbyOwner(room).m_SteamID;
            if (phase == Phase.RollingBack && owner == originalHost) rollbackAwaitingOwner = false;
            if ((phase == Phase.CommitApproved || phase == Phase.Switching || phase == Phase.Reconnecting) &&
                owner == originalHost && SteamMatchmaking.GetLobbyData(room, RollbackLobbyKey) == id)
            { BeginRollback(); return; }
            bool expectedOwner = phase switch {
                Phase.Switching or Phase.Reconnecting => owner == target,
                Phase.RollingBack => owner == originalHost || (rollbackAwaitingOwner && owner == target),
                Phase.CommitApproved or Phase.Preparing or Phase.Ready => owner == originalHost || owner == target,
                _ => owner == originalHost
            };
            if (!expectedOwner)
            {
                if (!Switching) phase = Phase.Switching;
                Abort("Steam lobby ownership changed unexpectedly during host transfer.");
                return;
            }
            if (phase == Phase.Reconnecting && Net.IsClient && Net.IsConnected &&
                SteamMatchmaking.GetLobbyData(room, CompleteLobbyKey) == id)
            { CompleteClient(); return; }
            if (Time.realtimeSinceStartupAsDouble > deadline) { Abort(Switching ? "Reconnect timed out. Save/backups preserved; do not assume completion." : "Preparation timed out; no transfer confirmed."); return; }
            if (!Switching && Local == originalHost && (!Net.IsHost || Find(target) == null)) { Abort("Host or target disconnected."); return; }
            if (!Busy && Local == originalHost && queuedWorld != WorldGeneration.world) { Abort("Run changed before transfer."); return; }
            if (phase == Phase.Accepted && continueWhenAccepted && Local == originalHost && Util.IsInWorld()
                && !WorldGeneration.world.generatingWorld && ServerMain.CheckIfEnoughPeopleAreAtLayerFinish())
            {
                continueWhenAccepted = false;
                // This is the transfer's own continue, not the user pressing the
                // native Continue button while the handoff is still running.
                continuingForTransfer = true;
                try { WorldGeneration.world.ContinueRun(); }
                finally { continuingForTransfer = false; }
                return;
            }
            if (Preparing)
            {
                if (owner == target)
                {
                    if (phase != Phase.CommitApproved)
                    { phase = Phase.Switching; Abort("Steam ownership changed before preparation was acknowledged."); return; }
                    BeginSwitch(); return;
                }
                if (Local != originalHost && phase == Phase.Preparing && Util.IsInMainMenu() && (Local != target || !IncludesSave || stage != null)) { Reply(Message.Ready); phase = Phase.Ready; }
                if (Local == originalHost && Util.IsInMainMenu())
                {
                    var peers = members.Where(s => s != originalHost && Find(s) != null).ToArray();
                    if (CurrentMembers().Except(members).Any()) { Abort("Someone joined during preparation. Retry with the current lobby."); return; }
                    if (!peers.Contains(target) || !peers.All(ready.Contains)) return;
                    // Every peer must know that the old connection is expected to
                    // close before we touch Steam ownership. Steam's lobby-owner
                    // callback can arrive later than a P2P socket-close callback.
                    if (phase != Phase.CommitApproved) { SendAll(Packet(Message.Commit)); phase = Phase.CommitApproved; return; }
                    if (!peers.All(commitAcks.Contains) || ownershipRequested) return;
                    if (!SteamMatchmaking.SetLobbyOwner(new CSteamID(lobby), new CSteamID(target))) { Abort("Steam declined ownership change."); return; }
                    ownershipRequested = true;
                    if (SteamMatchmaking.GetLobbyOwner(room).m_SteamID == target) BeginSwitch();
                }
            }
            else if (phase == Phase.Reconnecting && Net.IsConnected && Util.IsInMainMenu() && KSteam.CURRENT_LOBBY.ownerID.m_SteamID == target)
            {
                if (Local != target && Time.realtimeSinceStartupAsDouble >= nextArrival) { SendArrivalControl(); nextArrival = Time.realtimeSinceStartupAsDouble + 2; }
                if (Local == target && ScavPlayer.LocalPlayer != null &&
                    (members.All(s => s == target || arrived.Contains(s) && Find(s) != null) ||
                     Time.realtimeSinceStartupAsDouble >= reconnectDeadline))
                {
                    try { CompleteHost(); }
                    catch (Exception ex) { Abort("Could not complete handoff: " + ex.Message); }
                }
            }
        }

        private static void BeginSwitch()
        {
            if (Switching) return;
            switchRules = Multiplayer.rules;
            EnterPhase(Phase.Switching, 90);
            instance.StartCoroutine(Safe(Switch()));
        }

        private static void CompleteClient()
        {
            bool leaving = mode == TransferMode.LobbyOnlyAuto && Local == originalHost;
            string message = string.Format(T("complete_client", "Host transfer complete. {0} is now hosting. "), targetName)
                + (mode == TransferMode.NextLayer ? T("complete_resuming", "The expedition is ready to resume. ") : "")
                + (Local == originalHost ? T("complete_quit", "You can safely quit.") : T("complete_former_quit", "The former host can safely quit."));
            Reset(true);
            if (leaving) return;
            Say(message);
            HostTransferUI.NotifyCompleteAfterCharacter(message);
        }

        private static void CompleteHost()
        {
            var room = new CSteamID(lobby);
            if (SteamMatchmaking.GetLobbyOwner(room).m_SteamID != Local)
                throw new IOException("The new host no longer owns the lobby.");
#if FULLGAME
            if (IncludesSave && SaveSlots.Enabled)
                rollbackSave = SaveSlots.ImportTransferredSlot(receiveSlot, stage, targetName);
#endif
            if (!SteamMatchmaking.SetLobbyData(room, CompleteLobbyKey, id))
                throw new IOException("Could not publish handoff completion.");
            rollbackSave = rollbackAuthority = null;
            pendingTransferredLoad = IncludesSave;
            pendingLoadLobby = lobby;
            pendingLoadSlot = receiveSlot;
            int missing = members.Count(s => s != target && (!arrived.Contains(s) || Find(s) == null));
            bool resume = mode == TransferMode.NextLayer;
            try { SendAllControl(Packet(Message.Complete)); }
            catch (Exception ex) { Plugin.Logger?.LogWarning("[LobbyTransfer] Completion is available through lobby metadata: " + ex.Message); }
            string message = IncludesSave
                ? T("complete_host_save", "Host transfer complete. You are hosting the transferred expedition. Select Resume Expedition when ready.")
                : T("complete_host_lobby", "Host transfer complete. You are hosting this lobby. Your saved expedition was kept.");
            if (missing > 0) message += " " + string.Format(T("late_returners", "{0} player(s) can reconnect later."), missing);
            Reset(true);
            if (resume) { phase = Phase.Resuming; autoResumeDeadline = Time.realtimeSinceStartupAsDouble + 30; }
            Say(message);
            HostTransferUI.NotifyCompleteAfterCharacter(message);
        }

        private static void ClearReturners()
        {
            returnLobby = returnHost = 0;
            returners.Clear();
        }

        // Acknowledged commit permits waiting for delayed Steam ownership data.
        // Role switching itself still requires Steam to report the expected owner.
        internal static bool HandlePlannedDisconnect(ulong peer)
        {
            if (id == null || Local == originalHost || peer != originalHost || (phase != Phase.CommitApproved && phase != Phase.Switching) ||
                !Util.IsInMainMenu() || KSteam.LobbyId.m_SteamID != lobby) return false;
            oldConnectionClosed = true;
            if (SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)).m_SteamID == target) BeginSwitch();
            return true;
        }

        private static IEnumerator Safe(IEnumerator work)
        {
            try
            {
                while (true)
                {
                    object next;
                    try { if (!work.MoveNext()) yield break; next = work.Current; }
                    catch (Exception ex) { Abort("Transfer failed: " + ex.Message + ". Recovery files were preserved."); yield break; }
                    yield return next;
                }
            }
            finally { (work as IDisposable)?.Dispose(); }
        }
        private static IEnumerator Prepare()
        {
            string transfer = id;
            members = CurrentMembers();
            if (members.Contains(0) || members.Count < 2 || members.Count > 200) throw new InvalidOperationException("Unsupported lobby members.");
            string root = ActiveSaveRoot;
            string archiveRoot = root;
#if FULLGAME
            if (mode == TransferMode.LobbyWithSave && sourceSlot != 0) archiveRoot = SaveSlots.Store.Data(sourceSlot);
#endif
            byte[] archive = mode == TransferMode.NextLayer ? CaptureCheckpoint(root)
                : mode == TransferMode.LobbyWithSave ? TransferArchive.BuildSaved(archiveRoot, target) : null;
            if (archive != null)
            {
                string recovery = TransferArchive.RecoveryFolder(root, id);
                Directory.CreateDirectory(recovery);
                File.WriteAllBytes(Path.Combine(recovery, "checkpoint.zip"), archive);
            }
            password = Multiplayer.INPUT_PASSWORD ?? "";
            originalRunSettings = WorldMP.CompileRunSettings();
            runSettings = mode == TransferMode.LobbyWithSave ? TransferArchive.SavedRunSettings(archiveRoot) ?? originalRunSettings : originalRunSettings;
            var w = RequestPacket(Message.Prepare);
            w.Put(password); w.Put(runSettings); w.Put(depth); w.Put(members.Count); foreach (ulong s in members) w.Put(s);
            LobbyAuthorityState.IsFrozen = true;
            authorityPayload = LobbyAuthorityState.Capture?.Invoke(lobby);
            if (authorityPayload == null) {
                SendAll(w);
            } else {
                ScavPlayer successor = Find(target) ?? throw new InvalidOperationException("The next host disconnected.");
                Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, w,
                    ServerMain.AllClientIdsExceptHost.Where(peer => peer != successor.playerId));
                w.Put(authorityPayload);
                Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, w, successor.playerId);
            }
            // Together's own return-to-menu announcement keeps everyone in the lobby.
            if (mode == TransferMode.NextLayer)
            {
                Multiplayer.showMultiplayerMenu = true; PlayerCamera.main.ToMainMenu();
                Say("Expedition saved. Returning to the lobby before switching host.");
            }
            yield return null;
            if (id != transfer || archive == null) yield break;
            var begin = Packet(Message.Begin); begin.Put(archive.Length); begin.Put(TransferArchive.Hash(archive));
            TransferTransport.SendCheckpoint(target, begin.AsReadOnlySpan());
            for (int offset = 0; offset < archive.Length; offset += ChunkSize)
            {
                while (id == transfer && !TransferTransport.CanSendCheckpoint(target)) yield return null;
                if (id != transfer) yield break;
                byte[] part = new byte[Math.Min(ChunkSize, archive.Length - offset)]; Buffer.BlockCopy(archive, offset, part, 0, part.Length);
                var chunk = Packet(Message.Chunk); chunk.Put(offset); chunk.Put(part.Length); chunk.Put(part);
                TransferTransport.SendCheckpoint(target, chunk.AsReadOnlySpan());
                if ((offset / ChunkSize) % 4 == 3) yield return null;
            }
        }
        private static byte[] CaptureCheckpoint(string root)
        {
            if (Directory.Exists(root)) TransferArchive.CopyTree(root, Path.Combine(TransferArchive.RecoveryFolder(root, id), "source-before-checkpoint"));
            // Cache custom species before vanilla SaveGame replaces each player's
            // file. Their saved character must survive becoming host or reconnecting.
            var species = new Dictionary<ulong, (string name, int slot)>();
            foreach (ulong s in members)
                if (PlayerCheckpoint.TryReadSpecies("STEAM_" + s, out string name, out int slot)) species[s] = (name, slot);
            var stamps = members.Select(s => Path.Combine(root, "STEAM_" + s, "save.sv"))
                .ToDictionary(path => path, path => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue);
            bool previousCapture = SaveSystem_SaveGame_MultiplayerPatch.CapturingCheckpoint;
            SaveSystem_SaveGame_MultiplayerPatch.CapturingCheckpoint = true;
            try { using (TransferTransport.SelectQoLSave()) SaveSystem.SaveGame(); }
            finally { SaveSystem_SaveGame_MultiplayerPatch.CapturingCheckpoint = previousCapture; }
            foreach (var stamp in stamps)
                if (!File.Exists(stamp.Key) || File.GetLastWriteTimeUtc(stamp.Key) == stamp.Value)
                    throw new IOException("A fresh player save was not written: " + stamp.Key);
            foreach (var entry in species) PlayerCheckpoint.RememberSpecies("STEAM_" + entry.Key, entry.Value.name, entry.Value.slot);
            TransferArchive.NormalizeSource(root, originalHost, depth, members, id);
            sourceCheckpointReady = true;
            return TransferArchive.Build(root, target, depth, members);
        }
        private static IEnumerator Switch()
        {
            string transfer = id;
            bool host = Local == target;
            if (!Util.IsInMainMenu()) throw new InvalidOperationException("Refusing transport switch outside lobby.");
            yield return null;
            if (id != transfer || phase != Phase.Switching) yield break;
            TransferTransport.Detach();
            detached = true;
            if (!host)
            {
                // The new owner publishes this token only after opening its listener.
                // Waiting on readiness avoids racing a guessed reconnect delay.
                while (id == transfer && phase == Phase.Switching && SteamMatchmaking.GetLobbyData(new CSteamID(lobby), ReadyLobbyKey) != transfer)
                    yield return null;
                if (id != transfer || phase != Phase.Switching) yield break;
            }
            if (host && IncludesSave
#if FULLGAME
                && !SaveSlots.Enabled
#endif
            ) {
                string root = ActiveSaveRoot;
                TransferArchive.Install(stage, root, transfer);
                rollbackSave = () => TransferArchive.RevertInstall(root, transfer);
            }
            if (host && stagedAuthority != null)
            {
                LobbyAuthorityState.IsFrozen = true;
                rollbackAuthority = LobbyAuthorityState.Apply?.Invoke(lobby, stagedAuthority);
            }
            if (host) Multiplayer.rules = switchRules;
            TransferTransport.Start(host, lobby, target, password, runSettings, IncludesSave);
            phase = Phase.Reconnecting;
            if (host)
            {
                trustTransport = Net.Transport;
                holdLobbyAutoStart = true;
                heldLobby = lobby;
                var room = new CSteamID(lobby);
                returners.Clear();
                returners.UnionWith(members);
                returnLobby = lobby;
                returnHost = target;
                var list = members.OrderBy(s => s).Select(s => FormattableString.Invariant($"{s}"));
                if (!SteamMatchmaking.SetLobbyData(room, ReturnersLobbyKey,
                    FormattableString.Invariant($"{transfer}:{target}:") + string.Join(",", list)))
                    throw new IOException("Could not publish returning-player access.");
                if (!SteamMatchmaking.SetLobbyData(room, ReadyLobbyKey, transfer))
                    throw new IOException("Could not announce the new host listener.");
                reconnectDeadline = Time.realtimeSinceStartupAsDouble + ReconnectGrace;
            }
            Say(host ? "New host listening; waiting for lobby reconnections." : "Reconnecting to the new host's lobby.");
        }
        private static void Abort(string reason)
        {
            if (id == null) return;
            Say(reason);
            if (Switching && phase != Phase.RollingBack && Local == target && KSteam.IS_IN_LOBBY &&
                SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)).m_SteamID == target)
            {
                RestoreReceivingState();
                var room = new CSteamID(lobby);
                SteamMatchmaking.DeleteLobbyData(room, ReadyLobbyKey);
                SteamMatchmaking.DeleteLobbyData(room, ReturnersLobbyKey);
                if (SteamMatchmaking.GetLobbyData(room, CompleteLobbyKey) == id)
                    SteamMatchmaking.DeleteLobbyData(room, CompleteLobbyKey);
                if (SteamMatchmaking.SetLobbyData(room, RollbackLobbyKey, id) &&
                    SteamMatchmaking.SetLobbyOwner(room, new CSteamID(originalHost)))
                { rollbackAwaitingOwner = true; BeginRollback(); return; }
            }
            if (Net.IsHost && !Switching) { try { SendAll(Packet(Message.Abort)); } catch { } }
            if (Switching || oldConnectionClosed)
            {
                RestoreReceivingState();
                Say("Handoff incomplete. Rehost from the preserved save; no completion was confirmed.");
                // Detach may have already removed Net.Transport while retaining
                // Steam membership, so explicitly leave through the Steam lifecycle.
                KSteam.LeaveLobbyAndResetNet(true);
            }
            OfferSourceResume();
            Reset(false, reason);
        }

        private static void RestoreReceivingState()
        {
            try { rollbackSave?.Invoke(); }
            catch (Exception ex) { Say("Save rollback requires recovery from the preserved files: " + ex.Message); }
            try { rollbackAuthority?.Invoke(); }
            catch (Exception ex) { Say("Could not restore previous lobby moderation: " + ex.Message); }
            rollbackSave = rollbackAuthority = null;
            if (Local == target) {
                ClearReturners();
                pendingTransferredLoad = false;
                holdLobbyAutoStart = false;
            }
        }

        private static void BeginRollback()
        {
            EnterPhase(Phase.RollingBack, 30);
            instance.StartCoroutine(Safe(Rollback()));
        }

        private static IEnumerator Rollback()
        {
            string transfer = id;
            var room = new CSteamID(lobby);
            while (id == transfer && rollbackAwaitingOwner &&
                SteamMatchmaking.GetLobbyOwner(room).m_SteamID != originalHost) yield return null;
            if (id != transfer) yield break;
            bool host = Local == originalHost;
            if (Net.TryGetSteamTransport(out _) && (detached || !host)) TransferTransport.Detach();
            if (host) {
                if (detached) {
                    Multiplayer.rules = switchRules;
                    TransferTransport.Start(true, lobby, originalHost, password, originalRunSettings, false);
                    trustTransport = Net.Transport;
                }
                holdLobbyAutoStart = true;
                heldLobby = lobby;
                OfferSourceResume();
                if (!SteamMatchmaking.SetLobbyData(room, ReadyLobbyKey, transfer + ":rollback"))
                    throw new IOException("Could not announce the restored host.");
            } else {
                while (id == transfer && SteamMatchmaking.GetLobbyData(room, ReadyLobbyKey) != transfer + ":rollback")
                    yield return null;
                if (id != transfer) yield break;
                TransferTransport.Start(false, lobby, originalHost, password, runSettings, false);
                while (id == transfer && !Net.IsConnected) yield return null;
                if (id != transfer) yield break;
            }
            string notice = T("rollback", "Host transfer rolled back. The original host is in control; recovery saves are preserved.");
            Say(notice);
            HostTransferUI.NotifyCompleteAfterCharacter(notice);
            Reset(false, notice);
        }

        private static void OfferSourceResume()
        {
            if (!sourceCheckpointReady || Local != originalHost || !Net.IsHost || !Util.IsInMainMenu())
                return;
            pendingTransferredLoad = true;
            pendingLoadLobby = lobby;
            pendingLoadSlot = 0;
        }
        private static void Reset(bool success = false, string reason = null)
        {
            var done = leaveCompletion;
            bool notify = leaveAfterComplete && done != null;
            leaveAfterComplete = false;
            leaveCompletion = null;
            id = targetName = stage = password = runSettings = originalRunSettings = null; incoming = null;
            authorityPayload = null; stagedAuthority = null; LobbyAuthorityState.IsFrozen = false;
            sourceSlot = receiveSlot = 0;
            lobby = originalHost = target = 0; phase = Phase.Idle; boundaryArmed = false;
            queuedWorld = null; ready.Clear(); arrived.Clear(); members.Clear();
            nextArrival = 0;
            reconnectDeadline = 0;
            detached = false;
            sourceCheckpointReady = false;
            rollbackSave = rollbackAuthority = null;
            oldConnectionClosed = ownershipRequested = rollbackAwaitingOwner = false;
            commitAcks.Clear();
            reconnectAttemptScheduled = false;
            continueWhenAccepted = false;
            // pendingTransferredLoad survives success until the user's Load Run.
            if (notify) {
                try { done(success, reason); }
                catch (Exception ex) { Plugin.Logger?.LogWarning("[LobbyTransfer] leave callback failed: " + ex.Message); }
            }
        }
        private static void OnWorldFinished() {
#if FULLGAME
            if (SaveSlots.Enabled) return;
#endif
            if (AwaitingTransferredLoad && Util.IsInWorld()) pendingTransferredLoad = false;
        }
        private void OnDestroy() {
            if (instance != this) return;
            leaveAfterComplete = false;
            leaveCompletion = null;
            WorldMP.OnWorldgenFinish -= OnWorldFinished;
            RestoreReceivingState();
            ClearReturners();
            trustTransport = null;
            Reset();
            instance = null;
        }

        internal static bool AllowRun(bool load) {
            // Stale transfer state must never block a single-player run.
            if (!Net.IsRunning) return true;
            // Native Continue/Save&Exit must not race an active handoff. The
            // transfer performs its own ContinueRun through the flag above.
            if (Busy || (HasRequest && Net.IsHost && !Switching && !continuingForTransfer)) { Say("Wait for host transfer to finish."); return false; }
            holdLobbyAutoStart = false;
            if (!load) pendingTransferredLoad = false;
            return true;
        }

        // The menu can query HasSave before LoadRun is clicked. An unrelated QoL
        // slot must not hide the checkpoint; both operations need the same scope.
        [HarmonyPatch]
        private static class TransferredSaveSlot
        {
            [HarmonyTargetMethods]
            private static System.Reflection.MethodBase[] TargetMethods() => new[] {
                typeof(SaveSystem).GetMethod(nameof(SaveSystem.TryLoadGame)),
                typeof(SaveSystem).GetMethod(nameof(SaveSystem.HasSave))
            };
            [HarmonyPrefix, HarmonyPriority(Priority.First)]
            private static void Prefix(out IDisposable __state) { __state = AwaitingTransferredLoad ? TransferTransport.SelectQoLSave() : null; }
            [HarmonyFinalizer] private static Exception Finalizer(Exception __exception, IDisposable __state) { __state?.Dispose(); return __exception; }
        }

        internal static void ArmBoundary(WorldGeneration world, bool twice) {
            if (id == null || Local != originalHost || Busy) return;
            if (!Accepted || world == null || world.biomeDepth == 10 || SavesystemPatch.PreserveSave) {
                Abort("Transfer requires an accepted layer transition. Continuing normally."); return;
            }
            Say("Accepted layer transition for host transfer. depth=" + world.biomeDepth + " skip=" + (twice ? 2 : 1) + " drillPod=" + world.doPod);
            boundaryArmed = true;
        }
        [HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Clear))]
        private static class AtClear
        {
            [HarmonyPostfix] private static void Postfix(WorldGeneration __instance, ref IEnumerator __result)
            {
                if (!boundaryArmed || __instance != queuedWorld || !Net.IsHost) return;
                boundaryArmed = false; depth = __instance.biomeDepth;
                EnterPhase(Phase.Preparing, 120);
                __result = Hold(__result);
            }
            private static IEnumerator Hold(IEnumerator original)
            {
                string transfer = id;
                instance.StartCoroutine(Safe(Prepare()));
                while (id == transfer && (Preparing || Switching)) yield return null;
                // Failure before returning to menu falls back to the normal transition.
                if (Util.IsInWorld()) while (original.MoveNext()) yield return original.Current;
                (original as IDisposable)?.Dispose();
            }
        }
    }
}


#if FULLGAME
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

// This framing is local to the paired processes. Data frames contain the
// same intro and game packets that the other transports already use.
internal static class OwnerPipe {
    const int MaxFrame = 1024 * 1024;
    const int MaxBytesPerFrame = 256 * 1024;
    const int MaxFramesPerFrame = 64;
    const double HandshakeSeconds = 5;
    enum Kind : byte { Challenge = 1, ClientProof, ServerProof, Intro, Accepted, Rejected, Data }

    internal static byte[] RandomBytes() {
        var value = new byte[32];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(value);
        return value;
    }

    internal static byte[] Sign(byte[] key, byte purpose, ReadOnlySpan<byte> bytes) {
        using var hmac = new HMACSHA256(key);
        var input = new byte[bytes.Length + 1];
        input[0] = purpose;
        bytes.CopyTo(input.AsSpan(1));
        return hmac.ComputeHash(input);
    }

    static bool Signed(byte[] key, Kind kind, byte[] challenge, ReadOnlySpan<byte> proof) =>
        CryptographicOperations.FixedTimeEquals(Sign(key, (byte)kind, challenge), proof);

    static bool Reliable(DeliveryMethod method) =>
        method == DeliveryMethod.ReliableOrdered || method == DeliveryMethod.ReliableSequenced ||
        method == DeliveryMethod.ReliableUnordered;

    sealed class Channel : IDisposable {
        readonly TcpClient tcp;
        readonly Socket socket;
        readonly byte[] header = new byte[4];
        readonly Queue<(byte[] bytes, double deadline)> outgoing = new();
        int inCount, outCount, queuedBytes;
        byte[] incoming;
        internal bool Closed { get; private set; }

        internal Channel(TcpClient tcp) {
            this.tcp = tcp;
            socket = tcp.Client;
            socket.NoDelay = true;
            socket.Blocking = false;
        }

        internal void Send(Kind kind, ReadOnlySpan<byte> payload, bool reliable = true) {
            if (Closed) return;
            if (!reliable && (queuedBytes >= 128 * 1024 || outgoing.Count >= 64)) return;
            if (payload.Length >= MaxFrame || outgoing.Count >= 256 || payload.Length + 5 > 4 * 1024 * 1024 - queuedBytes) {
                if (reliable) throw new IOException("Owner pipe send queue limit exceeded.");
                return;
            }
            byte[] frame = new byte[payload.Length + 5];
            BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length + 1);
            frame[4] = (byte)kind;
            payload.CopyTo(frame.AsSpan(5));
            outgoing.Enqueue((frame, Time.realtimeSinceStartupAsDouble + 10));
            queuedBytes += frame.Length;
        }

        internal void Flush() {
            int budget = MaxBytesPerFrame;
            int frames = MaxFramesPerFrame;
            while (!Closed && budget > 0 && frames > 0 && outgoing.Count != 0) {
                var frame = outgoing.Peek();
                if (Time.realtimeSinceStartupAsDouble >= frame.deadline)
                    throw new IOException("Owner pipe send timed out.");
                int count = socket.Send(frame.bytes, outCount, Math.Min(budget, frame.bytes.Length - outCount),
                    SocketFlags.None, out SocketError error);
                if (error == SocketError.WouldBlock) break;
                if (error != SocketError.Success || count == 0) throw new IOException($"Owner pipe send failed ({error}).");
                budget -= count;
                outCount += count;
                if (outCount != frame.bytes.Length) continue;
                outgoing.Dequeue();
                queuedBytes -= frame.bytes.Length;
                outCount = 0;
                frames--;
            }
        }

        internal void Poll(Action<byte[]> dispatch) {
            int budget = MaxBytesPerFrame;
            int frames = MaxFramesPerFrame;
            while (!Closed && budget > 0 && frames > 0) {
                var buffer = incoming ?? header;
                int count = socket.Receive(buffer, inCount, Math.Min(budget, buffer.Length - inCount),
                    SocketFlags.None, out SocketError error);
                if (error == SocketError.WouldBlock) return;
                if (error != SocketError.Success || count == 0) throw new IOException("Owner pipe disconnected.");
                budget -= count;
                inCount += count;
                if (inCount != buffer.Length) continue;

                inCount = 0;
                if (incoming == null) {
                    int length = BinaryPrimitives.ReadInt32LittleEndian(header);
                    if (length < 1 || length > MaxFrame) throw new IOException("Invalid owner pipe frame size.");
                    incoming = new byte[length];
                    continue;
                }
                incoming = null;
                frames--;
                dispatch(buffer);
            }
        }

        public void Dispose() {
            if (Closed) return;
            Closed = true;
            tcp.Dispose();
            outgoing.Clear();
            incoming = null;
        }
    }

    internal sealed class Host : IDisposable {
        readonly TcpListener listener;
        readonly byte[] key;
        readonly ulong steamId;
        Channel channel;
        byte[] challenge;
        Kind expected;
        double deadline;
        knetid? playerId;
        BasePlayer player;
        string failure;

        internal Host(byte[] key, ulong steamId) {
            this.key = key;
            this.steamId = steamId;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Server.ExclusiveAddressUse = true;
            try { listener.Start(1); }
            catch { listener.Stop(); throw; }
        }
        internal int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
        internal bool HasPeer => channel != null;
        internal bool IsBound(knetid id) => playerId.HasValue && playerId.Value == id;

        internal void Tick() {
            if (failure != null) { Drop(failure); return; }
            try {
                if (channel == null && listener.Pending()) {
                    channel = new Channel(listener.AcceptTcpClient());
                    challenge = RandomBytes();
                    expected = Kind.ClientProof;
                    deadline = Time.realtimeSinceStartupAsDouble + HandshakeSeconds;
                    channel.Send(Kind.Challenge, challenge);
                }
                if (channel == null) return;
                if (expected != Kind.Data && Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new IOException("Owner pipe handshake timed out.");
                channel.Poll(Receive);
                channel?.Flush();
                if (failure != null) Drop(failure);
            } catch (Exception ex) { Drop(ex.Message); }
        }

        void Receive(byte[] frame) {
            if (failure != null) return;
            var kind = (Kind)frame[0];
            if (kind != expected) throw new IOException("Unexpected owner pipe frame.");
            var payload = frame.AsSpan(1);
            switch (kind) {
                case Kind.ClientProof:
                    if (!Signed(key, kind, challenge, payload)) throw new IOException("Owner pipe parent authentication failed.");
                    channel.Send(Kind.ServerProof, Sign(key, (byte)Kind.ServerProof, challenge));
                    expected = Kind.Intro;
                    break;
                case Kind.Intro:
                    if (TryAcceptOwner(payload.ToArray())) {
                        expected = Kind.Data;
                        channel.Send(Kind.Accepted, ReadOnlySpan<byte>.Empty);
                    } else if (failure == null) Reject("Owner character admission could not start.");
                    break;
                case Kind.Data:
                    if (payload.Length != 0 && playerId.HasValue)
                        Net.InvokeServerMessage(playerId.Value, new NetDataReader(payload.ToArray()));
                    break;
            }
        }

        bool TryAcceptOwner(byte[] data) {
            if (!DedicatedServer.Ready || DedicatedServer.Stopping || steamId == 0 ||
                steamId != KSteam.GetLocalUserSteamID().m_SteamID) {
                Reject("The dedicated lobby or its owner identity is unavailable.");
                return false;
            }
            if (!Net.ValidateNewClientHandshake(new NetDataReader(data), true, false, out var intro, out string reason, steamId)) {
                Reject(reason);
                return false;
            }
            if (GlobalBanList.TryGetRejection(steamId, out reason) || BanList.IsBanned(steamId)) {
                Reject(reason ?? "Banned.");
                return false;
            }
            return PendingCharacterAdmission.Begin(this, intro, steamId, intro.userName,
                () => channel != null && !channel.Closed && failure == null && DedicatedServer.Ready,
                id => playerId = id,
                entity => { player = entity; playerId = entity.OwnerId; },
                () => { if (player == null) playerId = null; },
                Reject);
        }

        internal void Reject(string reason) {
            if (failure != null) return;
            failure = reason;
            try { channel?.Send(Kind.Rejected, Encoding.UTF8.GetBytes(reason)); channel?.Flush(); }
            catch (Exception) { /* the close still reaches the peer */ }
        }

        internal bool Route(knetid id, ReadOnlySpan<byte> data, bool reliable) {
            if (!IsBound(id)) return false;
            if (failure != null) return true;
            try { channel?.Send(Kind.Data, data, reliable); }
            catch (Exception ex) { failure = ex.Message; }
            return true;
        }

        void Drop(string reason) {
            channel?.Dispose();
            channel = null;
            PendingCharacterAdmission.Disconnect(this);
            var entity = player;
            player = null;
            playerId = null;
            failure = null;
            challenge = null;
            if (entity != null && Net.IsRunning) Net.RemoveServerPlayer(entity.serverNetPlayer);
            Plugin.Logger.LogInfo($"Owner pipe closed: {reason}");
        }

        public void Dispose() {
            listener.Stop();
            Drop("dedicated listener closed");
        }
    }

    internal sealed class Client : NetTransportBase {
        readonly TcpClient tcp = new(AddressFamily.InterNetwork);
        readonly byte[] key;
        readonly Task connecting;
        readonly double deadline;
        Channel channel;
        byte[] challenge;
        Kind expected = Kind.Challenge;
        string failure;
        bool closed;

        internal Client(int port, byte[] key) {
            this.key = key;
            deadline = Time.realtimeSinceStartupAsDouble + HandshakeSeconds;
            try { connecting = tcp.ConnectAsync(IPAddress.Loopback, port); }
            catch { tcp.Dispose(); throw; }
        }

        internal bool Accepted => !closed && expected == Kind.Data;
        public bool IsConnecting() => !Accepted;

        public void Update() {
            if (closed) return;
            try {
                if (failure != null) throw new IOException(failure);
                if (!Accepted && Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new IOException("Owner pipe handshake timed out.");
                if (channel == null) {
                    if (!connecting.IsCompleted) return;
                    connecting.GetAwaiter().GetResult();
                    channel = new Channel(tcp);
                }
                channel.Poll(Receive);
                channel?.Flush();
            } catch (Exception ex) {
                if (closed) return;
                Multiplayer.ShutdownNetwork();
                Multiplayer.DoMultiplayerStatusMessageError($"Owner pipe disconnected: {ex.Message}");
            }
        }

        void Receive(byte[] frame) {
            var kind = (Kind)frame[0];
            var payload = frame.AsSpan(1);
            if (kind == Kind.Rejected && (expected == Kind.Data || expected == Kind.Accepted))
                throw new IOException(Encoding.UTF8.GetString(payload));
            if (kind != expected) throw new IOException("Unexpected frame from the dedicated process.");
            switch (kind) {
                case Kind.Challenge:
                    if (payload.Length != 32) throw new IOException("Invalid owner pipe challenge.");
                    challenge = payload.ToArray();
                    channel.Send(Kind.ClientProof, Sign(key, (byte)Kind.ClientProof, challenge));
                    expected = Kind.ServerProof;
                    break;
                case Kind.ServerProof:
                    if (!Signed(key, kind, challenge, payload)) throw new IOException("Owner pipe child authentication failed.");
                    var intro = Multiplayer.GetClientConnectIntroductionPacket();
                    channel.Send(Kind.Intro, intro.AsReadOnlySpan());
                    expected = Kind.Accepted;
                    break;
                case Kind.Accepted:
                    if (payload.Length != 0) throw new IOException("Invalid owner pipe acceptance.");
                    expected = Kind.Data;
                    Net.OnTransportConnected();
                    break;
                case Kind.Data:
                    if (payload.Length != 0) Net.InvokeClientMessage(Net.SERVER_CLIENTID, new NetDataReader(payload.ToArray()));
                    break;
            }
        }

        public void Client_Send(in DeliveryMethod delivery, in ReadOnlySpan<byte> data) {
            if (!Accepted || failure != null) return;
            try { channel.Send(Kind.Data, data, Reliable(delivery)); }
            catch (Exception ex) { failure = ex.Message; }
        }

        public void Shutdown() {
            closed = true;
            channel?.Dispose();
            tcp.Dispose();
            channel = null;
        }

        public void Kick(knetid id, in string msg) { }
        public void Server_SendTo(in DeliveryMethod delivery, in ReadOnlySpan<byte> data, in knetid id) { }
        public void Server_SendToClients(in DeliveryMethod delivery, in ReadOnlySpan<byte> data, in IReadOnlyList<knetid> ids) { }
    }

    internal static bool IsReliable(DeliveryMethod method) => Reliable(method);
}
#endif

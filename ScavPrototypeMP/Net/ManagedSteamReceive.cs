using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Steamworks;

namespace Together;

// One frame's snapshot can be in flight. All socket identity, dispatch, and
// failure handling belong to the main thread.
internal sealed class ManagedSteamReceive : IDisposable {
    const int MaxPacketBytes = Steamworks.Constants.k_cbMaxSteamNetworkingSocketsMessageSizeSend;
    const int BytesPerPeer = 1024 * 1024;
    internal static readonly bool Requested = Array.IndexOf(Environment.GetCommandLineArgs(), "--mp-net-thread") >= 0;

    internal sealed class Batch {
        internal readonly int Generation;
        internal readonly bool Client;
        internal readonly int Cap;
        internal readonly TransportSteamworks.SteamConnectionData[] Peers;
        internal readonly List<(TransportSteamworks.SteamConnectionData peer, byte[] buffer, int length)> Packets = new();
        internal TransportSteamworks.SteamConnectionData LostPacketPeer;
        internal Exception Failure;

        internal Batch(int generation, bool client, int cap, TransportSteamworks.SteamConnectionData[] peers) {
            Generation = generation;
            Client = client;
            Cap = cap;
            Peers = peers;
        }

        internal void Release() {
            foreach (var packet in Packets) ArrayPool<byte>.Shared.Return(packet.buffer);
            Packets.Clear();
        }
    }

    readonly AutoResetEvent wake = new(false);
    readonly object state = new();
    internal readonly object SocketUse = new();
    readonly Thread worker;
    readonly bool gameServer;
    readonly IntPtr[][] pointers = new IntPtr[BytesPerPeer / MaxPacketBytes + 1][];
    Batch incoming;
    Batch completed;
    bool busy;
    volatile bool stopping;

    internal ManagedSteamReceive(bool gameServer) {
        this.gameServer = gameServer;
        worker = new Thread(Run) { IsBackground = true, Name = "Together Steam receive" };
        try { worker.Start(); }
        catch { wake.Dispose(); throw; }
    }

    internal void Schedule(Batch batch) {
        lock (state) {
            if (stopping || busy || completed != null) return;
            busy = true;
            incoming = batch;
            wake.Set();
        }
    }

    internal bool CanSchedule {
        get { lock (state) return !busy && completed == null; }
    }

    internal Batch TakeCompleted() {
        lock (state) {
            var batch = completed;
            completed = null;
            return batch;
        }
    }

    void Run() {
        while (true) {
            wake.WaitOne();
            if (stopping) return;
            Batch batch;
            lock (state) { batch = incoming; incoming = null; }
            try { Poll(batch); }
            catch (Exception ex) { batch.Failure = ex; }
            lock (state) {
                completed = batch;
                busy = false;
            }
        }
    }

    void Poll(Batch batch) {
        int remaining = batch.Cap;
        foreach (var peer in batch.Peers) {
            if (stopping || (batch.Client && remaining == 0)) break;
            int peerRemaining = batch.Client ? remaining : batch.Cap;
            int bytes = 0;
            while (!stopping && peerRemaining > 0 && BytesPerPeer - bytes >= MaxPacketBytes) {
                // Reserve space for every native message before removing it from Steam.
                int take = Math.Min(peerRemaining, (BytesPerPeer - bytes) / MaxPacketBytes);
                var messages = pointers[take] ??= new IntPtr[take];
                int count;
                lock (SocketUse) {
                    if (stopping || peer.receiveClosed) break;
                    count = gameServer
                        ? SteamGameServerNetworkingSockets.ReceiveMessagesOnConnection(peer.connection, messages, take)
                        : SteamNetworkingSockets.ReceiveMessagesOnConnection(peer.connection, messages, take);
                }
                if (count <= 0) break;
                int i = 0;
                try {
                    for (; i < count; i++) {
                        var message = Marshal.PtrToStructure<SteamNetworkingMessage_t>(messages[i]);
                        int length = message.m_cbSize;
                        if (length < 0 || length > MaxPacketBytes) throw new InvalidOperationException("Steam receive message exceeds the managed buffer limit.");
                        byte[] copy = ArrayPool<byte>.Shared.Rent(length);
                        try {
                            Marshal.Copy(message.m_pData, copy, 0, length);
                            batch.Packets.Add((peer, copy, length));
                        } catch {
                            ArrayPool<byte>.Shared.Return(copy);
                            throw;
                        }
                        bytes += length;
                        SteamNetworkingMessage_t.Release(messages[i]);
                        messages[i] = IntPtr.Zero;
                    }
                } catch {
                    batch.LostPacketPeer = peer;
                    throw;
                } finally {
                    for (; i < count; i++)
                        if (messages[i] != IntPtr.Zero) SteamNetworkingMessage_t.Release(messages[i]);
                }
                peerRemaining -= count;
                if (batch.Client) remaining -= count;
                if (count < take) break;
            }
        }
    }

    internal Batch Stop() {
        stopping = true;
        wake.Set();
        worker.Join();
        wake.Dispose();
        incoming = null;
        return TakeCompleted();
    }

    public void Dispose() => Stop()?.Release();
}

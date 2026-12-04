using System.Collections.Generic;
using CasualtiesTogetherUtils;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

public enum MoveKind : byte {
    World = 0,
    Bag = 1,
    Slot = 2,
    Worn = 3,
}

public enum MoveReason : byte {
    Ok = 0,
    Missing = 1,
    Unreachable = 2,
    Taken = 3,
    Unconscious = 4,
    BadSlot = 5,
    BrokenBag = 6,
    StillSyncing = 7,
    NonEmptyContainer = 8,
    NestedContainer = 9,
    ContainerLimits = 10,
    ContainerCycle = 11,
    ContainerOutOfRange = 12,
}

// one gesture, one try. host keeps the parent it has, or seats the batch and writes once.
// a no still says where it is, so we move that same object and dont make another.
public static class MoveCommit {
    public struct Move {
        public ushort item;
        public MoveKind kind;
        public ushort destNet;
        public byte destSlot;
        public byte itemVer;
        public byte destVer;
    }

    struct Row {
        public ushort item;
        public byte data;
        public ushort net;
        public byte itemVer;
        public byte destVer;
    }

    sealed class Attempt {
        public uint session;
        public uint id;
        public List<Move> moves;
        public float sentAt;
        public float expiresAt;
    }

    sealed class Receipt {
        public uint session;
        public uint attempt;
        public bool accepted;
        public MoveReason reason;
        public List<Row> rows;
    }

    sealed class Book {
        public uint session;
        public readonly Dictionary<uint, Receipt> receipts = new Dictionary<uint, Receipt>();
        public readonly Queue<uint> order = new Queue<uint>();
    }

    const float ResendSeconds = 2f;
    const float SettleSeconds = 8f;
    const int Remember = 64;
    const int MoveWireBytes = 8;
    const int RowWireBytes = 7;
    const byte UnresolvedRow = 3;
    const byte GoneRow = 4;

    static uint _session;
    static uint _next = 1;
    static bool _running;
    static int _depth;
    static int _throwing;
    static int _commit;
    static bool _applying;
    static int _fromNet;
    static int _guardFrame = -1;

    static readonly Dictionary<uint, Attempt> Attempts = new Dictionary<uint, Attempt>();
    static readonly HashSet<ushort> Exclusive = new HashSet<ushort>();
    static readonly HashSet<ushort> Guard = new HashSet<ushort>();
    static readonly Dictionary<ushort, uint> Newest = new Dictionary<ushort, uint>();
    static readonly Dictionary<ushort, Latch> Latches = new Dictionary<ushort, Latch>();
    static readonly List<Item> Gesture = new List<Item>();
    static readonly Dictionary<knetid, Book> Books = new Dictionary<knetid, Book>();

    internal static void Forget(knetid player) => Books.Remove(player);
    static readonly List<uint> DropIds = new List<uint>();

    // the reply named this parent. ignore container bytes until they say the same thing, or this runs out.
    struct Latch {
        public Row row;
        public float until;
    }

    internal static bool Held(ushort id) {
        return Exclusive.Contains(id);
    }

    // A hand/tool drop starts on the client. Until the host's loose byte
    // arrives, the old held byte can otherwise reseat the item into the local
    // hand. Keep the intent briefly so the loose byte may detach even when the
    // parent is still the local body.
    struct PredictedDrop {
        public byte version;
        public float until;
        public byte sourceData;
        public knetid sourceBody;
        public byte sourceVersion;
    }

    static readonly Dictionary<ushort, PredictedDrop> PredictedDrops = new Dictionary<ushort, PredictedDrop>();

    internal static void NotePredictedDrop(Item item, InventorySlot source) {
        if (!Net.IsClient || Applying || Busy() || item == null || source == null || source.body == null ||
            !ItemSync.TryGetSyncInfo(item, out SyncInfo si) || si == null || si.syncId.id == 0)
            return;
        source.body.TryGetNetBody(out var owner);
        bool sourceReady = owner != null && owner.syncBody != null;
        if (PredictedDrops.Count >= 512)
            PredictedDrops.Clear();
        PredictedDrops[si.syncId] = new PredictedDrop {
            version = si.Version,
            until = Time.realtimeSinceStartup + 2f,
            sourceData = (byte)(200 + source.slot),
            sourceBody = sourceReady ? owner.netId : default,
            sourceVersion = sourceReady ? ContainerLink.VersionOf(owner) : (byte)0,
        };
        if (log.verbose)
            log.l($"[drop] predicted sync={si.syncId}:{si.Version} slot={source.slot} loose={item.transform.parent == null}");
    }

    static bool TryGetPredictedDrop(ushort id, byte version, out PredictedDrop drop) {
        if (!PredictedDrops.TryGetValue(id, out drop))
            return false;
        if (drop.version != version || Time.realtimeSinceStartup >= drop.until) {
            PredictedDrops.Remove(id);
            return false;
        }
        return true;
    }

    internal static bool StaleDropSeat(SyncInfo si) =>
        TryGetPredictedDrop(si.syncId, si.Version, out var drop) &&
        drop.sourceBody.id != 0 && si.container_data1.Value == drop.sourceData && si.container_netId.Value == drop.sourceBody &&
        si.container_ver.Value == drop.sourceVersion;

    internal static bool ConsumePredictedDrop(ushort id, byte version) =>
        TryGetPredictedDrop(id, version, out _) && PredictedDrops.Remove(id);

	internal static bool Held(Item item) {
        if (item == null || !ItemSync.TryGetSyncInfo(item, out SyncInfo si) || si == null)
            return false;
        ushort id = si.syncId;
        return id != 0 && Exclusive.Contains(id);
    }

    // true until the host byte has caught the parent. bag sleep leaves these on.
    internal static bool Busy(Item item) {
        if (Held(item))
            return true;
        if (item == null || !ItemSync.TryGetSyncInfo(item, out SyncInfo si) || si == null)
            return false;
        return TryGetLatch(si.syncId, si.Version, out _);
    }

    internal static void Tick() {
        if (!Net.IsRunning) {
            if (_running)
                Clear();
            _running = false;
            return;
        }
        _running = true;
        if (_session == 0)
            _session = (uint)UnityEngine.Random.Range(1, int.MaxValue);
        float now = Time.realtimeSinceStartup;
        DropIds.Clear();
        foreach (var pair in Attempts) {
            Attempt attempt = pair.Value;
            if (now >= attempt.expiresAt)
                DropIds.Add(pair.Key);
            else if (!Net.IsServer && now - attempt.sentAt >= ResendSeconds)
                Send(attempt);
        }
        foreach (uint id in DropIds) Release(Attempts[id]);
        DropIds.Clear();
    }

    internal static void Push() {
        _depth++;
    }

    internal static void Pop() {
        if (_depth > 0)
            _depth--;
    }

    internal static void BeginThrow() {
        _throwing++;
    }

    internal static void EndThrow() {
        if (_throwing > 0)
            _throwing--;
    }

    // q. both hands are one attempt, read after the local exchange.
    internal static void EndHands(Body body) {
        Pop();
        if (body != null) {
            Keep(body.GetItem(0));
            Keep(body.GetItem(1));
        }
        FinishGesture();
    }

    // hotbar swap of two slots. same batch, those two results only.
    internal static void EndSwap(Body body, int slot1, int slot2) {
        Pop();
        if (body != null && body.slots != null) {
            if (slot1 >= 0 && slot1 < body.slots.Length)
                Keep(body.GetItem(slot1));
            if (slot2 >= 0 && slot2 < body.slots.Length)
                Keep(body.GetItem(slot2));
        }
        FinishGesture();
    }

    internal static void EndDrag(Item item) {
        Pop();
        Keep(item);
        FinishGesture();
    }

    // container apply is not the player letting go. a drop from that used to tell the host to drop it too.
	// true while a packet or a receipt is seating. a hand drag is not this, and that drag already updates its own button.
    internal static bool Applying => _applying || _fromNet > 0;

    internal static void PushApply() {
        _fromNet++;
    }

    internal static void PopApply() {
        if (_fromNet > 0)
            _fromNet--;
    }

    internal static void SubmitLive(Item item) {
        if (item == null || Busy() || _fromNet > 0)
            return;
        // still inside the drag or the swap. describe it once, at the end, wherever it landed.
        if (_depth > 0) {
            Keep(item);
            return;
        }
        if (!TryDescribe(item, out Move move))
            return;
        // same frame as the gesture that just sent. a later frame replaces that send.
        if (Guarded(move.item))
            return;
        // already where the last reply put it. the slot scan must not send that again.
        if (Latched(move))
            return;
        var moves = new List<Move>(1);
        moves.Add(move);
        Submit(moves);
    }

    static void Keep(Item item) {
        if (item == null)
            return;
        for (int i = 0; i < Gesture.Count; i++) {
            if (Gesture[i] == item)
                return;
        }
        Gesture.Add(item);
    }

    // depth back to 0. one packet for every item the gesture touched, at the parent it has now.
    static void FinishGesture() {
        if (_depth > 0)
            return;
        if (Busy()) {
            Gesture.Clear();
            return;
        }
        var moves = new List<Move>(Gesture.Count);
        for (int i = 0; i < Gesture.Count; i++)
            TryAdd(Gesture[i], moves);
        Gesture.Clear();
        Submit(moves);
    }

    static bool Busy() {
        return _throwing > 0 || _applying || _commit > 0;
    }

    // a later swap still counts. the pickup reply is old by then.
    static void TryAdd(Item item, List<Move> moves) {
        if (!TryDescribe(item, out Move move))
            return;
        for (int i = 0; i < moves.Count; i++) {
            if (moves[i].item == move.item)
                return;
        }
        moves.Add(move);
    }

    static bool TryDescribe(Item item, out Move move) {
        move = default;
        if (item == null || !Net.IsRunning)
            return false;
        SyncInfo si;
        bool found = Net.IsServer
            ? NetObjectRegistry.TryGetSyncInfoOrRegister(item.gameObject, out si)
            : ItemSync.TryGetSyncInfo(item, out si);
        if (!found || si == null || si.syncId.id == 0)
            return false;
        ItemSync.ItemsContainerInfo ici = ItemSync.ItemGetContainerInfo(item);
        if (si.ItemUnavailable ||
            (!ici.has_container && item.transform.parent != null)) return false;
        move.item = si.syncId;
        move.itemVer = si.Version;
        if (ici.is_wearing) {
            move.kind = MoveKind.Worn;
            move.destNet = ici.body_netid;
        } else if (ici.is_in_surface_inv) {
            move.kind = MoveKind.Slot;
            move.destNet = ici.body_netid;
            move.destSlot = ici.inv_slot_number;
        } else if (ici.has_container) {
            move.kind = MoveKind.Bag;
            if (ici.container_si != null)
                move.destNet = ici.container_si.syncId;
        } else {
            move.kind = MoveKind.World;
        }
        move.destVer = move.destNet == 0 ? (byte)0 : ici.containerVer;
        return true;
    }

    static void Submit(List<Move> moves) {
        if (moves == null || moves.Count == 0 || !Net.IsRunning)
            return;
        if (_session == 0)
            _session = (uint)UnityEngine.Random.Range(1, int.MaxValue);
        uint id = _next++;
        if (_next == 0)
            _next = 1;
        var attempt = new Attempt {
            session = _session,
            id = id,
            moves = moves,
            sentAt = Time.realtimeSinceStartup,
            expiresAt = Time.realtimeSinceStartup + SettleSeconds,
        };
        Hold(attempt);
        Attempts[attempt.id] = attempt;
        DropOlder(attempt);
        if (Net.IsServer)
            FinishLocal(attempt);
        else
            Send(attempt);
    }

    static void FinishLocal(Attempt attempt) {
        Body body = Util.GetLocalBody();
        if (body == null || !body.TryGetNetBody(out NetBody nb) || nb.plr == null) {
            Release(attempt);
            return;
        }
        Receipt receipt = Commit(body, attempt.session, attempt.id, attempt.moves, out bool terminal);
        if (receipt != null && terminal)
            Apply(receipt);
        else if (terminal)
            Release(attempt);
        else
            attempt.sentAt = Time.realtimeSinceStartup;
    }

    static void Hold(Attempt attempt) {
        int frame = Time.frameCount;
        if (frame != _guardFrame) {
            _guardFrame = frame;
            Guard.Clear();
        }
        for (int i = 0; i < attempt.moves.Count; i++) {
            ushort id = attempt.moves[i].item;
            Exclusive.Add(id);
            Guard.Add(id);
            Newest[id] = attempt.id;
            Latches.Remove(id);
        }
    }

    // the last ask is the one that still matters. earlier sends for those items are not resent.
    static void DropOlder(Attempt newer) {
        DropIds.Clear();
        foreach (var pair in Attempts) {
            if (pair.Key == newer.id)
                continue;
            Attempt old = pair.Value;
            if (old.moves == null)
                continue;
            for (int i = old.moves.Count - 1; i >= 0; i--) {
                ushort id = old.moves[i].item;
                if (Newest.TryGetValue(id, out uint cur) && cur != old.id)
                    old.moves.RemoveAt(i);
            }
            if (old.moves.Count == 0)
                DropIds.Add(pair.Key);
        }
        for (int i = 0; i < DropIds.Count; i++)
            Attempts.Remove(DropIds[i]);
        DropIds.Clear();
    }

    static void Release(Attempt attempt) {
        Attempts.Remove(attempt.id);
        if (attempt.moves == null)
            return;
        for (int i = 0; i < attempt.moves.Count; i++) {
            ushort id = attempt.moves[i].item;
            if (Newest.TryGetValue(id, out uint cur) && cur != attempt.id)
                continue;
            Exclusive.Remove(id);
        }
    }

    // true when this reply is the last place we asked for. an older one is dropped.
    static bool Fresh(ushort item, uint attempt) {
        if (!Newest.TryGetValue(item, out uint cur))
            return true;
        return cur == attempt;
    }

    static bool Guarded(ushort id) {
        return _guardFrame == Time.frameCount && Guard.Contains(id);
    }

    static void Send(Attempt attempt) {
        NetDataWriter writer = Net.CreateWriter(NetmsgId.SERVER_ItemMove);
        writer.Put(attempt.session);
        writer.Put(attempt.id);
        int count = attempt.moves.Count;
        if (count > 16)
            count = 16;
        writer.Put((byte)count);
        for (int i = 0; i < count; i++) {
            Move move = attempt.moves[i];
            writer.Put(move.item);
            writer.Put((byte)move.kind);
            writer.Put(move.destNet);
            writer.Put(move.destSlot);
            writer.Put(move.itemVer);
            writer.Put(move.destVer);
        }
        Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
        attempt.sentAt = Time.realtimeSinceStartup;
    }

    [ServerReceiver((byte)NetmsgId.SERVER_ItemMove)]
    static void Server_ItemMove(knetid clientId, NetDataReader reader) {
        if (reader.AvailableBytes < 2 * sizeof(uint) + sizeof(byte))
            return;
        uint session = reader.GetUInt();
        uint attempt = reader.GetUInt();
        int count = reader.GetByte();
        if (reader.AvailableBytes != count * MoveWireBytes)
            return;
        var moves = new List<Move>(count);
        for (int i = 0; i < count; i++) {
            var move = new Move {
                item = reader.GetUShort(),
                kind = (MoveKind)reader.GetByte(),
                destNet = reader.GetUShort(),
                destSlot = reader.GetByte(),
                itemVer = reader.GetByte(),
                destVer = reader.GetByte(),
            };
            moves.Add(move);
        }
        if (!ScavPlayer.TryGetPlayerAndNetBodyFromClientId(clientId, out ScavPlayer plr, out NetBody nb) || plr.body == null)
            return;
        Book book = BookFor(plr.playerId, session);
        if (book.receipts.TryGetValue(attempt, out Receipt prior)) {
            SendReceipt(plr.playerId, prior);
            return;
        }
        Receipt receipt = Commit(nb.body, session, attempt, moves, out bool terminal);
        if (receipt == null)
            return;
        if (terminal)
            Store(book, receipt);
        SendReceipt(plr.playerId, receipt);
    }

    [ClientReceiver((byte)NetmsgId.CLIENT_ItemMoveReceipt)]
    static void Client_ItemMoveReceipt(knetid _, NetDataReader reader) {
        Apply(ReadReceipt(reader));
    }

    static Receipt Commit(Body body, uint session, uint attempt, List<Move> moves, out bool terminal) {
        terminal = true;
        if (moves == null || moves.Count == 0)
            return null;
        if (body == null || !body.conscious)
            return Refuse(session, attempt, MoveReason.Unconscious, moves);

        var bagWeight = new Dictionary<Container, float>();
        for (int i = 0; i < moves.Count; i++) {
            Move move = moves[i];
            MoveReason reason = Check(body, move);
            if (reason == MoveReason.StillSyncing) {
                terminal = false;
                return new Receipt {
                    session = session,
                    attempt = attempt,
                    accepted = false,
                    reason = MoveReason.StillSyncing,
                    rows = new List<Row>(),
                };
            }
            if (reason != MoveReason.Ok)
                return Refuse(session, attempt, reason, moves);
            if (move.kind == MoveKind.Bag && ResolveBag(move.destNet, move.destVer, out Container bag) == MoveReason.Ok) {
                Item moving = FindServerItem(move.item, move.itemVer, out _);
                if (moving != null && moving.transform.parent != bag.transform) {
                    bagWeight.TryGetValue(bag, out float weight);
                    bagWeight[bag] = weight + moving.totalWeight;
                }
            }
        }
        // Per-item CanHoldItem checks already ran; this catches a batch that only fits individually.
        foreach (var pair in bagWeight) {
            if (pair.Key.GetHoldingWeight() + pair.Value > pair.Key.maxWeight + 0.001f)
                return Refuse(session, attempt, MoveReason.ContainerLimits, moves);
        }

        var touched = new List<(ushort id, byte version)>(moves.Count + 2);
        MoveReason applyReason = MoveReason.Ok;
        ItemSync.SuppressContainerWrite++;
        _commit++;
        _applying = true;
        try {
            for (int i = 0; i < moves.Count; i++) {
                applyReason = ApplyMove(moves[i], touched);
                if (applyReason != MoveReason.Ok)
                    break;
            }
        } finally {
            _applying = false;
            _commit--;
            ItemSync.SuppressContainerWrite--;
        }

        for (int i = 0; i < touched.Count; i++) {
            var (id, version) = touched[i];
            if (!ItemSync.TryGetItemSyncInfo((knetid)id, out SyncInfo si) || si.Version != version)
                continue;
            if (si.go != null && si.go.transform.parent == null)
                si.WriteObjectIntoPacket();
            else
                si.WriteContainerInfo();
        }

        var rows = new List<Row>(touched.Count);
        for (int i = 0; i < touched.Count; i++)
            rows.Add(Current(touched[i].id, touched[i].version));
        for (int i = 0; i < moves.Count; i++) {
            bool listed = false;
            for (int j = 0; j < rows.Count; j++) {
                if (rows[j].item == moves[i].item && rows[j].itemVer == moves[i].itemVer)
                    listed = true;
            }
            if (!listed)
                rows.Add(Current(moves[i].item, moves[i].itemVer));
        }
        return new Receipt {
            session = session,
            attempt = attempt,
            accepted = applyReason == MoveReason.Ok && Landed(moves, rows),
            reason = applyReason,
            rows = rows,
        };
    }

    static MoveReason Check(Body body, Move move) {
        Item item = FindServerItem(move.item, move.itemVer, out MoveReason itemReason);
        if (item == null)
            return itemReason;
        if (!ItemSync.CheckIfBodyCanStealThisItem(item, body))
            return MoveReason.Taken;
        if (!ItemSync.CheckIfBodyReachThisItem(item, body))
            return MoveReason.Unreachable;
        // owner drop stays. the host still has it in the slot until this lands, and that is the ask to let go.
        // the rubberband was a packet apply sending the same move. that one does not send.
        if (move.kind == MoveKind.World)
            return move.destVer == 0 ? MoveReason.Ok : MoveReason.StillSyncing;
        if (move.kind == MoveKind.Bag) {
            MoveReason reason = ResolveBag(move.destNet, move.destVer, out Container container);
            return reason == MoveReason.Ok ? ItemSync.LoadWouldTake(container, item) : reason;
        }
        MoveReason bodyReason = ResolveBody(move.destNet, move.destVer, out NetBody owner);
        if (bodyReason != MoveReason.Ok)
            return bodyReason;
        if (move.kind == MoveKind.Worn) {
            if (item.Stats == null || !item.Stats.wearable)
                return MoveReason.BadSlot;
            Limb limb = owner.body.LimbByName(item.Stats.desiredWearLimb);
            if (limb == null || limb.dismembered)
                return MoveReason.BadSlot;
            return MoveReason.Ok;
        }
        if (owner.body.slots == null || move.destSlot >= owner.body.slots.Length)
            return MoveReason.BadSlot;
        // one item already in the slot is the swap. HostCanSeat lets that through.
        if (!ItemSync.HostCanSeat(owner.body, item, move.destSlot, out _))
            return MoveReason.BadSlot;
        return MoveReason.Ok;
    }

    static MoveReason ResolveBag(ushort id, byte version, out Container container) {
        container = null;
        if (id == 0 || !NetObjectRegistry.TryGetSyncInfo(id, out SyncInfo box) || box == null)
            return MoveReason.StillSyncing;
        if (box.Version != version)
            return MoveReason.Taken;
        if (box.ItemUnavailable || box.IsRemoved || NetObjectRegistry.IsSaveStateItem(box.go))
            return MoveReason.Taken;
        if (box.go == null)
            return MoveReason.StillSyncing;
        container = box.container;
        if (container == null && !box.go.TryGetComponent(out container))
            return MoveReason.BrokenBag;
        return ItemSync.BrokenBag(box, container) ? MoveReason.BrokenBag : MoveReason.Ok;
    }

    static MoveReason ResolveBody(ushort id, byte version, out NetBody owner) {
        if (!NetBody.TryGetNetBodyFromId(id, out owner) || owner == null)
            return version == 0 ? MoveReason.Unconscious : MoveReason.StillSyncing;
        SyncBody sync = owner.syncBody;
        if (sync == null || sync.IsDestroyed || sync.IsRemoved || sync.Id != id)
            return MoveReason.StillSyncing;
        if (sync.Version != version)
            return MoveReason.Taken;
        return owner.body == null ? MoveReason.Unconscious : MoveReason.Ok;
    }

    static MoveReason ApplyMove(Move move, List<(ushort id, byte version)> touched) {
        Item item = FindServerItem(move.item, move.itemVer, out MoveReason itemReason);
        if (item == null)
            return itemReason == MoveReason.StillSyncing ? MoveReason.Taken : itemReason;
        if (move.kind == MoveKind.Bag) {
            MoveReason reason = ResolveBag(move.destNet, move.destVer, out Container container);
            if (reason == MoveReason.StillSyncing)
                return MoveReason.Missing;
            if (reason != MoveReason.Ok)
                return reason;
            // Earlier moves in this gesture may have filled or moved the destination.
            reason = ItemSync.Container_ForceLoadItemForMove(item, container);
            if (reason == MoveReason.Ok)
                Note(item, touched);
            return reason;
        }
        if (move.kind == MoveKind.World) {
            BagSleep.Wake(item);
            ItemSync.SafeUnloadItem(item);
            HeldSeat.Release(item);
            Note(item, touched);
            return MoveReason.Ok;
        }
        MoveReason bodyReason = ResolveBody(move.destNet, move.destVer, out NetBody owner);
        if (bodyReason != MoveReason.Ok)
            return bodyReason == MoveReason.StillSyncing ? MoveReason.Taken : bodyReason;
        BagSleep.Wake(item);
        if (move.kind == MoveKind.Worn) {
            if (!ItemSync.Body_ForceWearWearable(owner.body, item))
                return MoveReason.BadSlot;
            Note(item, touched);
            return MoveReason.Ok;
        }
        Item occupant = owner.body.GetItem(move.destSlot);
        if (occupant != null && occupant != item) {
            owner.body.DropItem(move.destSlot);
            Note(occupant, touched);
        }
        ItemSync.MoveToSlot(owner.body, item, move.destSlot);
        Note(item, touched);
        return MoveReason.Ok;
    }

    static void Note(Item item, List<(ushort id, byte version)> touched) {
        if (item == null || !ItemSync.TryGetSyncInfo(item, out SyncInfo si) || si == null)
            return;
        var key = (id: (ushort)si.syncId, version: si.Version);
        if (key.id == 0 || touched.Contains(key))
            return;
        touched.Add(key);
    }

    static bool Landed(List<Move> moves, List<Row> rows) {
        for (int i = 0; i < moves.Count; i++) {
            bool found = false;
            for (int j = 0; j < rows.Count; j++) {
                if (rows[j].item != moves[i].item || rows[j].itemVer != moves[i].itemVer)
                    continue;
                found = true;
                if (!Matches(moves[i], rows[j]))
                    return false;
            }
            if (!found)
                return false;
        }
        return true;
    }

    static bool Matches(Move move, Row row) {
        if (move.itemVer != row.itemVer || move.destVer != row.destVer)
            return false;
        if (move.kind == MoveKind.World)
            return row.data == 0;
        if (move.kind == MoveKind.Bag)
            return row.data == 1 && row.net == move.destNet;
        if (move.kind == MoveKind.Worn)
            return row.data == 100 && row.net == move.destNet;
        return row.data == (byte)(200 + move.destSlot) && row.net == move.destNet;
    }

    static Receipt Refuse(uint session, uint attempt, MoveReason reason, List<Move> moves) {
        var rows = new List<Row>(moves.Count);
        for (int i = 0; i < moves.Count; i++)
            rows.Add(Current(moves[i].item, moves[i].itemVer));

        if (log.verbose) Plugin.log.LogInfo("[move] " + reason + " attempt " + attempt);
        return new Receipt {
            session = session,
            attempt = attempt,
            accepted = false,
            reason = reason,
            rows = rows,
        };
    }

    static Row Current(ushort id, byte version) {
        var row = new Row { item = id, itemVer = version, data = UnresolvedRow };
        Item item = FindServerItem(id, version, out MoveReason reason);
        if (reason == MoveReason.Missing) row.data = GoneRow;
        if (item == null) return row;
        if (NetObjectRegistry.IsSaveStateItem(item.gameObject)) {
            row.data = ItemSync.OfflineStored;
            return row;
        }
        ItemSync.ItemsContainerInfo ici = ItemSync.ItemGetContainerInfo(item);
        if (ici.containerExtraData1 == 0 && item.transform.parent != null) return row;
        row.data = ici.containerExtraData1;
        row.net = ici.knetid;
        row.destVer = row.net == 0 ? (byte)0 : ici.containerVer;
        return row;
    }

    static Item FindServerItem(ushort id, byte version, out MoveReason reason) {
        reason = MoveReason.StillSyncing;
        SyncInfo si;
        if (!NetObjectRegistry.TryGetSyncInfo(id, out si) || si == null) {
            if (!NetObjectRegistry.TryGetSyncInfoLive(id, out si)) return null;
        }
        if (si.Version != version)
            return null;
        if (si.IsDestroyed || si.HasLostObject) {
            reason = MoveReason.Missing;
            return null;
        }
        Item item = si.ResolveServerItem();
        if (item != null)
            reason = MoveReason.Ok;
        else if (si.go != null)
            reason = MoveReason.Missing;
        return item;
    }

    static void Apply(Receipt receipt) {
        if (receipt == null || receipt.session != _session)
            return;
        if (receipt.reason == MoveReason.StillSyncing)
            return;
        if (Attempts.TryGetValue(receipt.attempt, out Attempt attempt)) {
            Release(attempt);
            string alert = ContainerAlert(receipt.reason);
            if (!receipt.accepted && alert != null && PlayerCamera.main != null)
                Util.DoAlert(alert);
        }
        if (receipt.rows == null)
            return;
        _applying = true;
        try {
            for (int i = 0; i < receipt.rows.Count; i++) {
                Row row = receipt.rows[i];
                if (!Fresh(row.item, receipt.attempt) || row.data == UnresolvedRow || row.data == ItemSync.OfflineStored)
                    continue;
                if (row.data == GoneRow) {
                    if (NetObjectRegistry.TryGetSyncInfo(row.item, out SyncInfo si) && si != null && si.Version == row.itemVer) {
                        Latches.Remove(row.item);
                        ConsumePredictedDrop(row.item, row.itemVer);
                        si.RetireClientItemReplica();
                    }
                    continue;
                }
                ApplyRow(row);
            }
        } finally {
            _applying = false;
        }
    }

    internal static string ContainerAlert(MoveReason reason) => reason switch {
        MoveReason.NonEmptyContainer => Locale.GetOther("alertcontainerstacking"),
        MoveReason.NestedContainer => Locale.GetOther("alertcontainerstackingalt"),
        MoveReason.ContainerLimits => "This item exceeds the container's limits or is not allowed in it.",
        MoveReason.ContainerCycle => "A container cannot go inside itself or one of its contents.",
        MoveReason.ContainerOutOfRange => "The container is too far away.",
        MoveReason.BrokenBag => "This container is unavailable.",
        _ => null,
    };

    static void NoteLatch(Row row) {
        Latches[row.item] = new Latch {
            row = row,
            until = Time.realtimeSinceStartup + 2f,
        };
    }

    static bool TryGetLatch(ushort id, byte itemVer, out Row row) {
        row = default;
        if (id == 0 || !Latches.TryGetValue(id, out Latch latch))
            return false;
        if (latch.row.itemVer != itemVer || Time.realtimeSinceStartup >= latch.until ||
            !ResolveRowTarget(latch.row, out _, out _)) {
            Latches.Remove(id);
            return false;
        }
        row = latch.row;
        return true;
    }

    // true while the stored byte is still an older place. a match, or the wait running out, lets it through.
    internal static bool StaleContainer(SyncInfo si) {
        if (si == null || !TryGetLatch(si.syncId, si.Version, out Row row))
            return false;
        if (si.container_data1.Value != row.data || si.container_netId.Value.id != row.net || si.container_ver.Value != row.destVer)
            return true;
        Latches.Remove(row.item);
        return false;
    }

    static bool Latched(Move move) {
        return TryGetLatch(move.item, move.itemVer, out Row row) && Matches(move, row);
    }

    static bool ResolveRowTarget(Row row, out Container container, out NetBody owner) {
        container = null;
        owner = null;
        if (row.data == 0)
            return row.net == 0 && row.destVer == 0;
        if (row.data == 1)
            return ResolveBag(row.net, row.destVer, out container) == MoveReason.Ok;
        return (row.data == 100 || row.data >= 200) && ResolveBody(row.net, row.destVer, out owner) == MoveReason.Ok;
    }

    static void ApplyRow(Row row) {
        if (!ItemSync.TryGetItem(row.item, out SyncInfo si, out Item item) || si.Version != row.itemVer ||
            si.ThrowPredictionActive())
            return;
        if (!ResolveRowTarget(row, out Container container, out NetBody owner)) {
            Latches.Remove(row.item);
            return;
        }
        // A container byte from before the reply must not move the item back.
        BagSleep.Wake(item);
        bool predictedDrop = ConsumePredictedDrop(row.item, row.itemVer);
        if (predictedDrop && log.verbose)
            log.l($"[drop] receipt sync={row.item}:{row.itemVer} data={row.data} parent={item.transform.parent?.name ?? "world"}");
        if (row.data == 0) {
            // A native unload can write the old hand pose into the replica.
            var position = si._position.Value;
            ItemSync.DetachToWorld(item);
            si._position.Value = position;
        } else if (row.data == 1) {
            if (item.transform.parent != container.transform) {
                ItemSync.SafeUnloadItem(item);
                ItemSync.Container_ForceLoadItem(item, container);
            }
        } else if (row.data == 100) {
            if (!ItemSync.Body_ForceWearWearable(owner.body, item))
                return;
        } else {
            int slot = row.data - 200;
            if (owner.body.slots == null || slot >= owner.body.slots.Length || owner.body.slots[slot] == null)
                return;
            Item occupant = owner.body.GetItem(slot);
            if (occupant != null && occupant != item)
                owner.body.DropItem(slot);
            ItemSync.MoveToSlot(owner.body, item, slot);
            if (owner.IsBodyLocal())
                ItemSync.RecordAndApplyInvState(owner.body);
        }
        NoteLatch(row);
    }

    static Book BookFor(knetid playerId, uint session) {
        if (!Books.TryGetValue(playerId, out Book book)) {
            book = new Book { session = session };
            Books[playerId] = book;
            return book;
        }
        if (book.session != session) {
            book.session = session;
            book.receipts.Clear();
            book.order.Clear();
        }
        return book;
    }

    static void Store(Book book, Receipt receipt) {
        if (book.receipts.ContainsKey(receipt.attempt))
            return;
        book.receipts[receipt.attempt] = receipt;
        book.order.Enqueue(receipt.attempt);
        while (book.order.Count > Remember)
            book.receipts.Remove(book.order.Dequeue());
    }

    static void SendReceipt(knetid playerId, Receipt receipt) {
        NetDataWriter writer = Net.CreateWriter(NetmsgId.CLIENT_ItemMoveReceipt);
        WriteReceipt(writer, receipt);
        Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, playerId);
    }

    static void WriteReceipt(NetDataWriter writer, Receipt receipt) {
        writer.Put(receipt.session);
        writer.Put(receipt.attempt);
        writer.Put(receipt.accepted ? (byte)1 : (byte)0);
        writer.Put((byte)receipt.reason);
        int count = receipt.rows != null ? receipt.rows.Count : 0;
        if (count > 16)
            count = 16;
        writer.Put((byte)count);
        for (int i = 0; i < count; i++) {
            Row row = receipt.rows[i];
            writer.Put(row.item);
            writer.Put(row.data);
            writer.Put(row.net);
            writer.Put(row.itemVer);
            writer.Put(row.destVer);
        }
    }

    static Receipt ReadReceipt(NetDataReader reader) {
        if (reader.AvailableBytes < 2 * sizeof(uint) + 3 * sizeof(byte))
            return null;
        var receipt = new Receipt();
        receipt.session = reader.GetUInt();
        receipt.attempt = reader.GetUInt();
        receipt.accepted = reader.GetByte() != 0;
        receipt.reason = (MoveReason)reader.GetByte();
        int count = reader.GetByte();
        if (reader.AvailableBytes != count * RowWireBytes)
            return null;
        receipt.rows = new List<Row>(count);
        for (int i = 0; i < count; i++) {
            receipt.rows.Add(new Row {
                item = reader.GetUShort(),
                data = reader.GetByte(),
                net = reader.GetUShort(),
                itemVer = reader.GetByte(),
                destVer = reader.GetByte(),
            });
        }
        return receipt;
    }

    static void Clear() {
        Attempts.Clear();
        Exclusive.Clear();
        Guard.Clear();
        Newest.Clear();
        Latches.Clear();
        PredictedDrops.Clear();
        Gesture.Clear();
        Books.Clear();
        _fromNet = 0;
        _depth = 0;
        _throwing = 0;
        _commit = 0;
        _applying = false;
        _session = 0;
    }
}


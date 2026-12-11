using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using UnityEngine;
using static GunScript;

namespace Together;

internal static class GunChamberReplication {
    internal const byte ObservedShot = 0x80;
    const byte BoltOpen = 1;
    const byte EjectedCasing = 2;
    const byte Cycling = 4;
    const uint MaxPending = 256;

    internal sealed class Prediction {
        internal uint Sequence;
        internal bool InUpdate;
        internal NetDataWriter Shot;
    }

    sealed class ActionStream {
        internal uint Committed;
        internal readonly Dictionary<uint, Action> Pending = new();
    }

    static readonly ConditionalWeakTable<SyncInfo, Prediction> Local = new();
    static readonly ConditionalWeakTable<SyncInfo, ConditionalWeakTable<ScavPlayer, ActionStream>> Incoming = new();

    internal static bool TryPredict(GunScript gun, out SyncInfo info, out Prediction prediction) {
        info = null;
        prediction = null;
        if (!Net.IsRunning || !Net.IsClient ||
            !NetObjectRegistry.TryGetSyncInfo(gun.gameObject, out info) || info == null || info.IsDestroyed ||
            info.go != gun.gameObject)
            return false;
        if (Local.TryGetValue(info, out prediction) && prediction.InUpdate)
            return true;
        if (!Util.IsBodyLocal(gun.GetComponentInParent<Body>()))
            return false;
        prediction = Local.GetValue(info, static _ => new Prediction());
        return true;
    }

    internal static void SendShot(SyncInfo info, GunScript gun, NetDataWriter writer, Prediction prediction) {
        byte flags = gun.racked ? BoltOpen : (byte)0;
        if (gun.roundInChamber == RoundInChamber.None)
            flags |= EjectedCasing;
        if (gun.gasTime >= 0f)
            flags |= Cycling;
        writer.Put(info.Version);
        writer.Put(++prediction.Sequence);
        writer.Put(flags);
        Net.Client_Send(DeliveryMethod.ReliableUnordered, writer);
    }

    internal static void SendRack(SyncInfo info, GunScript gun, Prediction prediction, RoundInChamber before) {
        info.SetIgnoreTimeForRoundTrip(0.5f);
        var writer = Net.CreateWriter(NetmsgId.SERVER_PlayerCamera_GunRack);
        writer.Put(gun.racked);
        writer.Put(info.syncId);
        writer.Put(info.Version);
        writer.Put(++prediction.Sequence);
        writer.Put((byte)(((byte)before << 2) | (byte)gun.roundInChamber));
        Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
    }

    internal static bool TryResolve(knetid client, knetid id, byte version, out ScavPlayer player, out SyncInfo info) {
        info = null;
        return ScavPlayer.TryGetPlayerFromClientId(client, out player) && player != null &&
            ItemSync.TryGetItemSyncInfo(id, out info) && info != null && !info.IsDestroyed &&
            info.Version == version && info.go != null && info.IsGun();
    }

    // Shot and bolt messages travel on different reliable lanes. Only wait for prior actions on this gun.
    internal static void InOrder(SyncInfo info, ScavPlayer player, uint sequence, Action apply) {
        var senders = Incoming.GetValue(info, static _ => new ConditionalWeakTable<ScavPlayer, ActionStream>());
        var stream = senders.GetValue(player, static _ => new ActionStream());
        if (sequence <= stream.Committed || sequence - stream.Committed > MaxPending ||
            !stream.Pending.TryAdd(sequence, apply))
            return;
        while (stream.Pending.Remove(stream.Committed + 1, out var next)) {
            stream.Committed++;
            next();
        }
    }

    internal static void ApplyShot(SyncInfo info, byte flags, bool observed) {
        var gun = info.gun;
        if (gun.roundInChamber != RoundInChamber.Round && gun.roundsInMag > 0)
            gun.roundsInMag--;
        var item = info.item;
        item.condition = Mathf.Max(0f, item.condition - gun.conditionLossPerShot * 0.01f);

        bool open = (flags & BoltOpen) != 0;
        bool eject = gun.firingMode != FiringMode.Pump && (observed ? (flags & EjectedCasing) != 0 : open);
        bool cycling = gun.firingMode != FiringMode.Pump && (observed ? (flags & Cycling) != 0 : open);
        gun.roundInChamber = eject ? RoundInChamber.None : RoundInChamber.Casing;
        gun.racked = gun.lastRacked = open;
        gun.gasTime = cycling ? gun.desiredGasTime : -100f;
        if (eject)
            Spawn(gun, RoundInChamber.Casing);
        info.WriteObjectIntoPacket();
    }

    internal static void ApplyRack(SyncInfo info, ScavPlayer player, bool open, byte transition) {
        if (info.IsDestroyed || info.go == null || player.body == null || !player.body.conscious)
            return;
        var gun = info.gun;
        if (HasOtherHolder(gun, player.body) || !ItemSync.CheckIfBodyReachThisItem(info, player.body))
            return;

        var before = (RoundInChamber)(transition >> 2);
        var after = (RoundInChamber)(transition & 3);
        bool unchanged = before == after && before <= RoundInChamber.None;
        bool ejected = open && before < RoundInChamber.None && after == RoundInChamber.None;
        bool fed = !open && before == RoundInChamber.None && after == RoundInChamber.Round;
        if ((!unchanged && !ejected && !fed) || gun.racked == open || gun.roundInChamber != before ||
            (fed && gun.roundsInMag <= 0))
            return;

        gun.racked = gun.lastRacked = open;
        gun.roundInChamber = after;
        if (fed)
            gun.roundsInMag--;
        if (!open)
            gun.gasTime = -100f;
        if (ejected)
            Spawn(gun, before);
        info.WriteObjectIntoPacket();
    }

    internal static bool HasOtherHolder(GunScript gun, Body actor) {
        var holder = gun.GetComponentInParent<Body>();
        return holder != null && holder != actor;
    }

    internal static bool IsObservedShotResult(byte flags) => (flags & ~(BoltOpen | EjectedCasing | Cycling)) == 0;

    static void Spawn(GunScript gun, RoundInChamber round) {
        string resource = round == RoundInChamber.Casing ? "casing" : AmmoScript.AmmoTypeToItem(gun.ammoType);
        var prefab = Resources.Load<GameObject>(resource);
        if (prefab == null)
            return;
        var ejected = UnityEngine.Object.Instantiate(prefab, gun.transform.position, gun.transform.rotation);
        if (ejected.TryGetComponent(out Rigidbody2D rigidbody))
            rigidbody.velocity = gun.transform.up * 12f;
        // Item.Start registers the spawned ammo or casing through the ordinary world-item path.
    }

    static bool NativeEjectionHere() => !Net.IsRunning || Net.IsServer;

    internal static IEnumerable<CodeInstruction> GuardNativeEjection(IEnumerable<CodeInstruction> instructions, ILGenerator il) {
        var codes = new List<CodeInstruction>(instructions);
        var chamber = AccessTools.Field(typeof(GunScript), nameof(GunScript.roundInChamber));
        var instantiate = AccessTools.Method(typeof(UnityEngine.Object), nameof(UnityEngine.Object.Instantiate),
            new[] { typeof(UnityEngine.Object), typeof(Vector3), typeof(Quaternion) });
        var velocity = AccessTools.PropertySetter(typeof(Rigidbody2D), nameof(Rigidbody2D.velocity));
        int spawn = codes.FindIndex(code => code.Calls(instantiate));
        int selection = spawn < 0 ? -1 : codes.FindLastIndex(spawn, code => code.LoadsField(chamber));
        int end = spawn < 0 ? -1 : codes.FindIndex(spawn, code => code.Calls(velocity));
        if (selection < 1 || codes[selection - 1].opcode != OpCodes.Ldarg_0 ||
            !codes.GetRange(selection, spawn - selection).Exists(code => code.opcode == OpCodes.Ldstr && Equals(code.operand, "casing")) ||
            end < 0 || end + 3 >= codes.Count || codes[end + 1].opcode != OpCodes.Ldarg_0 ||
            codes[end + 2].opcode != OpCodes.Ldc_I4_2 || !codes[end + 3].StoresField(chamber)) {
            log.warn("GunScript.Update: chamber ejection branch was not identified");
            return codes;
        }

        // Keep the jam roll and the chamber clear. Skip only creation of a network item on guests.
        Label clear = il.DefineLabel();
        codes[end + 1].labels.Add(clear);
        var guard = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(GunChamberReplication), nameof(NativeEjectionHere)));
        guard.MoveLabelsFrom(codes[selection - 1]);
        codes.InsertRange(selection - 1, new[] { guard, new CodeInstruction(OpCodes.Brfalse, clear) });
        return codes;
    }
}

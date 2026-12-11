#if FULLGAME && TESTING
using CasualtiesTogetherUtils;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using KrokV5Optimization;
using LiteEntitySystem;
using UnityEngine;

namespace Together;

internal static class SessionCleanupRegression {
    internal static bool Enabled => LateJoinSpawnRegression.Enabled &&
        Array.IndexOf(Environment.GetCommandLineArgs(), "--mp-session-cleanup-test") >= 0;
    internal static bool Only => Enabled && Array.IndexOf(Environment.GetCommandLineArgs(), "--mp-session-cleanup-only") >= 0;

    static ScavPlayer departing;
    static NetPlayer oldSession;
    static bool seeded, beforeRecycle, afterRecycle;

    static IDictionary Map(Type owner, string name) => (IDictionary)AccessTools.Field(owner, name).GetValue(null);
    static IList List(string name) => (IList)AccessTools.Field(typeof(FixRejoinBaseline), name).GetValue(null);

    static (IDictionary map, object key)[] State(byte id) => new[] {
        (Map(typeof(CraftCommit), "ServerCrafts"), (object)(knetid)id),
        (Map(typeof(MoveCommit), "Books"), (object)(knetid)id),
        (Map(typeof(FallCatch), "armedUntil"), (object)(ushort)id),
        (Map(typeof(Body_Attack_MultiplayerPatch), "LastAttackAt"), (object)(knetid)id),
        (Map(typeof(HeadpatSession), "BuffReadyAt"), (object)(ushort)id),
        (Map(typeof(FriendThrow), "NextThrow"), (object)(ushort)id),
        (Map(typeof(FriendThrow), "LooseUntil"), (object)(ushort)id),
        (Map(typeof(MP3MultiLibrary), "Sources"), (object)(knetid)id),
        (Map(typeof(CrystalSync), "PendingState"), (object)(knetid)id),
        (Map(typeof(CrystalSync), "NextFlush"), (object)(knetid)id),
        (Map(typeof(RecipeProgress), "sent"), (object)(knetid)id),
        (Map(typeof(FixRejoinBaseline), "Since"), (object)id)
    };

    static void Check(bool ok, string message) {
        log.l($"[session-cleanup-test] {(ok ? "PASS" : "FAIL")} {message}");
        if (!ok)
            File.WriteAllText(Path.Combine(SavesystemPatch.mpsavefolder, "failed"), message);
    }

    internal static void Arm(ScavPlayer player) {
        if (!Enabled) return;
        departing = player;
        oldSession = player.BasePlayer.serverNetPlayer;
        Check(oldSession != null, "departing player has a live LES session");
        CheckGear(player);
    }

    static void CheckGear(ScavPlayer guest) {
        var host = ScavPlayer.LocalPlayer;
        string hostName = host.playerName;
        string hostKey = host.GetPersistentId();
        string guestKey = guest.GetPersistentId();
        var gear = (Dictionary<string, List<Item>>)Map(typeof(PlayerCheckpoint), "_gear");
        bool hadHost = gear.TryGetValue(hostKey, out var hostGear);
        bool hadGuest = gear.TryGetValue(guestKey, out var guestGear);
        var testItem = Utils.Create("bandage", host.pos, 0f).GetComponent<Item>();
        try {
            testItem.transform.SetParent(host.body.transform, true);
            var candidate = new List<Item> { testItem };
            gear[guestKey] = candidate;
            PlayerCheckpoint.ReclaimGear(guest.playerId);
            Check(candidate.Count == 0 && testItem.transform.parent == host.body.transform,
                "real item on a different player's body stays with that player");

            candidate.Add(testItem);
            host.playerName = "";
            PlayerCheckpoint.ReclaimGear(guest.playerId);
            Check(candidate.Count == 0 && testItem.transform.parent == host.body.transform,
                "real item stays on its owner when that body's persistent key is unknown");
            host.playerName = hostName;

            var hostBody = host.netBody;
            var guestBody = guest.netBody;
            hostBody.SetPlayer(null);
            guestBody.SetPlayer(null);
            try {
                hostBody.SetPlayer(guest);
                guestBody.SetPlayer(host);
                gear[hostKey] = new List<Item> { testItem };
                PlayerCheckpoint.ReclaimGear(host.playerId);
                Check(testItem.transform.parent == hostBody.body.transform && gear[hostKey].Count == 0,
                    "after SetPlayer transfers body control, old owner's queued gear cannot follow them");
            } finally {
                hostBody.SetPlayer(null);
                guestBody.SetPlayer(null);
                hostBody.SetPlayer(host);
                guestBody.SetPlayer(guest);
            }

            gear[hostKey] = new List<Item>();
            ScavPlayer.ClientIdToPlayerDict.Remove(guest.playerId);
            PlayerCheckpoint.ForgetGear(guest);
            Check(!gear.ContainsKey(guestKey) && gear.ContainsKey(hostKey),
                "ForgetGear removes only the explicit player's key with no roster entry");
        } finally {
            host.playerName = hostName;
            ScavPlayer.ClientIdToPlayerDict[guest.playerId] = guest;
            if (hadHost) gear[hostKey] = hostGear;
            else gear.Remove(hostKey);
            if (hadGuest) gear[guestKey] = guestGear;
            else gear.Remove(guestKey);
            UnityEngine.Object.Destroy(testItem.gameObject);
        }
    }

    internal static void CheckReplacement(ScavPlayer player) {
        if (!Enabled) return;
        var replacement = player.BasePlayer.serverNetPlayer;
        Check(seeded && beforeRecycle && afterRecycle, "real disconnect ran the instrumented cleanup path");
        Check(replacement.Id == oldSession.Id && !ReferenceEquals(oldSession, replacement) &&
            player.playerName == "FRIEND1", $"different identity reused LES id={replacement.Id}");
        ushort id = replacement.Id;
        var armed = Map(typeof(FallCatch), "armedUntil");
        armed[id] = float.MaxValue;
        Net.RemoveServerPlayer(oldSession);
        Check(armed.Contains(id) && ReferenceEquals(Net.ServerEntityManager.GetPlayer(replacement.Id), replacement),
            "late removal of the original session left the replacement and its state intact");
        armed.Remove(id);
    }

    [HarmonyPatch(typeof(Net), nameof(Net.RemoveServerPlayer))]
    static class SeedRemoval {
        static bool Prepare() => Enabled;

        static void Prefix(NetPlayer player) {
            if (seeded || !ReferenceEquals(oldSession, player) || player == null)
                return;
            seeded = true;
            foreach (var (map, key) in State(player.Id)) {
                var valueType = map.GetType().GetGenericArguments()[1];
                map[key] = valueType.IsValueType ? Activator.CreateInstance(valueType) : null;
            }
            Map(typeof(CrystalSync), "PendingState")[(knetid)player.Id] = new List<CrystalSync>();
            if (!List("Pending").Contains(player.Id)) List("Pending").Add(player.Id);
            if (!List("GearWatch").Contains(player.Id)) List("GearWatch").Add(player.Id);
            List("Sent").Add(departing);
        }
    }

    [HarmonyPatch(typeof(ServerEntityManager), nameof(ServerEntityManager.RemovePlayer), typeof(NetPlayer))]
    static class ObserveRemoval {
        static bool Prepare() => Enabled;

        static void Prefix(ServerEntityManager __instance, NetPlayer __0) {
            if (!ReferenceEquals(oldSession, __0) || __0 == null)
                return;
            beforeRecycle = true;
            Check(ReferenceEquals(__instance.GetPlayer(__0.Id), __0), "LES still owns the ID at the cleanup boundary");
            foreach (var (map, key) in State(__0.Id))
                Check(!map.Contains(key), $"key={key} cleared from {map.GetType().GetGenericArguments()[1].Name} state");
            Check(!List("Pending").Contains(__0.Id) && !List("GearWatch").Contains(__0.Id) && !List("Sent").Contains(departing),
                "pending baseline and gear watcher removed before LES recycles the ID");
        }

        static void Postfix(NetPlayer __0) {
            if (!ReferenceEquals(oldSession, __0) || __0 == null)
                return;
            afterRecycle = true;
            Check(departing != null, "Unity player still exists immediately after LES removal");
            AccessTools.Method(typeof(FixRejoinBaseline), "Queue").Invoke(null, new object[] { departing });
            Check(!List("Pending").Contains(__0.Id), "late callback from the old Unity player cannot enqueue a baseline");
        }
    }
}
#endif

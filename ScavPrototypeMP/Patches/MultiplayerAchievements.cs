#if FULLGAME
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

// The names are the Steam IDs. Wire values are append-only.
internal enum MPAchievement : byte {
    EXPRESSROUTE = 1,
    HEAVYMETAL,
    ROUNDANDROUNDWEGO,
    MINDWIPE,
    WHATHAVEIDONE,
    CONSEQUENCES,
    TISBUTASCRATCH,
    AINTTHATAKICKTOTHEHEAD,
    CENTEROFATTENTION,
    REALSUCKUP,
    DEADMANWALKING,
    ITREFUSED,
}

internal static class MultiplayerAchievements {
    internal const float TraderReputationThreshold = 199.5f;
    static readonly HashSet<string> RoutedIds = new(Enum.GetNames(typeof(MPAchievement)), StringComparer.Ordinal);
    static readonly ConditionalWeakTable<ScavPlayer, HashSet<MPAchievement>> Relayed = new();
    static string localAward;

    internal static bool IsRouted(string id) => RoutedIds.Contains(id);
    internal static bool IsLocalAward(string id) => localAward == id && !SteamManager.disableAchievements;
    internal static bool ServerCanAward => Net.IsRunning && Net.IsServer &&
        !SteamManager.disableAchievements && !Util.IsTutorialWorld();

    internal static bool TryGetOwner(Body body, out ScavPlayer owner) {
        owner = null;
        return body != null && ScavPlayer.BodyToPlayerDict.TryGetValue(body, out owner) &&
            owner != null && owner.body == body &&
            ScavPlayer.TryGetPlayerFromClientId(owner.playerId, out var connected) && connected == owner;
    }

    internal static void ServerAward(Body body, MPAchievement achievement) {
        if (!ServerCanAward || !TryGetOwner(body, out var owner)) return;
        if (owner.IsLocal) {
            UnlockLocal(achievement);
            return;
        }
        var relayed = Relayed.GetOrCreateValue(owner);
        if (relayed.Contains(achievement)) return;
        var writer = Net.CreateWriter(PortMsgId.CLIENT_UnlockAchievement);
        writer.Put((byte)achievement);
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, owner);
        relayed.Add(achievement);
    }

    internal static void TraderReputationChanged(Body actor, float before, float after) {
        if (before < TraderReputationThreshold && after >= TraderReputationThreshold)
            ServerAward(actor, MPAchievement.REALSUCKUP);
    }

    [ClientReceiver((ushort)PortMsgId.CLIENT_UnlockAchievement)]
    static void ClientUnlock(knetid _, NetDataReader reader) {
        if (!Net.IsRunning || !Net.IsClient || reader.AvailableBytes != sizeof(byte)) return;
        var achievement = (MPAchievement)reader.GetByte();
        if (Enum.IsDefined(typeof(MPAchievement), achievement)) UnlockLocal(achievement);
    }

    static void UnlockLocal(MPAchievement achievement) {
        if (SteamManager.disableAchievements) return;
        var previous = localAward;
        localAward = achievement.ToString();
        try {
            SteamManager.TryUnlockAchievement(localAward);
        } finally {
            localAward = previous;
        }
    }

    internal static void FromVanilla(string id, bool force, Body actor) {
        if (!Net.IsRunning) SteamManager.TryUnlockAchievement(id, force);
        else if (Enum.TryParse(id, out MPAchievement achievement)) ServerAward(actor, achievement);
    }

    internal static void FromVanillaDelayed(PlayerCamera camera, float seconds, string id, Body actor) {
        if (!Net.IsRunning) camera.DoAchievementDelayed(seconds, id);
        else if (Enum.TryParse(id, out MPAchievement achievement)) TrackSurvival(actor, achievement, seconds);
    }

    internal static void TrackSurvival(Body body, MPAchievement achievement, float seconds = 600f) {
        if (!ServerCanAward || !TryGetOwner(body, out var owner) || !body.alive) return;
        if (!body.TryGetComponent(out AchievementSurvival tracker))
            tracker = body.gameObject.AddComponent<AchievementSurvival>();
        tracker.Begin(body, owner, achievement, seconds);
    }
}

internal sealed class AchievementSurvival : MonoBehaviour {
    Body body;
    ScavPlayer owner;
    float elderBite;
    float headshot;

    internal void Begin(Body injured, ScavPlayer player, MPAchievement achievement, float seconds) {
        body = injured;
        owner = player;
        if (achievement == MPAchievement.TISBUTASCRATCH && elderBite <= 0f) elderBite = seconds;
        if (achievement == MPAchievement.AINTTHATAKICKTOTHEHEAD && headshot <= 0f) headshot = seconds;
        enabled = true;
    }

    void Update() {
        if (!MultiplayerAchievements.ServerCanAward || body == null || !body.alive || owner == null || owner.body != body) {
            elderBite = headshot = 0f;
        } else {
            Advance(ref elderBite, MPAchievement.TISBUTASCRATCH);
            Advance(ref headshot, MPAchievement.AINTTHATAKICKTOTHEHEAD);
        }
        if (elderBite <= 0f && headshot <= 0f) enabled = false;
    }

    void Advance(ref float time, MPAchievement achievement) {
        if (time <= 0f) return;
        time -= Time.deltaTime;
        if (time <= 0f) MultiplayerAchievements.ServerAward(body, achievement);
    }
}
#endif

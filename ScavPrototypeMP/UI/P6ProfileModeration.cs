#if FULLGAME
using LiteNetLib;
using LiteNetLib.Utils;
using System;
using System.Linq;

namespace Together.UI.P6;

internal static class P6ProfileModeration {
    const string Channel = "together.p6.profile-moderation.v1";
    internal enum ActionKind : byte { BanAccess, Report, Ban }
    internal enum Result : byte { Denied, Available, Reported, Banned, Invalid, RateLimited, Failed }

    static uint serial, pending;
    static object requestTransport;
    static Action<Result> completion;

    internal static bool IsCurrent(ScavPlayer player) =>
        player != null && ScavPlayer.TryGetPlayerFromClientId(player.playerId, out var current) &&
        ReferenceEquals(current, player);

    internal static void Request(ActionKind kind, ScavPlayer target, string reason, Action<Result> complete) {
        ScavPlayer actor = ScavPlayer.LocalPlayer;
        string identity = TrustList.IdFor(target);
        if (!Net.IsConnected || actor == null || !IsCurrent(target) || actor == target || identity == null) {
            complete(Result.Invalid);
            return;
        }
        if (Net.IsServer) {
            complete(Handle(actor, target, kind, reason));
            return;
        }
        if (!Net.IsClient) {
            complete(Result.Denied);
            return;
        }
        pending = ++serial;
        completion = complete;
        requestTransport = Net.Transport;
        var writer = Multiplayer.CreateNamedWriter(Channel);
        writer.Put(pending);
        writer.Put((byte)kind);
        writer.Put(target.playerId.id);
        writer.Put(identity);
        writer.Put(Clean(reason, 120));
        Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
    }

    static Result Handle(ScavPlayer actor, ScavPlayer target, ActionKind kind, string reason) {
        if (!Net.IsServer || !IsCurrent(actor) || !IsCurrent(target) || actor == target)
            return Result.Invalid;

        bool canBan = Net.IsRunningSteam && target.SteamId != 0 && !target.IsLocal &&
            GlobalBanList.CanManage(actor) && !LobbyAuthorityState.IsFrozen;
        if (kind == ActionKind.BanAccess)
            return canBan ? Result.Available : Result.Denied;
        if (kind == ActionKind.Ban && !canBan)
            return Result.Denied;

        reason = Clean(reason, 120);
        if (string.IsNullOrEmpty(reason))
            return Result.Invalid;
        string cooldown = kind == ActionKind.Report ? "p6-profile-report" : "p6-profile-ban";
        if (actor.ServerPlayerState == null || !actor.ServerPlayerState.Cooldown(cooldown, kind == ActionKind.Report ? 10f : 1f))
            return Result.RateLimited;

        if (kind == ActionKind.Ban)
            return GlobalBanList.Add(actor, target.SteamId, target.playerName, new GlobalBanList.BanReason(reason))
                ? Result.Banned : Result.Failed;
        if (kind != ActionKind.Report)
            return Result.Invalid;

        string report = $"[Player report] {Clean(actor.playerName, 48)} ({TrustList.IdFor(actor)}) -> " +
            $"{Clean(target.playerName, 48)} ({TrustList.IdFor(target)}): {reason}";
        Plugin.Logger.LogWarning(report);
        var recipients = ScavPlayer.AllPlayers.Where(p => p != null && GlobalBanList.CanManage(p))
            .Select(p => p.playerId).ToArray();
        Con.Server_SendConsoleLog(report, recipients);
        return Result.Reported;
    }

    static string Clean(string text, int limit) => string.IsNullOrWhiteSpace(text) ? "" :
        new string(text.Where(c => !char.IsControl(c) && c != '<' && c != '>').Take(limit).ToArray()).Trim();

    static void OnServer(ScavPlayer actor, NetDataReader reader) {
        if (!Net.IsServer || actor == null || reader.AvailableBytes is < 11 or > 1024)
            return;
        uint token = reader.GetUInt();
        var kind = (ActionKind)reader.GetByte();
        var targetId = new knetid(reader.GetUShort());
        string identity = reader.GetString(200);
        string reason = reader.GetString(120);
        if (!reader.EndOfData || kind > ActionKind.Ban)
            return;
        Result result = Result.Invalid;
        if (ScavPlayer.TryGetPlayerFromClientId(targetId, out var target) &&
            !string.IsNullOrEmpty(identity) && identity == TrustList.IdFor(target))
            result = Handle(actor, target, kind, reason);
        var response = Multiplayer.CreateNamedWriter(Channel);
        response.Put(token);
        response.Put((byte)result);
        Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, response, actor.playerId);
    }

    static void OnClient(NetDataReader reader) {
        if (Net.IsServer || reader.AvailableBytes != 5)
            return;
        uint token = reader.GetUInt();
        var result = (Result)reader.GetByte();
        if (token != pending || result > Result.Failed || !ReferenceEquals(requestTransport, Net.Transport))
            return;
        Action<Result> callback = completion;
        completion = null;
        requestTransport = null;
        callback?.Invoke(result);
    }

    [CTPostInit]
    static void Init() {
        Multiplayer.RegisterCustomServerReceiver(Channel, OnServer);
        Multiplayer.RegisterCustomClientReceiver(Channel, OnClient);
        ScavPlayer.OnPlayerLeft += player => {
            if (player.IsLocal) {
                completion = null;
                requestTransport = null;
            }
        };
    }
}
#endif

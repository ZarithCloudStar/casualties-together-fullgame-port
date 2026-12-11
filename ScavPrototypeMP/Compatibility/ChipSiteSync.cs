using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

internal sealed class ChipSiteSync : CasualtiesTogetherSingleton {
#if FULLGAME
    const string MessageName = "TogetherChipSite";
    const int Protocol = 2;
    WorldGeneration world;
    object session;
    string token;
    int layer;
    float nextRequest;
    uint request, firstRequest, acceptedRequest;
    Vector2? site;

    void Awake() {
        Multiplayer.RegisterCustomClientReceiver(MessageName, ClientMessage);
        Multiplayer.RegisterCustomServerReceiver(MessageName, ServerMessage);
    }

    static bool Matches(WorldGeneration world, string token, int layer) =>
        world != null && !string.IsNullOrEmpty(token) &&
        token == WorldSnapshotTransfer.Token && layer == world.biomeDepth;

    void Update() {
        var current = WorldGeneration.world;
        if (current == null || !Net.IsRunning) {
            if (session != null) SetIndicator(null);
            world = null;
            session = null;
            site = null;
            return;
        }
        var currentSession = WorldSnapshotTransfer.Session;
        if (world != current || !ReferenceEquals(session, currentSession) ||
            token != WorldSnapshotTransfer.Token || layer != current.biomeDepth) {
            world = current;
            session = currentSession;
            token = WorldSnapshotTransfer.Token;
            layer = current.biomeDepth;
            site = null;
            nextRequest = 0f;
            acceptedRequest = request;
            firstRequest = request + 1;
        }
        if (Net.IsServer) {
            SetIndicator(HostSite(current));
        } else {
            SetIndicator(site);
            if (session == null || !Util.IsWorldGenerated() || !Matches(world, token, layer) ||
                WorldSnapshotTransfer.AwaitingMode || Time.unscaledTime < nextRequest)
                return;
            nextRequest = Time.unscaledTime + 1f;
            var writer = Multiplayer.CreateNamedWriter(MessageName);
            writer.Put(Protocol); writer.Put(token); writer.Put(layer); writer.Put(++request);
            Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
        }
    }

    static void SetIndicator(Vector2? position) {
        var camera = PlayerCamera.main;
        if (camera != null && camera.chipHeight != position)
            camera.chipHeight = position;
    }

    internal static bool IsSiteItem(WorldGeneration world, GameObject item) =>
        world != null && world.chip != null && world.chip.gameObject == item &&
        world.chip.parent == null && world.chip.GetComponent<ItemLock>() != null;

    internal static void RestoreSite(WorldGeneration world, GameObject go) {
        if (!go.TryGetComponent<ItemLock>(out _)) go.AddComponent<ItemLock>();
        world.chip = go.transform;
    }

    static Vector2? HostSite(WorldGeneration world) {
        if (!world.isMercRun || world.chip == null || !IsSiteItem(world, world.chip.gameObject))
            return null;
        return world.chip.position;
    }

    static void ServerMessage(ScavPlayer player, NetDataReader reader) {
        if (!Net.IsServer || player == null) return;
        try {
            if (reader.GetInt() != Protocol) return;
            string token = reader.GetString(32);
            int layer = reader.GetInt();
            uint request = reader.GetUInt();
            var world = WorldGeneration.world;
            if (!Matches(world, token, layer) || !Util.IsWorldGenerated()) return;

            var position = HostSite(world);
            var writer = Multiplayer.CreateNamedWriter(MessageName);
            writer.Put(Protocol); writer.Put(token); writer.Put(layer); writer.Put(request);
            writer.Put(position.HasValue);
            if (position.HasValue) { writer.Put(position.Value.x); writer.Put(position.Value.y); }
            Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, player.playerId);
        } catch (System.Exception e) {
            log.warn("[chip-site] host reply failed: " + e.Message);
        }
    }

    void ClientMessage(NetDataReader reader) {
        if (!Net.IsClient || WorldSnapshotTransfer.AwaitingMode || !Util.IsWorldGenerated()) return;
        try {
            if (reader.GetInt() != Protocol) return;
            string replyToken = reader.GetString(32);
            int replyLayer = reader.GetInt();
            uint replyRequest = reader.GetUInt();
            if (replyRequest < firstRequest || replyRequest > request || replyRequest <= acceptedRequest ||
                replyToken != token || replyLayer != layer ||
                world != WorldGeneration.world || !ReferenceEquals(session, WorldSnapshotTransfer.Session) ||
                !Matches(world, replyToken, replyLayer))
                return;
            Vector2? next = null;
            if (reader.GetBool()) {
                var pos = new Vector2(reader.GetFloat(), reader.GetFloat());
                if (float.IsNaN(pos.x) || float.IsInfinity(pos.x) || float.IsNaN(pos.y) || float.IsInfinity(pos.y))
                    return;
                next = pos;
            }
            if (site != next)
                log.l($"[chip-site] token={token} layer={layer} site={next}");
            acceptedRequest = replyRequest;
            site = next;
            SetIndicator(site);
        } catch (System.Exception e) {
            log.warn("[chip-site] client reply failed: " + e.Message);
        }
    }
#endif
}

#if FULLGAME
[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.SetChipIndicatorPos))]
static class PlayerCamera_SetChipIndicatorPos_MultiplayerPatch {
    static bool Prefix() => !Net.IsClient;
}
#endif

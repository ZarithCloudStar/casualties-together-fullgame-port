using System.Reflection;
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

// Host-authoritative position of the chip site that WorldGeneration.WorldPlaceChip()
// spawns. The position comes from UnityEngine.Random during generation, and the
// client is free to skip/reorder generation phases (snapshot restore, late join),
// so a client can end up announcing the chip at a different depth than the host -
// bug report 16: "fourth layer, host and client show a different chip depth".
// The host owns the synced chip item, so publish its position and make the client
// use it for the depth-meter indicator and the NanoTechScanner line.
internal sealed class ChipSiteSync : CasualtiesTogetherSingleton {
    const string MessageName = "TogetherChipSite";
    const int Protocol = 1;
    enum Message : byte { Request = 1, Response = 2 }

    static readonly FieldInfo chipField = AccessTools.Field(typeof(WorldGeneration), "chip");
    static bool hasSite;
    static Vector2 site;
    static WorldGeneration siteWorld;
    static float nextRequest;
    static bool logged;

    void Awake() {
        Multiplayer.RegisterCustomClientReceiver(MessageName, ClientMessage);
        Multiplayer.RegisterCustomServerReceiver(MessageName, ServerMessage);
    }

    void Update() {
        if (!Net.IsRunning) {
            hasSite = false;
            siteWorld = null;
            logged = false;
            return;
        }
        var world = WorldGeneration.world;
        if (world == null || !Util.IsWorldGenerated())
            return;
        if (!ReferenceEquals(world, siteWorld)) {
            siteWorld = world;
            hasSite = false;
            logged = false;
            nextRequest = 0f;
        }
        if (Net.IsServer) {
            if (hasSite)
                return;
            var chip = chipField != null ? chipField.GetValue(world) as Transform : null;
            if (chip == null)
                return;
            hasSite = true;
            site = chip.position;
            log.l($"[chip-site] host chip={site.x:F1},{site.y:F1} layer={world.biomeDepth} merc={world.isMercRun} depth={Depth(world, site):F1}");
            return;
        }
        if (!hasSite) {
            if (Time.unscaledTime >= nextRequest) {
                nextRequest = Time.unscaledTime + 2f;
                Request();
            }
            return;
        }
        if (!world.isMercRun)
            return;
        var camera = PlayerCamera.main;
        if (camera == null)
            return;
        if (!camera.chipHeight.HasValue || Vector2.Distance(camera.chipHeight.Value, site) > 0.01f) {
            camera.SetChipIndicatorPos(site);
            if (!logged) {
                logged = true;
                log.l($"[chip-site] client adopted host chip={site.x:F1},{site.y:F1} layer={world.biomeDepth} depth={Depth(world, site):F1}");
            }
        }
    }

    static void Request() {
        var writer = Multiplayer.CreateNamedWriter(MessageName);
        writer.Put(Protocol);
        writer.Put((byte)Message.Request);
        Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
    }

    static void ServerMessage(ScavPlayer player, NetDataReader reader) {
        try {
            if (reader.GetInt() != Protocol || (Message)reader.GetByte() != Message.Request)
                return;
            if (!Net.IsServer || player == null)
                return;
            var writer = Multiplayer.CreateNamedWriter(MessageName);
            writer.Put(Protocol);
            writer.Put((byte)Message.Response);
            writer.Put(hasSite);
            writer.Put(site.x);
            writer.Put(site.y);
            writer.Put(WorldGeneration.world != null && WorldGeneration.world.isMercRun);
            Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, player.playerId);
        } catch (System.Exception e) {
            log.warn("[chip-site] host reply failed: " + e.Message);
        }
    }

    static void ClientMessage(NetDataReader reader) {
        try {
            if (reader.GetInt() != Protocol || (Message)reader.GetByte() != Message.Response)
                return;
            bool exists = reader.GetBool();
            float x = reader.GetFloat();
            float y = reader.GetFloat();
            bool merc = reader.GetBool();
            if (!exists || float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y))
                return;
            var world = WorldGeneration.world;
            if (world == null)
                return;
            var local = PlayerCamera.main != null ? PlayerCamera.main.chipHeight : null;
            hasSite = true;
            site = new Vector2(x, y);
            string localText = local.HasValue ? $"{local.Value.x:F1},{local.Value.y:F1}" : "none";
            log.l($"[chip-site] host chip={site.x:F1},{site.y:F1} merc={merc} layer={world.biomeDepth} local={localText} hostDepth={Depth(world, site):F1} totalTraveled={world.totalTraveled} halfHeight={world.halfHeight}");
            if (merc && PlayerCamera.main != null)
                PlayerCamera.main.SetChipIndicatorPos(site);
        } catch (System.Exception e) {
            log.warn("[chip-site] client reply failed: " + e.Message);
        }
    }

    // Same depth formula as WorldGeneration.TotalDepthString()/NanoTechScanner.
    internal static float Depth(WorldGeneration world, Vector2 pos) {
        if (world == null)
            return 0f;
        return (float)world.totalTraveled + ((float)world.halfHeight - pos.y) * 0.3f;
    }
}

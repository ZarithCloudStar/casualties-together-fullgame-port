#if FULLGAME
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Together;

// A named pair belongs to the current world. Guests receive visuals and the
// host moves players through the existing authoritative teleport path.
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Update))]
internal static class TpDoors {
    const string StateMessage = "together.tpdoors.v1";
    const string RequestMessage = StateMessage + ".request";
    internal const string SaveKey = "TPDOORS";
    const int MaxDoors = 64;
    const float Radius = 1.15f;

    sealed class Door {
        public string name;
        public float x, y;
        public byte kind;
        internal Vector2 Position => new(x, y);
        internal GameObject Visual;
    }

    static readonly List<Door> doors = new();
    static readonly Dictionary<Body, Door> held = new();
    static WorldGeneration world;
    static object session;
    static string token;
    static WorldGeneration loadWorld;
    static List<Door> pending;
    static float nextRequest;
    static bool received;

    [CTPostInit]
    static void Init() {
        Multiplayer.RegisterCustomServerReceiver(RequestMessage, OnRequest);
        Multiplayer.RegisterCustomClientReceiver(StateMessage, OnState);
        Multiplayer.OnSceneChangeOrWorldStartGenerate += Reset;
        Con.RegisterCommand_LocalOnly(new Command("tpdoor", "MP host - place a surgery teleport door at your position", a => Place(a, 0), null, ("name", "pair name")));
        Con.RegisterCommand_LocalOnly(new Command("tpdoor2", "MP host - place a rebuilder teleport door at your position", a => Place(a, 1), null, ("name", "pair name")));
        Con.RegisterCommand_LocalOnly(new Command("tpdoordelete", "MP host - remove the named teleport doors", Delete, null, ("name", "pair name")));
        Con.RegisterCommand_LocalOnly(new Command("tpdoorlist", "MP host - list teleport doors", _ => {
            RequireHost(false);
            Con.con.LogToConsole(doors.Count == 0 ? "No teleport doors." : string.Join("\n", doors.Select(d => $"{d.name} ({d.x:F1}, {d.y:F1})")));
        }, null));
    }

    static void RequireHost(bool edit) {
        if (!Net.IsRunning || !Net.IsServer || ScavPlayer.LocalPlayer == null ||
            Con.GetCommandCallerPlayer() != ScavPlayer.LocalPlayer || !Util.IsWorldGenerated())
            throw new InvalidOperationException("Teleport door commands require the local host in a generated world.");
        if (edit)
            Con.ConFailIfCheatsDisabled();
        EnsureContext(WorldGeneration.world);
    }

    static void Place(string[] args, byte kind) {
        RequireHost(true);
        Con.con.CheckArgumentCount(args, 1);
        Body body = ScavPlayer.LocalPlayer.body;
        if (body == null || !body.alive)
            return;
        Vector2 pos = body.transform.position;
        var door = new Door { name = args[1], x = pos.x, y = pos.y, kind = kind };
        if (!CanAdd(door, doors))
            throw new InvalidOperationException("Use a 1–24 character name (A–Z, 0–9, _ or -). Each pair needs two distinct positions. The world supports 64 doors.");
        if (!Spawn(door))
            throw new InvalidOperationException("The teleport door art is unavailable.");
        Broadcast();
    }

    static void Delete(string[] args) {
        RequireHost(true);
        Con.con.CheckArgumentCount(args, 1);
        foreach (Door door in doors.Where(d => SameName(d.name, args[1])).ToArray()) {
            foreach (Body body in held.Where(p => p.Value == door).Select(p => p.Key).ToArray())
                held.Remove(body);
            UnityEngine.Object.Destroy(door.Visual);
            doors.Remove(door);
        }
        Broadcast();
    }

    static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool CanAdd(Door door, List<Door> list) {
        if (list.Count >= MaxDoors || door?.name == null || door.name.Length is < 1 or > 24 ||
            door.kind > 1 || !Util.IsFinite(door.Position) ||
            door.name.Any(c => c is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-')))
            return false;
        return list.Count(d => SameName(d.name, door.name)) < 2 &&
            list.All(d => Vector2.Distance(d.Position, door.Position) > 2 * Radius);
    }

    static bool Spawn(Door door) {
        GameObject lab = Resources.Load<GameObject>("Special/EndLab") ?? Resources.Load<GameObject>("EndLab");
        GameObject root = new("TpDoor " + door.name);
        root.transform.SetParent(world.transform, false);
        root.transform.position = door.Position;
        if (door.kind == 0) {
            GameObject prefab = Resources.Load<GameObject>("surgerydoor") ?? Resources.Load<GameObject>("Special/surgerydoor");
            Transform source = prefab != null ? prefab.transform : lab?.GetComponentInChildren<EndLabScript>(true)?.surgeryDoor?.transform;
            if (source == null && lab != null)
                source = Array.Find(lab.GetComponentsInChildren<Transform>(true), t => SameName(t.name, "surgerydoor"));
            if (source != null)
                CopySprites(source, root.transform, Vector3.zero);
        } else if (lab != null) {
            foreach (Transform piece in lab.GetComponentsInChildren<Transform>(true)) {
                if (piece.localPosition.y < 200f)
                    continue;
                if (piece.name == "tutorialDoorFrame")
                    CopySprites(piece, root.transform, Vector3.zero);
                else if (piece.name == "tutorialDoorMain")
                    CopySprites(piece, root.transform, new Vector3(0.4f, 0f, 0f));
            }
        }
        if (root.transform.childCount == 0) {
            UnityEngine.Object.Destroy(root);
            return false;
        }
        door.Visual = root;
        doors.Add(door);
        return true;
    }

    static void CopySprites(Transform source, Transform target, Vector3 offset) {
        foreach (SpriteRenderer original in source.GetComponentsInChildren<SpriteRenderer>(true)) {
            if (original.sprite == null || !original.enabled)
                continue;
            var sprite = new GameObject(original.name).AddComponent<SpriteRenderer>();
            sprite.transform.SetParent(target, false);
            sprite.transform.localPosition = offset + source.InverseTransformPoint(original.transform.position);
            sprite.transform.localRotation = Quaternion.Inverse(source.rotation) * original.transform.rotation;
            sprite.transform.localScale = original.transform.lossyScale;
            sprite.sprite = original.sprite;
            sprite.color = original.color;
            sprite.sortingLayerID = original.sortingLayerID;
            sprite.sortingOrder = original.sortingOrder;
            sprite.flipX = original.flipX;
            sprite.flipY = original.flipY;
        }
    }

    internal static object Capture() =>
        world == WorldGeneration.world && ReferenceEquals(session, WorldSnapshotTransfer.Session) &&
        token == WorldSnapshotTransfer.Token ? doors.ToArray() : Array.Empty<Door>();

    internal static void QueueLoad(WorldGeneration loading, JToken data) {
        loadWorld = loading;
        pending = new List<Door>();
        if (data is not JArray rows || rows.Count > MaxDoors)
            return;
        foreach (JToken row in rows) {
            try {
                Door door = row.ToObject<Door>();
                if (CanAdd(door, pending))
                    pending.Add(door);
            } catch (Exception e) when (e is Newtonsoft.Json.JsonException or FormatException or OverflowException or ArgumentException) {
                log.warn($"Invalid saved teleport door: {e.Message}");
            }
        }
    }

    static void ClearDoors() {
        foreach (Door door in doors)
            UnityEngine.Object.Destroy(door.Visual);
        doors.Clear();
        held.Clear();
    }

    static void Reset() {
        ClearDoors();
        world = null;
        session = null;
        token = null;
        loadWorld = null;
        pending = null;
    }

    static void EnsureContext(WorldGeneration current) {
        if (world == current && ReferenceEquals(session, WorldSnapshotTransfer.Session) &&
            token == WorldSnapshotTransfer.Token)
            return;
        ClearDoors();
        world = current;
        session = WorldSnapshotTransfer.Session;
        token = WorldSnapshotTransfer.Token;
        received = false;
        nextRequest = 0f;
    }

    static void Postfix(WorldGeneration __instance) {
        if (!Net.IsRunning || !Util.IsWorldGenerated() || __instance != WorldGeneration.world)
            return;
        EnsureContext(__instance);
        if (Net.IsClient) {
            if (!received && !string.IsNullOrEmpty(token) && Time.unscaledTime >= nextRequest) {
                nextRequest = Time.unscaledTime + 3f;
                var writer = Multiplayer.CreateNamedWriter(RequestMessage);
                writer.Put(token);
                Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
            }
            return;
        }

        if (loadWorld == world && pending != null) {
            foreach (Door door in pending) {
                if (!Spawn(door))
                    log.warn($"Could not restore teleport door '{door.name}': door art unavailable.");
            }
            loadWorld = null;
            pending = null;
            Broadcast();
        }
        if (doors.Count == 0)
            return;
        if (world.cutsceneActive || UIManager.IsServerGameplayPaused)
            return;
        foreach (Body body in held.Keys.Where(b => b == null || !b.alive || !ScavPlayer.BodyToPlayerDict.ContainsKey(b)).ToArray())
            held.Remove(body);
        foreach (ScavPlayer player in ScavPlayer.AllPlayers) {
            Body body = player?.body;
            if (body == null || !body.alive || (!player.IsLocal && !player.ServerPlayerState.is_loaded_in))
                continue;
            Vector2 at = body.transform.position;
            if (held.TryGetValue(body, out Door stay)) {
                if (stay.Visual != null && Vector2.Distance(at, stay.Position) <= Radius)
                    continue;
                held.Remove(body);
            }
            Door from = doors.Find(d => Vector2.Distance(at, d.Position) <= Radius);
            Door to = from == null ? null : doors.Find(d => d != from && SameName(d.name, from.name));
            if (to == null)
                continue;
            held[body] = to;
            player.Server_TeleportCharacter(to.Position);
            if (body.rb != null) {
                body.rb.velocity = Vector2.zero;
                body.rb.angularVelocity = 0f;
            }
        }
    }

    static NetDataWriter Snapshot() {
        var writer = Multiplayer.CreateNamedWriter(StateMessage);
        writer.Put(token);
        writer.Put((byte)doors.Count);
        foreach (Door door in doors) {
            writer.Put(door.name);
            writer.Put(door.x);
            writer.Put(door.y);
            writer.Put(door.kind);
        }
        return writer;
    }

    static void Broadcast() {
        if (!string.IsNullOrEmpty(token))
            Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, Snapshot(), ServerMain.AllClientIdsExceptHost);
    }

    static void OnRequest(ScavPlayer player, NetDataReader reader) {
        if (Net.IsServer && player != null && Util.IsWorldGenerated() && world == WorldGeneration.world &&
            ReferenceEquals(session, WorldSnapshotTransfer.Session) && !string.IsNullOrEmpty(token) &&
            token == WorldSnapshotTransfer.Token && reader.TryGetString(out string requested) && requested == token)
            Net.Server_SendTo(DeliveryMethod.ReliableOrdered, Snapshot(), player);
    }

    static void OnState(NetDataReader reader) {
        if (!Net.IsClient || !Util.IsWorldGenerated())
            return;
        EnsureContext(WorldGeneration.world);
        if (string.IsNullOrEmpty(token) || reader.GetString(32) != token)
            return;
        int count = reader.GetByte();
        if (count > MaxDoors)
            return;
        var incoming = new List<Door>(count);
        for (int i = 0; i < count; i++) {
            var door = new Door { name = reader.GetString(24), x = reader.GetFloat(), y = reader.GetFloat(), kind = reader.GetByte() };
            if (!CanAdd(door, incoming))
                return;
            incoming.Add(door);
        }
        ClearDoors();
        foreach (Door door in incoming)
            Spawn(door);
        received = true;
    }
}
#endif

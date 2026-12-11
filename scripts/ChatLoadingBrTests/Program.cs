using System;
using System.Collections.Generic;
using System.Text;
using CasualtiesMultiplayerAPI;
using Together;

static class Program {
    static int checks;

    static void Check(bool condition, string name) {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
        Console.WriteLine("PASS " + name);
    }

    static void Main() {
        Check(RoomChat.Channel(false, false, false, false) == ChatChannel.Hidden, "offline title and single-player loading hide chat");
        Check(RoomChat.Channel(false, false, false, true) == ChatChannel.Lobby, "Steam lobby chat does not require P2P");
        Check(RoomChat.Channel(false, false, true, false) == ChatChannel.Hidden, "no Steam lobby hides chat");
        Check(RoomChat.Channel(false, true, true, true) == ChatChannel.World, "world chat uses the existing multiplayer channel");
        Check(RoomChat.Channel(true, false, true, true) == ChatChannel.Hidden &&
            RoomChat.Channel(true, true, true, true) == ChatChannel.Hidden, "load blocks chat in menu and world");
        Check(!RoomChat.TryEncode(0, "hello", out var unsent) && unsent == null, "no lobby cannot produce a send packet");
        const string message = "大厅聊天 🧪";
        Check(RoomChat.TryEncode(123, message, out var bytes) &&
            RoomChat.TryDecode(bytes, bytes.Length, out var decoded) && decoded == message, "Steam lobby UTF-8 round trip");
        Check(RoomChat.TryEncode(123, "KICK:123", out var plain) &&
            RoomChat.TryDecode(plain, plain.Length, out var text) && text == "KICK:123", "chat is namespaced away from lobby control");
        var kick = Encoding.UTF8.GetBytes("KICK:123");
        Check(!RoomChat.TryDecode(kick, kick.Length, out _), "legacy control messages never enter chat history");
        Check(!RoomChat.TryDecode(bytes, bytes.Length - 1, out _), "truncated UTF-8 is rejected");
        Check(!RoomChat.TryEncode(123, new string('x', 151), out _), "oversized lobby chat is rejected");

        var solid = new HashSet<(int, int)> { (5, 2) };
        var wet = new HashSet<(int, int)>();
        bool Solid(int x, int y) => solid.Contains((x, y));
        bool Wet(int x, int y) => wet.Contains((x, y));
        bool Clear(float left = 4.5f, float right = 6.5f, float bottom = 3.08f, float top = 6.08f) =>
            BattleRoyaleSpawn.Clear(left, right, bottom, top, 20, 20, Solid, Wet);
        Check(Clear() && BattleRoyaleSpawn.Supported(5.5f, 3.08f, Solid), "standing footprint fits above dry support");
        Check(BattleRoyaleSpawn.TryFindFloor(5.5f, 10, Solid, out var surface) && surface == 3, "floor search returns the top surface");
        solid.Add((4, 4));
        Check(!Clear(), "wall alongside the center intersects the body");
        solid.Remove((4, 4));
        solid.Add((5, 6));
        Check(!Clear(), "low ceiling intersects the standing headroom");
        solid.Remove((5, 6));
        wet.Add((6, 3));
        Check(!Clear(), "water touching the body footprint is rejected");
        wet.Clear();
        Check(!Clear(left: -0.1f) && !Clear(top: 20.1f), "outside-map footprint is rejected");
        Check(!BattleRoyaleSpawn.TryFindFloor(9, 10, Solid, out _) &&
            !BattleRoyaleSpawn.Supported(9, 3.08f, Solid), "no ground yields no alternate teleport point");
        Check(!BattleRoyaleSpawn.Separated(23.99f, 0) && BattleRoyaleSpawn.Separated(0, 24), "minimum spacing covers both axes");
        Console.WriteLine($"Chat and Battle Royale: {checks} checks passed. No sockets.");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using CasualtiesMultiplayerAPI;

static class Program {
    static int checks;

    static void Check(bool condition, string name) {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
        Console.WriteLine("PASS " + name);
    }

    static void Main() {
        static bool Near(float value, float expected) => Math.Abs(value - expected) < .0001f;
        Check(Near(BattleRoyaleBalance.AdvanceLine(0, 1, 100, true, false), 1.1f), "base line speed is tuned to 1.1");
        Check(Near(BattleRoyaleBalance.AdvanceLine(0, 1, 100, false, false), .22f), "unconscious multiplier remains 0.2");
        Check(Near(BattleRoyaleBalance.AdvanceLine(0, 1, 100, true, true), 1.87f), "straggler multiplier remains 1.7");
        Check(Near(BattleRoyaleBalance.AdvanceLine(99.8f, 1, 100, true, true), 100f), "line stops at the limit");
        Check(BattleRoyaleBalance.GunMinPerChunk > 0 && BattleRoyaleBalance.GunMinPerChunk <= .3f / 2 &&
            BattleRoyaleBalance.GunMaxPerChunk <= .4f / 2, "all three gun rates are positive and at most half their previous values");

        var expected = new[] { "traumarig", "bikehelmet", "tacticalboots", "tacticalgloves", "bigpack", "brokenbag", "bandolier" };
        Check(BattleRoyaleBalance.StartingGear.SequenceEqual(expected), "exactly the seven requested starting item IDs");
        var issued = new HashSet<int>();
        var received = new List<string>();
        var failures = new List<string>();
        void Give(string item) {
            if (item == "bikehelmet") throw new InvalidOperationException("missing item");
            received.Add(item);
        }
        BattleRoyaleBalance.GiveStartingGear(issued, 1, Give, (id, _) => failures.Add(id));
        BattleRoyaleBalance.GiveStartingGear(issued, 1, received.Add, (id, _) => failures.Add(id));
        Check(failures.SequenceEqual(new[] { "bikehelmet" }) && received.SequenceEqual(expected.Where(id => id != "bikehelmet")),
            "one item failing does not abort the other six or permit duplicate issuance");
        received.Clear();
        BattleRoyaleBalance.GiveStartingGear(issued, 2, received.Add, (id, _) => failures.Add(id));
        Check(received.SequenceEqual(expected), "another player independently receives the full loadout");

        Check(BattleRoyaleBalance.ValidKill(true, false, true), "another living player earns the reward");
        Check(!BattleRoyaleBalance.ValidKill(true, true, true), "self-kills are rejected");
        Check(!BattleRoyaleBalance.ValidKill(false, false, true), "environment, building and radiation deaths are rejected");
        Check(!BattleRoyaleBalance.ValidKill(true, false, false), "dead or non-player attackers are rejected");
        var deaths = new Dictionary<int, uint>();
        Check(BattleRoyaleBalance.ClaimDeath(deaths, 4, 0) && !BattleRoyaleBalance.ClaimDeath(deaths, 4, 0), "one reward per death callback sequence");
        Check(BattleRoyaleBalance.ClaimDeath(deaths, 4, 1), "a death after a new life can earn a new reward");

        Check(BattleRoyaleSpawn.BelowRadiation(8, 10) && !BattleRoyaleSpawn.BelowRadiation(10, 10) &&
            !BattleRoyaleSpawn.BelowRadiation(11, 10), "entire body must clear the radiation line");
        Check(!BattleRoyaleSpawn.Clear(4, 6, 3, 6, 20, 20, (x, y) => x == 4 && y == 4, (_, _) => false),
            "a wall rejects an otherwise below-line point");
        Check(!BattleRoyaleSpawn.TryFindFloor(5, 8, (_, _) => false, out _), "no floor means no safe relocation");

        var translations = new Dictionary<string, string> { ["br_direction_to_player"] = "{0} 在你的{1}。", ["br_dir_up_left"] = "左上方" };
        string name = "玩家 | {0} 🐱";
        string wire = BattleRoyaleMessages.Pack("br_direction_to_player", name, "br_dir_up_left");
        Check(BattleRoyaleMessages.TryTranslate(wire, key => translations.GetValueOrDefault(key), out var text) &&
            text == name + " 在你的左上方。", "each receiver formats the name and direction in its own language");
        Console.WriteLine($"Battle Royale balance: {checks} checks passed. No sockets.");
    }
}

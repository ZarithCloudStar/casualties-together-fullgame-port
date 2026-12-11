using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using CasualtiesMultiplayerAPI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Together;

static class Program {
    static int checks;

    static void Check(bool condition, string name) {
        if (!condition) throw new InvalidOperationException(name);
        checks++;
        Console.WriteLine("PASS " + name);
    }

    static bool Same(Dictionary<string, object> left, Dictionary<string, object> right) =>
        left.Count == right.Count && left.All(s => right.TryGetValue(s.Key, out var value) && Equals(s.Value, value));

    static void Main(string[] args) {
        var game = Assembly.LoadFrom(args[0]);
        var getPreset = game.GetType("RunSettings", true).GetMethod("GetPreset");
        Dictionary<string, object> NativePreset(string name) {
            var preset = getPreset.Invoke(null, new object[] { name });
            return (Dictionary<string, object>)preset.GetType().GetField("presetValues").GetValue(preset);
        }
        var defaults = NativePreset("normal");
        var paradise = NativePreset("paradise");
        WorldMP.Defaults = defaults;
        var menu = new Dictionary<string, object>(defaults) { ["ambientlight"] = 0, ["unchipped"] = true };
        var world = new Dictionary<string, object>(defaults) { ["ambientlight"] = 1 };
        var originalMenu = new Dictionary<string, object>(menu);
        var originalWorld = new Dictionary<string, object>(world);
        var selected = new BattleRoyaleRunSettings(defaults, paradise, menu, world, 4);
        var host = selected.Resolve(menu);
        Check(paradise.All(s => Equals(host[s.Key], s.Value)) && host["ambientlight"].Equals(2),
            "host uses every original game Paradise override and the brighter ambient tier");
        Check(defaults.Keys.All(host.ContainsKey) && host["unchipped"].Equals(true),
            "normal keys missing from Paradise and the chip checkbox are retained");
        Check(Same(menu, originalMenu) && Same(world, originalWorld), "ordinary menu and world dictionaries are not mutated");

        var encode = game.GetType("SaveSystem", true).GetMethod("DicToTupleList");
        var packet = JArray.Parse(JsonConvert.SerializeObject(encode.Invoke(null, new object[] { host })));
        var client = RunSettingsCodec.Decode(packet, defaults, name => throw new InvalidOperationException(name));
        Check(Same(client, host), "stock tuple encoder and multiplayer client decoder agree on the actual Paradise dictionary");
        host["ambientlight"] = 0;
        Check(selected.Resolve(host)["ambientlight"].Equals(2), "a menu edit cannot override the host's next announcement");
        Check(selected.Resolve(new Dictionary<string, object>(world))["ambientlight"].Equals(2),
            "saved non-Paradise settings are projected before world generation");
        var replay = RunSettingsCodec.Decode(packet, defaults, _ => { });
        Check(Same(replay, client) && replay["ambientlight"].Equals(2), "late join and reconnect payload decode identically");
        menu["ambientlight"] = 5;
        world["ambientlight"] = 5;
        Check(Same(selected.PreviousMenu, originalMenu) && Same(selected.PreviousWorld, originalWorld) && selected.PreviousMenuPreset == 4,
            "leaving restores independent snapshots and the previous menu preset");
        var fromMenu = new BattleRoyaleRunSettings(defaults, paradise, menu, null, 0);
        Check(fromMenu.PreviousWorld == null, "restoration preserves the absence of an old world dictionary");

        var ui = new LoadUiVisibility<Root>(root => root?.Exists == true, root => root.Visible, (root, visible) => root.Visible = visible);
        var bigpack = new Root(true);
        var hiddenSkinEntry = new Root(false);
        ui.Suppress(bigpack);
        ui.Suppress(hiddenSkinEntry);
        Check(!bigpack.Click() && !hiddenSkinEntry.Click(), "loading blocks clicks by hiding both kinds of entry root");
        bigpack.Visible = true;
        ui.Suppress(bigpack);
        Check(!bigpack.Visible, "an update cannot make a captured entry visible while loading");
        var newMenuEntry = new Root(true);
        ui.Suppress(newMenuEntry);
        var destroyedOldRoot = new Root(true);
        ui.Suppress(destroyedOldRoot);
        destroyedOldRoot.Exists = false;
        var closedPopup = new Root(true);
        ui.Suppress(closedPopup);
        ui.Forget(closedPopup);
        ui.Restore();
        Check(bigpack.Click() && newMenuEntry.Click(), "previously visible entries work after restore, including an entry created during loading");
        Check(!hiddenSkinEntry.Visible && !destroyedOldRoot.Visible && !closedPopup.Visible,
            "restore does not open previously hidden, destroyed or deliberately closed UI");
        Console.WriteLine($"Paradise and loading skin visibility: {checks} checks passed. No game instance or sockets.");
    }

    sealed class Root {
        internal Root(bool visible) { Visible = visible; }
        internal bool Visible, Exists = true;
        internal bool Click() => Exists && Visible;
    }
}

namespace Together {
    internal static class WorldMP {
        internal static Dictionary<string, object> Defaults;
        internal static Dictionary<string, object> GetNormalRunSettings() => Defaults;
    }

    internal static class log {
        internal static void warn(string message) => Console.WriteLine(message);
    }
}

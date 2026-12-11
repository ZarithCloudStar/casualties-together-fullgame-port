using System.Collections.Generic;

namespace CasualtiesMultiplayerAPI;

internal sealed class BattleRoyaleRunSettings {
    readonly Dictionary<string, object> paradise;
    internal Dictionary<string, object> PreviousMenu { get; }
    internal Dictionary<string, object> PreviousWorld { get; }
    internal int PreviousMenuPreset { get; }

    internal BattleRoyaleRunSettings(Dictionary<string, object> defaults, Dictionary<string, object> preset,
        Dictionary<string, object> menu, Dictionary<string, object> world, int menuPreset) {
        paradise = new Dictionary<string, object>(defaults);
        foreach (var setting in preset) paradise[setting.Key] = setting.Value;
        PreviousMenu = menu == null ? null : new Dictionary<string, object>(menu);
        PreviousWorld = world == null ? null : new Dictionary<string, object>(world);
        PreviousMenuPreset = menuPreset;
    }

    internal Dictionary<string, object> Resolve(Dictionary<string, object> current) {
        // Paradise does not define chip rules. Preserve the existing checkbox
        // and let ChipState handle personal and saved player bindings.
        if (current != null && current.Count == paradise.Count) {
            bool matches = true;
            foreach (var setting in paradise) {
                if (current.TryGetValue(setting.Key, out var value) &&
                    (Equals(value, setting.Value) || (setting.Key == "unchipped" && value is bool))) continue;
                matches = false;
                break;
            }
            if (matches) return current;
        }
        var result = new Dictionary<string, object>(paradise);
        if (current != null && current.TryGetValue("unchipped", out var chip) && chip is bool)
            result["unchipped"] = chip;
        return result;
    }
}

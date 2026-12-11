using System;
using System.Collections.Generic;
using System.Text;

namespace CasualtiesMultiplayerAPI;

internal static class BattleRoyaleBalance {
    internal const float LineFullSpeed = 1.1f;
    internal const float LineSlowMultiplier = .2f;
    internal const float LineStragglerMultiplier = 1.7f;
    internal const float GunMinPerChunk = .15f, GunMaxPerChunk = .18f;
    internal static IReadOnlyList<string> StartingGear { get; } = Array.AsReadOnly(new[] {
        "traumarig", "bikehelmet", "tacticalboots", "tacticalgloves", "bigpack", "brokenbag", "bandolier"
    });

    internal static float AdvanceLine(float elapsed, float delta, float limit, bool conscious, bool stragglers) =>
        Math.Min(limit, elapsed + delta * LineFullSpeed *
            (conscious ? 1f : LineSlowMultiplier) * (stragglers ? LineStragglerMultiplier : 1f));

    internal static void GiveStartingGear<T>(HashSet<T> issued, T player, Action<string> give, Action<string, Exception> failed) {
        if (!issued.Add(player)) return;
        foreach (string id in StartingGear) {
            try { give(id); }
            catch (Exception ex) { failed(id, ex); }
        }
    }

    internal static bool ValidKill(bool playerAttack, bool samePlayer, bool livingPlayer) =>
        playerAttack && !samePlayer && livingPlayer;

    internal static bool ClaimDeath<T>(Dictionary<T, uint> deaths, T victim, uint life) {
        if (deaths.TryGetValue(victim, out uint last) && last == life) return false;
        deaths[victim] = life;
        return true;
    }
}

internal static class BattleRoyaleMessages {
    const string Prefix = "BR$\r";
    static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string Pack(string key, params string[] arguments) {
        var message = new StringBuilder(Prefix).Append(key);
        foreach (string arg in arguments)
            message.Append('|').Append(Convert.ToBase64String(Utf8.GetBytes(arg ?? "")));
        return message.ToString();
    }

    internal static bool TryTranslate(string message, Func<string, string> translate, out string result) {
        result = null;
        if (message == null || message.Length > 4096 || !message.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        var parts = message.Substring(Prefix.Length).Split('|');
        if (parts.Length > 4 || !parts[0].StartsWith("br_", StringComparison.Ordinal))
            return false;
        var template = translate(parts[0]);
        if (template == null) return false;
        try {
            var args = new object[parts.Length - 1];
            for (int i = 0; i < args.Length; i++) {
                string value = Utf8.GetString(Convert.FromBase64String(parts[i + 1]));
                if (i == 1 && (parts[0] == "br_direction_to_player" || parts[0] == "br_outside_direction") &&
                    value.StartsWith("br_dir_", StringComparison.Ordinal)) value = translate(value) ?? value;
                args[i] = value;
            }
            result = string.Format(template, args);
            return true;
        } catch (FormatException) { return false; }
        catch (DecoderFallbackException) { return false; }
    }
}

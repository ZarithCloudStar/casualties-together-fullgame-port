using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Steamworks;

namespace Together;

internal sealed class DedicatedSettings {
    internal string Name = "Casualties Dedicated";
    internal string Description = "";
    internal string Password = "";
    internal ELobbyType LobbyType = ELobbyType.k_ELobbyTypePrivate;
    internal int Fps = 30;
    internal bool VerifyHash = true;
    internal bool EnforceMods;
    internal MultiplayerGameRules Rules = new() {
        PLAYER_COUNT_LIMIT = 8, AutoContinue = true, AutoMinPlrsToStart = 1,
        AutoExitWhenAllDied = false, AutoExitWhenAllLeft = false
    };

    internal static DedicatedSettings Read() {
        string local = Path.Combine(DedicatedServer.Root, "settings.json");
        // A profile override takes precedence over settings next to the plugin.
        string bundled = Path.Combine(Path.GetDirectoryName(typeof(DedicatedSettings).Assembly.Location), "Dedicated", "settings.json");
        var path = File.Exists(local) ? local : bundled;
        var settings = new DedicatedSettings();
        if (File.Exists(path)) {
            try {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (file.Length > 64 * 1024) throw new InvalidDataException("Settings file exceeds 64 KiB.");
                using var input = new StreamReader(file);
                using var reader = new JsonTextReader(input) { MaxDepth = 8, DateParseHandling = DateParseHandling.None };
                var json = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new InvalidDataException("Unexpected content after settings.");
                settings = Parse(json);
                Plugin.Logger.LogInfo($"Dedicated settings loaded from {path}.");
            } catch (Exception ex) {
                Plugin.Logger.LogWarning($"Dedicated settings {path} rejected. Using private lobby defaults. {ex.Message}");
            }
        }
        var args = Environment.GetCommandLineArgs();
        settings.VerifyHash = ReadSwitch(args, "--mp-verifyhash", settings.VerifyHash);
        settings.EnforceMods = ReadSwitch(args, "--mp-enforcemods", settings.EnforceMods);
        return settings;
    }

    static bool ReadSwitch(string[] args, string name, bool fallback) {
        int index = Array.LastIndexOf(args, name);
        if (index < 0) return fallback;
        if (index + 1 == args.Length || args[index + 1].StartsWith("-", StringComparison.Ordinal)) return true;
        string value = args[index + 1];
        if (value == "1") return true;
        if (value == "0") return false;
        if (bool.TryParse(value, out bool result)) return result;
        throw new ArgumentException($"{name} accepts 0, 1, true or false.");
    }

    static DedicatedSettings Parse(JObject json) {
        var settings = new DedicatedSettings();
        foreach (var field in json.Properties()) {
            var value = field.Value;
            switch (field.Name) {
                case "name" when value.Type == JTokenType.String:
                    settings.Name = (string)value;
                    if (settings.Name.Length < 3 || settings.Name.Length > Net.MAX_SERVER_NAME_LENGTH ||
                        settings.Name != Multiplayer.SanitizeServerName(settings.Name))
                        throw new InvalidDataException("Invalid lobby name.");
                    break;
                case "description" when value.Type == JTokenType.String:
                    settings.Description = (string)value;
                    if (settings.Description.Length > Net.MAX_SERVER_DESC_LENGTH ||
                        settings.Description.Count(c => c == '\n') > Net.MAX_SERVER_DESC_NEWLINES)
                        throw new InvalidDataException("Invalid lobby description.");
                    break;
                case "password" when value.Type == JTokenType.String:
                    settings.Password = (string)value;
                    if (settings.Password.Length > 64 || settings.Password.Any(char.IsControl))
                        throw new InvalidDataException("Invalid lobby password.");
                    break;
                case "type" when value.Type == JTokenType.String:
                    settings.LobbyType = ((string)value) switch {
                        "private" => ELobbyType.k_ELobbyTypePrivate,
                        "friendsonly" => ELobbyType.k_ELobbyTypeFriendsOnly,
                        "public" => ELobbyType.k_ELobbyTypePublic,
                        _ => throw new InvalidDataException("Invalid Steam lobby type.")
                    };
                    break;
                case "fps" when value.Type == JTokenType.Integer:
                    settings.Fps = (int)value;
                    if (settings.Fps is < 15 or > 120) throw new InvalidDataException("fps must be 15–120.");
                    break;
                case "verifyHash" when value.Type == JTokenType.Boolean: settings.VerifyHash = (bool)value; break;
                case "enforceMods" when value.Type == JTokenType.Boolean: settings.EnforceMods = (bool)value; break;
                case "rules" when value is JObject rules: settings.Rules = ParseRules(settings.Rules, rules); break;
                default: throw new InvalidDataException($"Unknown or invalid setting: {field.Name}.");
            }
        }
        if (settings.Rules.PLAYER_COUNT_LIMIT < 2 || settings.Rules.AutoMinPlrsToStart < 1 ||
            settings.Rules.AutoMinPlrsToStart > settings.Rules.PLAYER_COUNT_LIMIT)
            throw new InvalidDataException("Invalid player limit or minimum.");
        return settings;
    }

    static MultiplayerGameRules ParseRules(MultiplayerGameRules rules, JObject json) {
        object boxed = rules;
        foreach (var item in json.Properties()) {
            var field = typeof(MultiplayerGameRules).GetField(item.Name, BindingFlags.Public | BindingFlags.Instance);
            var value = item.Value;
            if (field?.FieldType == typeof(bool) && value.Type == JTokenType.Boolean) {
                field.SetValue(boxed, (bool)value);
                continue;
            }
            if (field?.FieldType == typeof(byte) && value.Type == JTokenType.Integer) {
                var range = field.GetCustomAttribute<MultiplayerRuleByteAttribute>();
                var choice = field.GetCustomAttribute<MultiplayerRuleChoiceAttribute>();
                int number = (int)value;
                if (number >= (range?.min ?? 0) && number <= (range?.limit ?? byte.MaxValue) &&
                    (choice == null || number < choice.choices.Length)) {
                    field.SetValue(boxed, (byte)number);
                    continue;
                }
            }
            if (field?.FieldType == typeof(ushort) && value.Type == JTokenType.Integer &&
                (int)value is >= 0 and <= ushort.MaxValue) {
                field.SetValue(boxed, (ushort)(int)value);
                continue;
            }
            if (field?.FieldType == typeof(float) && value.Type is JTokenType.Integer or JTokenType.Float) {
                var range = field.GetCustomAttribute<MultiplayerRuleFloatAttribute>();
                float number = (float)value;
                if (number >= (range?.mi ?? -1000f) && number <= (range?.ma ?? 1000f)) {
                    field.SetValue(boxed, number);
                    continue;
                }
            }
            throw new InvalidDataException($"Unknown or invalid rule: {item.Name}.");
        }
        return (MultiplayerGameRules)boxed;
    }

    internal void Apply() {
        Multiplayer.rules = Rules;
        Multiplayer.INPUT_PASSWORD = Password;
        Multiplayer.SERVER_TOGGLE_CHECK_GAME_HASH = VerifyHash;
        Multiplayer.SERVER_TOGGLE_ENFORCE_MODLIST = EnforceMods;
        Multiplayer.SetServerName(Name);
        Multiplayer.SetServerDescription(Description);
        Multiplayer.ApplyGameRules();
    }
}

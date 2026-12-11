
using CasualtiesTogetherUtils;
using BepInEx.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Unity.Burst.Intrinsics;
using Unity.VisualScripting;

namespace Together;







public static class Lang {


    internal static Dictionary<string, string> EN = new Dictionary<string, string>{

    };

    internal static Dictionary<string, Dictionary<string, string>> dict = new(StringComparer.OrdinalIgnoreCase) {
        ["EN"] = EN,
    };
    static readonly Dictionary<string, Dictionary<string, string>> external = new(StringComparer.OrdinalIgnoreCase);
    static ConfigEntry<string> modLocale;

    static HashSet<string> failed = new();

    internal static string GetEN(string key) {
        return EN.TryGetValue(key, out var value) ? value : null;
    }

    // A custom game language (for example the wiki Chinese pack) is loaded
    // under its file name, not under the mod's own locale name. Its game keys
    // are Chinese, but it has no casualtiestogether_* keys, so without a
    // fallback every mod string dropped to English. Use the mod's built-in
    // zh-CN table for those missing keys when the custom language is Chinese.
    static bool IsChineseCustom(string locale) {
        if (String.IsNullOrEmpty(locale) || dict.ContainsKey(locale))
            return false;
        return locale.IndexOf("中文", StringComparison.OrdinalIgnoreCase) >= 0
            || locale.IndexOf("chinese", StringComparison.OrdinalIgnoreCase) >= 0
            || locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
    }

    internal const string LocalPrefixTag = "casualtiestogether_";
    public static string Get(in string key, in bool allow_null_result = false) {

        string result = null;
        string gameLocale = NormalizeLocale(Locale.currentLangName ?? "EN");
        string configured = modLocale?.Value?.Trim();
        string locale = string.IsNullOrEmpty(configured) ? gameLocale : NormalizeLocale(configured);
        if (external.TryGetValue(locale, out var overrides) && overrides.TryGetValue(key, out var localized))
            return localized;

        if (dict.TryGetValue(locale, out var lang)) {
            if (lang.TryGetValue(key, out result) && String.IsNullOrEmpty(result))
                result = null;
        } else if (IsChineseCustom(locale) && dict.TryGetValue("zh-CN", out var zh)) {
            if (zh.TryGetValue(key, out result) && String.IsNullOrEmpty(result))
                result = null;
        }

        string gameKey = LocalPrefixTag + key;
        if (StringComparer.OrdinalIgnoreCase.Equals(locale, gameLocale) && Locale.currentLang?.other != null &&
            Locale.currentLang.other.TryGetValue(gameKey, out var fromGame) && !string.IsNullOrEmpty(fromGame))
            return fromGame;
        if (result != null)
            return result;
        if (EN.TryGetValue(key, out var english) && !string.IsNullOrEmpty(english))
            return english;
        if (allow_null_result)
            return null;
        if (failed.Add(gameKey))
            log.error($"Lang: Failed to get {locale} translation for \"{gameKey}\"");
        return "ERROR_NO_LOCALE_" + locale + "_" + gameKey;
    }

    static string NormalizeLocale(string name) {
        if (string.Equals(name, "ko", StringComparison.OrdinalIgnoreCase))
            return "ko-KR";
        if (string.Equals(name, "ru", StringComparison.OrdinalIgnoreCase))
            return "ru-RU";
        if (string.Equals(name, "zh-hant", StringComparison.OrdinalIgnoreCase))
            return "zh-TW";
        return name;
    }
    public static bool TryGet(in string key, out string text) {
        text = Get(key,true);
        return text != null;
    }
    public static string GetNoError(in string key) {
        return Get(key, true) ?? key;
    }

    public const string MSG_TYPE_DEF_SEPARATOR = "$\r";
    public const string TRANSLATION_KEY_MSG_MARK = "T" + MSG_TYPE_DEF_SEPARATOR;
   
    public static string MarkMsgAsLocaleKey(in string message) {
        return TRANSLATION_KEY_MSG_MARK + message;
    }
    public static void MsgTryTranslateIfItsLocaleKey(ref string message) {
        if (message.StartsWith(TRANSLATION_KEY_MSG_MARK)) {
            message = Lang.Get(message.Substring(TRANSLATION_KEY_MSG_MARK.Length));
        }
    }
    public static string ParseTaggedString(string message) {
        MsgTryParse(ref message);
        return message;
    }
    static bool TryParseIndividualTag(ref string fullTag) {
        if (fullTag.TryTrimStart("key:", out var langKey)) {
            fullTag = Lang.Get(langKey, true) ?? langKey;
            return true;
        } else if (fullTag.TryTrimStart("item:", out var itemId)) {
            if (ItemSync.TryGetItem(ushort.Parse(itemId), out var si, out var item)) {
                // fullName already wraps condition in <color>. an extra unclosed <color=#FFFFFF>
                // makes the prompt print that code instead of tinting the name.
                fullTag = PlayerCamera.ItemHoverDescription(item).Item1;
            }
            return true;
        } else if (fullTag.TryTrimStart("itemfull:", out itemId)) {
            if (ItemSync.TryGetItem(ushort.Parse(itemId), out var si, out var item)) {
                fullTag = item.fullName;
            }
            return true;
        } else if (fullTag.TryTrimStart("obj:", out var syncId)) {
            if (NetObjectRegistry.TryGetSyncInfo(ushort.Parse(syncId), out var si)) {
                if (si.go == null) {
                    fullTag = si.ToString();
                } else {
                    if (si.IsBuilding()) {
                        fullTag = si.building.fullName;
                    } else if (si.IsItem()) {
                        fullTag = si.item.Stats.fullName;
                    } else {
                        fullTag = si.ToString();
                    }
                }
            }
            return true;
        } else if (fullTag.TryTrimStart("body:", out var bodyId)) {
            if (NetBody.TryGetNetBodyFromId(ushort.Parse(bodyId), out var nb)) {
                fullTag = nb.bodyName;
            }
            return true;
        } else if (fullTag.TryTrimStart("plr:", out var plrId)) {
            if (ScavPlayer.TryGetPlayerFromClientId(ushort.Parse(plrId), out var plr)) {
                fullTag = plr.playerName;
            }
            return true;
        } else if (fullTag.TryTrimStart("bodyc:", out bodyId)) {
            if (NetBody.TryGetNetBodyFromId(ushort.Parse(bodyId), out var nb)) {
                fullTag = $"<color=#{nb.color.ToHexString()}>{nb.bodyName}</color>";
            }
            return true;
        } else if (fullTag.TryTrimStart("plrc:", out plrId)) {
            if (ScavPlayer.TryGetPlayerFromClientId(ushort.Parse(plrId), out var plr)) {
                fullTag = $"<color=#{plr.playerColor.ToHexString()}>{plr.playerName}</color>";
            }
            return true;
        }
        return false;
    }
    public static void MsgTryParse(ref string message) {
        if (CasualtiesMultiplayerAPI.BattleRoyaleMessages.TryTranslate(message, key => Get(key, true), out var roundMessage)) {
            message = roundMessage;
            return;
        }
        if (message.StartsWith(TRANSLATION_KEY_MSG_MARK)) {
            message = Lang.Get(message.Substring(TRANSLATION_KEY_MSG_MARK.Length));
        } else {
            try {
                int bracketEnd = -1;
                bool shouldBreak = false;
                for (int i = (message.Length - 1); i >= 0; i--) {
                    var c = message[i];

                    if (shouldBreak) {
                        break;
                    }

                    if (bracketEnd == -1) {
                        if (c == '>') {
                            bracketEnd = i;
                            continue;
                        }
                    } else {
                        string fullTag = null;
                        if (c == '<') {
                            try {
                                fullTag = message.Substring(i + 1, bracketEnd - i - 1);

                                if (fullTag == "parsebreak") {
                                    fullTag = "";
                                    shouldBreak = true;
                                } else if (TryParseIndividualTag(ref fullTag)) {
                                    // It's good
                                } else {
                                    fullTag = '<' + fullTag + '>';
                                }

                                message = message.Substring(0, i) + fullTag + message.Substring(bracketEnd + 1);
                            } catch (Exception e) {
                                if (log.verbose) log.error($"Lang Applying tag: {fullTag}\n{e.ToString()}");
                            }
                            bracketEnd = -1;
                        }
                    }
                }
            } catch (Exception e) {
                log.error("Lang Tag Parsing: " + e.ToString());
            }

            try { // A tag without end breaks it for some reason
                const string colorTagStart = "<color=";
                const string colorTagEnd = "</color>";

                var startCount = message.CountOccurences(colorTagStart);
                var endCount = message.CountOccurences(colorTagEnd);

                if (startCount != endCount) {

                    if (startCount > endCount) {
                        var foundBegin = message.LastIndexOf(colorTagStart);
                        var foundEnd = message.LastIndexOf(colorTagEnd);
                        if (foundBegin > foundEnd) {
                            foundEnd = message.IndexOf(">", foundBegin) + 1;
                            message = message.Remove(foundBegin, foundEnd - foundBegin);
                        }
                    } else {

                    }

                }

            } catch (Exception e) {
                log.error("Lang Color Tag Correction: " + e.ToString());
            }
        }
    }

    static bool LoadedLocale = false;
    internal static void InternalLoadLocale() {
        if (LoadedLocale) return;

        try {
            var prefix = CoopModAssets.AssetsPrefix + "locale.";
            var postfix = ".json";
            var asm = Assembly.GetExecutingAssembly();
            var assetNames = asm.GetManifestResourceNames()
                                 .OrderBy(n => n)
                                 .ToList();

            foreach (var asset in assetNames) {
                if (asset.TryTrimStart(prefix, out var trimmed) && trimmed.TryTrimEnd(postfix, out var localeName, true)) {
                    try {
                        using var stream = asm.GetManifestResourceStream(asset);
                        using var reader = new StreamReader(stream); 
                        var jsonData = reader.ReadToEnd();

                        var parsed = DecodeLocale(jsonData);


                        Lang.dict[localeName] = parsed;
                        if ((EN == null || EN.Count == 0) && localeName == "EN") {
                            EN = parsed;
                        }

#if !RELEASE
                        Plugin.log.LogInfo($"Loaded locale: '{localeName}'");
#endif       
                    } catch (Exception e) {
                        log.error($"Failed to load embedded locale: {trimmed} - {e.ToString()}");
                    }
                }
            }

            modLocale = Plugin.main.Config.Bind("Localization", "ModLocale", "",
                "Together language for menus and messages. Leave blank to follow the game, or set a locale such as ko-KR, ru-RU or zh-TW.");
            LoadExternalLocales();
            LoadedLocale = true;
        } catch (Exception e) { log.error("Lang.InternalLoadLocale: " + e.ToString()); }

    }

    static Dictionary<string, string> DecodeLocale(string json) {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in JObject.Parse(json).Properties()) {
            if (property.Value.Type != JTokenType.String)
                continue;
            string key = property.Name.StartsWith(LocalPrefixTag, StringComparison.Ordinal)
                ? property.Name.Substring(LocalPrefixTag.Length)
                : property.Name;
            string value = (string)property.Value;
            if (key.Length != 0 && !string.IsNullOrWhiteSpace(value))
                entries[key] = value;
        }
        return entries;
    }

    static void LoadExternalLocales() {
        string directory = Path.Combine(CoopModAssets.ExternalAssetsDirectory, "locale");
        if (!Directory.Exists(directory))
            return;

        foreach (string path in Directory.GetFiles(directory, "*.json").OrderBy(p => p, StringComparer.Ordinal)) {
            string locale = NormalizeLocale(Path.GetFileNameWithoutExtension(path));
            try {
                var parsed = DecodeLocale(File.ReadAllText(path));
                if (!external.TryGetValue(locale, out var overrides))
                    external[locale] = overrides = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in parsed)
                    overrides[entry.Key] = entry.Value;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) {
                log.warn($"Failed to load external locale '{path}': {e.Message}");
            }
        }
    }


#if DEBUG
    [CTPostInit]
    static void RegisterDebugCommands() {

        Con.RegisterCommandModern("testspooflang", "DEBUG MP - Spoof Locale.currentLangName", (split, comm) => {
            Locale.currentLangName = split[1];
            log.l("testspooflang", Locale.currentLangName);
        }, ("string", "Lang name", "EN", null));
    }
#endif
}





















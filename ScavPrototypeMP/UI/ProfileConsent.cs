#if FULLGAME
using BepInEx.Configuration;
using CasualtiesTogetherUtils;
using System;
using System.Linq;
using UnityEngine;

namespace Together;

// Profile page from the upstream multiplayer menu, backed by this fork's saved trust policy.
internal static class ProfileConsent {
    static readonly string[] RowKeys = {
        "pickup", "feed", "inject", "topical", "push", "throw", "dunebite", "hug", "pat", "amputate",
    };

    static readonly ConsentChoice[] Choices = (ConsentChoice[])Enum.GetValues(typeof(ConsentChoice));
    static Vector2 scroll;
    static bool permissionsOpen = true, playstyleOpen, bansOpen, trustOpen;
    static string notice;

    internal static void Draw(Rect area) {
        scroll = GUILayout.BeginScrollView(scroll);
        float scale = UIMainMenu.GetMenuUIScale();
        float column = Mathf.Max(60f * scale, area.width * 0.45f);
        if (Category("mmct_profile_whitelist", ref permissionsOpen)) {
            foreach (ConsentAction action in ProfilePreferences.Actions) {
                GUILayout.Space(8f * scale);
                GUILayout.Label(Lang.Get("mmct_profile_" + RowKeys[(int)action]));
                var options = Choices.Where(choice => ProfilePreferences.Supports(action, choice)).ToArray();
                string[] labels = options.Select(choice => Lang.Get(ChoiceKey(choice))).ToArray();
                DrawSide(action, false, options, labels, column);
                DrawSide(action, true, options, labels, column);
            }
        }
        GUILayout.Space(6f * scale);
        if (Category("mmct_profile_playstyle", ref playstyleOpen)) {
            GUILayout.Label(Lang.Get("mmct_profile_sleep"));
            string[] options = { Lang.Get("mmct_sleep_host"), Lang.Get("mmct_sleep_enabled"), Lang.Get("mmct_sleep_disabled") };
            var value = (ProfileSleep)GUILayout_DropdownMenu.Dropdown((int)ProfilePreferences.Sleep, options, GUILayout.Width(column));
            if (value != ProfilePreferences.Sleep)
                SetNotice(ProfilePreferences.SetSleep(value));
        }
        GUILayout.Space(6f * scale);
        int banned = BanList.Instance == null ? 0 : BanList.Entries.Count;
        if (Category("mmct_profile_banned", ref bansOpen, banned)) {
            if (banned == 0)
                GUILayout.Label(Lang.Get("mmct_profile_nobodybanned"));
            else
                DrawBans();
        }
        GUILayout.Space(6f * scale);
        if (Category("mmct_trusted_players", ref trustOpen, TrustList.Entries.Count(row => row.Value == TrustLevel.Trusted))) {
            if (!TrustList.Entries.Any(row => row.Value == TrustLevel.Trusted))
                GUILayout.Label(Lang.Get("mmct_trusted_nobody"));
            DrawTrustEntries();
            DrawToggle("TrustSteamFriends", "mmct_profile_steam_friends");
            DrawToggle("TrustPrivilegedKnownPersons", "mmct_profile_known_players");
        }
        if (notice != null)
            GUILayout.Label(Lang.Get(notice));
        GUILayout.EndScrollView();
    }

    static void DrawSide(ConsentAction action, bool trusted, ConsentChoice[] options, string[] labels, float width) {
        TrustLevel level = trusted ? TrustLevel.Trusted : TrustLevel.Neutral;
        int selected = Array.IndexOf(options, ProfilePreferences.Get(ProfilePreferences.For(level), action));
        GUILayout.BeginHorizontal();
        GUILayout.Label(Lang.Get(trusted ? "mmct_profile_trusted" : "mmct_profile_strangers"));
        GUILayout.FlexibleSpace();
        int next = GUILayout_DropdownMenu.Dropdown(Math.Max(0, selected), labels, GUILayout.Width(width));
        GUILayout.EndHorizontal();
        if (next != selected)
            SetNotice(ProfilePreferences.Set(action, trusted, options[next]));
    }

    static string ChoiceKey(ConsentChoice choice) => choice switch {
        ConsentChoice.Always => "mmct_allow_always",
        ConsentChoice.UnconsciousOnly => "mmct_allow_unconscious",
        ConsentChoice.InfectedOnly => "mmct_allow_infected",
        ConsentChoice.Never => "mmct_allow_never",
        ConsentChoice.Prompt => "mmct_allow_prompt",
        _ => "mmct_allow_existing",
    };

    static void SetNotice(bool saved) => notice = saved ? null : "p6_ui_player-profile.save_failed";

    static void DrawTrustEntries() {
        foreach (var row in TrustList.Entries.OrderBy(entry => entry.Key, StringComparer.Ordinal)) {
            GUILayout.BeginHorizontal();
            GUILayout.Label(row.Key.StartsWith("NAME_", StringComparison.Ordinal)
                ? SessionLog.OneLine(System.Text.Encoding.UTF8.GetString(Enumerable.Range(0, (row.Key.Length - 5) / 2)
                    .Select(i => Convert.ToByte(row.Key.Substring(5 + i * 2, 2), 16)).ToArray())) : row.Key);
            GUILayout.FlexibleSpace();
            GUILayout.Label(Lang.Get("p6_ui_player-profile." + row.Value.ToString().ToLowerInvariant()));
            if (GUILayout.Button(Lang.Get("mmct_trusted_remove")))
                SetNotice(TrustList.Set(row.Key, null));
            GUILayout.EndHorizontal();
        }
    }

    static void DrawBans() {
        for (int i = 0; i < BanList.Entries.Count; i++) {
            var entry = BanList.Entries[i];
            GUILayout.BeginHorizontal();
            GUILayout.Label(SessionLog.OneLine(entry.name) + "  " + (entry.HasIP() ? entry.ip : entry.steamid.ToString()));
            GUILayout.FlexibleSpace();
            bool remove = GUILayout.Button(Lang.Get("mmct_profile_unban"));
            GUILayout.EndHorizontal();
            if (remove) {
                BanList.Remove(entry);
                break;
            }
        }
    }

    static bool Category(string key, ref bool open, int? count = null) {
        string title = (open ? "[-]  " : "[+]  ") + Lang.Get(key);
        if (count.HasValue)
            title += $" ({count.Value})";
        if (GUILayout.Button(title)) {
            open = !open;
            Util.PlayUISound(PlayerCamera.UISoundType.MiniClick);
        }
        return open;
    }

    static void DrawToggle(string key, string label) {
        if (Plugin.main.Config.TryGetEntry(new ConfigDefinition("Trust permissions", key), out ConfigEntry<bool> setting)) {
            bool value = GUILayout.Toggle(setting.Value, Lang.Get(label));
            if (value != setting.Value)
                setting.Value = value;
        }
    }
}
#endif

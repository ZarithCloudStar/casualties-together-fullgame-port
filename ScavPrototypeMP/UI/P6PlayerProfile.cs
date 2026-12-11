#if FULLGAME
using BepInEx.Configuration;
using CUCoreLib.Helpers;
using Steamworks;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Together.UI.P6;

internal sealed class PlayerProfilePanel {
    internal const string Id = P6Screens.IdPrefix + "player-profile";
    const string ReasonId = P6Screens.IdPrefix + "profile-reason";
    static readonly string[] TrustControls = { "trusted", "neutral", "untrusted", "forget" };
    static PlayerProfilePanel current;
    static ReasonDialog reasonDialog;
    readonly ScavPlayer player;
    readonly CUCoreUIScreen screen;
    bool canBan;
    float refreshAt;

    PlayerProfilePanel(ScavPlayer player, CUCoreUIScreen screen) {
        this.player = player;
        this.screen = screen;
    }

    internal static string Label => T("title");
    static string T(string label) => Lang.Get(P6Screens.LocaleKey(Id, label));
    static string ReasonText(string label) => Lang.Get(P6Screens.LocaleKey(ReasonId, label));

    internal static bool IsAvailable(ScavPlayer player) => P6ProfileModeration.IsCurrent(player);

    internal static bool Open(ScavPlayer player, bool focusTrust = false) {
        if (!IsAvailable(player) || !P6Screens.TryOpen(Id, null, out var ui))
            return false;
        if (ui.Get<Button>("close") == null || ui.GetObject("title") == null) {
            ui.Close();
            return false;
        }

        var panel = new PlayerProfilePanel(player, ui);
        current = panel;
        ui.Closed += () => {
            if (ReferenceEquals(current, panel))
                current = null;
        };
        P6Screens.BindButton(ui, "close", "×", ui.Close);
        P6Screens.BindButton(ui, "trusted", T("trusted"), () => panel.SetTrust(TrustLevel.Trusted));
        P6Screens.BindButton(ui, "neutral", T("neutral"), () => panel.SetTrust(TrustLevel.Neutral));
        P6Screens.BindButton(ui, "untrusted", T("untrusted"), () => panel.SetTrust(TrustLevel.Untrusted));
        P6Screens.BindButton(ui, "forget", T("forget"), () => panel.SetTrust(null));
        P6Screens.BindButton(ui, "report", T("report"), () => panel.OpenReason(P6ProfileModeration.ActionKind.Report));
        P6Screens.BindButton(ui, "ban", T("ban"), () => panel.OpenReason(P6ProfileModeration.ActionKind.Ban));
        Plain(ui, "title");
        Plain(ui, "identity");
        panel.Refresh();
        if (focusTrust && ui.Get<Button>("trusted") is Button trust && trust != null && trust.isActiveAndEnabled)
            trust.Select();
        if (!player.IsLocal && Net.IsRunningSteam) {
            P6ProfileModeration.Request(P6ProfileModeration.ActionKind.BanAccess, player, null, result => {
                if (!ui.IsOpen)
                    return;
                panel.canBan = result == P6ProfileModeration.Result.Available;
                panel.Refresh();
            });
        }
        return true;
    }

    internal static bool OpenFromLegacy(NetBody target) =>
        P6LegacyHandoff.Open(target, () => Open(target.plr));

    internal static void Tick() {
        if (current is PlayerProfilePanel panel && Time.unscaledTime >= panel.refreshAt) {
            if (!IsAvailable(panel.player))
                panel.screen.Close();
            else
                panel.Refresh();
        }
        reasonDialog?.Tick();
    }

    void Refresh() {
        refreshAt = Time.unscaledTime + 0.25f;
        string identity = TrustList.IdFor(player);
        screen.SetText("title", player.playerName ?? "");
        screen.SetText("identity", identity ?? "");
        Body body = player.body;
        int type = body != null ? body.charType :
            (player.BasePlayer != null ? player.BasePlayer.lobbyCharacterSelected.Value : -1);
        string species = type switch {
            0 => "Experiment", 1 => "Milky", 2 => "Dune", _ => T("unknown"),
        };
        string state = body == null ? "lobby" : !body.alive ? "dead" : body.sleeping ? "sleeping" :
            body.conscious ? "conscious" : "unconscious";
        screen.SetText("species", string.Format(T("species_line"), species));
        screen.SetText("status", string.Format(T("status_line"), T(state)));

        bool canTrust = !player.IsLocal && identity != null;
        TrustLevel level = TrustLevel.Neutral;
        bool manual = canTrust && TrustList.Entries.TryGetValue(identity, out level);
        string source = manual ? "manual" : "default_source";
        if (canTrust && !manual && Net.IsRunningSteam && player.SteamId != 0) {
            if (Flag("TrustPrivilegedKnownPersons") && KnownPersons.IsSteamUserPrivileged(player.SteamId)) {
                source = "known_person";
                level = TrustLevel.Trusted;
            } else if (Flag("TrustSteamFriends") && KSteam.Loaded &&
                SteamFriends.HasFriend(new CSteamID(player.SteamId), EFriendFlags.k_EFriendFlagImmediate)) {
                source = "steam_friend";
                level = TrustLevel.Trusted;
            }
        }
        screen.SetText("trustSource", canTrust
            ? string.Format(T("trust_line"), T(level.ToString().ToLowerInvariant()), T(source))
            : "");
        foreach (string id in TrustControls)
            screen.SetVisible(id, canTrust);
        screen.SetInteractable("forget", manual);
        screen.SetVisible("report", !player.IsLocal && identity != null && Net.IsConnected);
        screen.SetVisible("ban", canBan);
    }

    static bool Flag(string key) =>
        Plugin.main.Config.TryGetEntry(new ConfigDefinition("Trust permissions", key), out ConfigEntry<bool> entry)
        && entry.Value;

    void SetTrust(TrustLevel? level) {
        if (!IsAvailable(player) || player.IsLocal)
            return;
        screen.SetText("notice", T(TrustList.Set(TrustList.IdFor(player), level) ? "saved" : "save_failed"));
        Refresh();
    }

    void OpenReason(P6ProfileModeration.ActionKind kind) {
        if (!IsAvailable(player) || (kind == P6ProfileModeration.ActionKind.Ban && !canBan))
            return;
        P6Screens.FollowUp(screen, () => ReasonDialog.Open(player, kind));
    }

    static void Plain(CUCoreUIScreen ui, string id) {
        TMP_Text text = ui.GetObject(id)?.GetComponentInChildren<TMP_Text>();
        if (text != null)
            text.richText = false;
    }

    sealed class ReasonDialog {
        readonly ScavPlayer target;
        readonly P6ProfileModeration.ActionKind kind;
        readonly CUCoreUIScreen screen;
        readonly TMP_InputField input;
        bool waiting;
        float expiresAt;

        ReasonDialog(ScavPlayer target, P6ProfileModeration.ActionKind kind, CUCoreUIScreen screen, TMP_InputField input) {
            this.target = target;
            this.kind = kind;
            this.screen = screen;
            this.input = input;
        }

        internal static void Open(ScavPlayer player, P6ProfileModeration.ActionKind action) {
            if (!IsAvailable(player) || !P6Screens.TryOpen(ReasonId, null, out var ui))
                return;
            if (ui.Get<TMP_InputField>("reason") is not TMP_InputField input || input == null ||
                ui.Get<Button>("confirm") == null || ui.Get<Button>("cancel") == null) {
                ui.Close();
                return;
            }
            var dialog = new ReasonDialog(player, action, ui, input);
            reasonDialog = dialog;
            ui.Closed += () => {
                if (ReferenceEquals(reasonDialog, dialog))
                    reasonDialog = null;
            };
            Plain(ui, "title");
            ui.SetText("title", string.Format(ReasonText(action == P6ProfileModeration.ActionKind.Ban ? "ban_title" : "report_title"),
                player.playerName ?? ""));
            if (input.placeholder is TMP_Text placeholder)
                placeholder.text = ReasonText("reason");
            P6Screens.BindButton(ui, "confirm", ReasonText("submit"), dialog.Submit);
            P6Screens.BindButton(ui, "cancel", Lang.Get("cancel"), () => P6Screens.FollowUp(ui, () => PlayerProfilePanel.Open(player)));
            ui.SetInteractable("confirm", false);
            input.onValueChanged.AddListener(value => ui.SetInteractable("confirm", !dialog.waiting && !string.IsNullOrWhiteSpace(value)));
            input.Select();
        }

        internal void Tick() {
            if (!IsAvailable(target) && !waiting) {
                screen.Close();
                return;
            }
            if (waiting && Time.unscaledTime >= expiresAt)
                Done(P6ProfileModeration.Result.Failed);
        }

        void Submit() {
            if (waiting || string.IsNullOrWhiteSpace(input.text))
                return;
            waiting = true;
            expiresAt = Time.unscaledTime + 8f;
            screen.SetInteractable("confirm", false);
            P6ProfileModeration.Request(kind, target, input.text, Done);
        }

        void Done(P6ProfileModeration.Result result) {
            if (!screen.IsOpen || !waiting)
                return;
            waiting = false;
            string label = result switch {
                P6ProfileModeration.Result.Reported => "report_sent",
                P6ProfileModeration.Result.Banned => "ban_saved",
                P6ProfileModeration.Result.RateLimited => "rate_limited",
                _ => "failed",
            };
            if (result is P6ProfileModeration.Result.Reported or P6ProfileModeration.Result.Banned)
                screen.Close();
            else
                screen.SetInteractable("confirm", !string.IsNullOrWhiteSpace(input.text));
            PlayerCamera.main?.DoAlert(ReasonText(label));
        }
    }

    [CTPostInit]
    static void Init() {
        P6Screens.Register(Id);
        P6Screens.Register(ReasonId);
    }
}

internal static class P6LegacyHandoff {
    internal static bool Open(NetBody target, Func<bool> openOverlay) {
        if (target == null || UIInGame.interaction_menu_target_body != target || P6Screens.OwnsInput)
            return false;
        var camera = PlayerCamera.main;
        bool stockRadialWasOpen = camera != null && camera.radialOpen;
        if (camera != null)
            camera.radialOpen = false;
        UIInGame.interaction_menu_target_body = null;
        try {
            if (openOverlay()) {
                UIInGame.interaction_menu_focused = false;
                UIInGame.interaction_menu_target_pos = Vector2.zero;
                return true;
            }
        } catch (Exception e) {
            log.warn("P6 interaction overlay failed: " + e.GetBaseException().Message);
            P6Screens.Close();
        }
        if (camera != null)
            camera.radialOpen = stockRadialWasOpen;
        UIInGame.interaction_menu_target_body = target;
        return false;
    }
}
#endif

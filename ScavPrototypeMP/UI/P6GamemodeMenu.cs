#if FULLGAME
using CasualtiesMultiplayerAPI;
using CasualtiesTogetherUtils;
using System;
using UnityEngine;
using UnityEngine.UI;

namespace Together.UI.P6;

internal static class P6GamemodeMenu {
    const string Id = P6Screens.IdPrefix + "gamemodes";
    static object requestedTransport;
    static bool requested;

    [CTPostInit]
    static void Register() => P6Screens.Register(Id);

    static string T(string label) => Lang.Get(P6Screens.LocaleKey(Id, label));

    static bool CanSelect => Net.IsRunning && Net.IsServer && Net.IsConnected &&
        !Net.IsDedicatedServer && Util.IsInMainMenu() && !WorldMP.IsMenuLoadPending &&
        !SaveSlots.Busy && !SaveSlots.LoadPrepared;

    internal static void DrawButton(float height) {
        if (!CanSelect || !GUILayout.Button(T("title"), GUILayout.Height(height)))
            return;
        requestedTransport = Net.Transport;
        requested = true;
        UIMainMenu.SetOpen(false);
    }

    internal static void Tick() {
        if (!requested)
            return;
        requested = false;
        object transport = requestedTransport;
        requestedTransport = null;
        if (!CanSelect || !ReferenceEquals(Net.Transport, transport))
            return;
        if (!P6Screens.TryOpen(Id, null, out var screen)) {
            UIMainMenu.SetOpen(true);
            return;
        }

        Button coop = screen.Get<Button>("coop");
        Button battle = screen.Get<Button>("battle");
        Button close = screen.Get<Button>("close");
        if (coop == null || battle == null || close == null) {
            screen.Close();
            UIMainMenu.SetOpen(true);
            return;
        }

        screen.SetText("title", T("title"));
        screen.SetText("current", string.Format(T("current"),
            GamemodeManager.GetGamemode() is { } current ?
                (current is BattleRoyale ? T("battle") : current.GetType().Name) : T("coop")));
        coop.interactable = GamemodeManager.HasGamemode();
        battle.interactable = !GamemodeManager.HasGamemode();

        void ReturnToLobby() {
            P6Screens.FollowUp(screen, () => {
                if (CanSelect) UIMainMenu.SetOpen(true);
            });
        }

        void Select(bool battleRoyale) {
            if (!CanSelect || !ReferenceEquals(Net.Transport, transport) || !P6Screens.IsCurrent(screen))
                return;
            try {
                if (battleRoyale && !GamemodeManager.HasGamemode()) {
                    var mode = GamemodeManager.SetGamemode<BattleRoyale>();
                    mode?.Init(Array.Empty<string>());
                } else if (!battleRoyale) {
                    GamemodeManager.DeleteGamemode();
                }
                Multiplayer.ApplyGameRules();
            } catch (Exception e) {
                GamemodeManager.DeleteGamemode();
                log.error($"Could not change multiplayer gamemode: {e}");
            }
            ReturnToLobby();
        }

        P6Screens.BindButton(screen, "coop", T("coop"), () => Select(false));
        P6Screens.BindButton(screen, "battle", T("battle"), () => Select(true));
        P6Screens.BindButton(screen, "close", "X", ReturnToLobby);
    }
}
#endif

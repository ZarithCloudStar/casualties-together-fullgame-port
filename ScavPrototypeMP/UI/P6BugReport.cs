#if FULLGAME
using CasualtiesTogetherUtils;
using CUCoreLib.Helpers;
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Together.UI.P6;

internal static class P6BugReport {
    const string Id = P6Screens.IdPrefix + "bug-report";
    static Func<bool> requestedFrom;
    static object requestedTransport;

    [CTPostInit]
    static void Register() => P6Screens.Register(Id);

    static string T(string label) => Lang.Get(P6Screens.LocaleKey(Id, label));

    internal static void DrawSettingsButton() {
        GUILayout.Label(T("hint"));
        if (GUILayout.Button(T("export")))
            Request(UIMainMenu.IsInSettings);
    }

    internal static void AddSettingsButton(ref float height) {
        var menu = SettingsMenu.instance;
        SettingsMenu_Start_MultiplayerPatch.CreateSettingButton(T("export"), ref height, out var row, out var button, out _);
        row.name = Id;
        SettingsMenu_Start_MultiplayerPatch.SetSettingNameAndTooltip(row, T("export"), T("hint"));
        button.onClick.AddListener(() => Request(() => menu != null && menu.isActiveAndEnabled));
    }

    static void Request(Func<bool> source) {
        requestedFrom = source;
        requestedTransport = Net.Transport;
    }

    internal static void Tick() {
        var source = requestedFrom;
        if (source == null)
            return;
        requestedFrom = null;
        object transport = requestedTransport;
        requestedTransport = null;
        if (!ReferenceEquals(Net.Transport, transport) ||
            !P6Screens.TryOpen(Id, null, out var screen, source))
            return;

        var input = screen.Get<TMP_InputField>("description");
        if (input == null || screen.Get<Button>("export") == null || screen.Get<Button>("close") == null) {
            screen.Close();
            return;
        }

        screen.SetText("title", T("title"));
        screen.SetText("hint", T("hint"));
        screen.SetText("status", "");
        P6Screens.BindButton(screen, "close", T("close"), screen.Close);
        P6Screens.BindButton(screen, "export", T("export"), () => {
            try {
                string path = BugReportExport.Export(input.text ?? "");
                screen.SetText("status", T("done") + "\n" + path);
            } catch (Exception ex) {
                screen.SetText("status", T("failed") + "\n" + ex.GetBaseException().Message);
            }
        });
    }
}
#endif

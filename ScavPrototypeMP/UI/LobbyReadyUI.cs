#if FULLGAME
using CasualtiesTogetherUtils;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

// Host: Start adventure / Continue adventure, gated on a chosen character and
// every guest being ready. Client: a single Ready / Cancel ready toggle.
internal static class LobbyReadyUI {
    static bool hasSave;
    static float nextSaveCheck;
    static float readyFlashStart = -1f;
    static float readyFlashUntil = -1f;

    static string Text(string key, string fallback) => CharacterSelection.Text(key, fallback);

    static bool HasSaveCached {
        get {
            if (Time.unscaledTime >= nextSaveCheck) {
                nextSaveCheck = Time.unscaledTime + 2f;
                try { hasSave = SaveSlots.HasSave; } catch { hasSave = false; }
            }
            return hasSave;
        }
    }

    internal static void DrawHostStartButtons(float height) {
        if (!Util.GameIsFull() || !Net.IsServer || Net.IsDedicatedServer || Util.IsInWorld() || !Net.IsRunning) return;

        bool previous = GUI.enabled;
        bool chosen = CharacterLobby.HostChosen;
        int missing = CharacterLobby.MissingReadyCount;
        bool canStart = chosen && missing == 0 && !LoadReconnect.HostLoading &&
            !LobbyHostTransfer.Busy && !LobbyHostTransfer.HasRequest;

        string startTip = !chosen
            ? Text("character_start_need_character", "Choose a character before starting.")
            : missing > 0
                ? CharacterReadyGate.ReadyText(missing)
                : "";
        GUI.enabled = previous && canStart;
        if (GUILayout.Button(new GUIContent(Text("start_adventure", "Start adventure"), startTip), GUILayout.Height(height))) {
            if (PreRunScript.instance != null) PreRunScript.instance.StartRun();
        }
        GUI.enabled = previous;

        bool transferred = LobbyHostTransfer.AwaitingTransferredLoad;
        bool hasSaveNow = transferred || HasSaveCached;
        string continueTip = !chosen
            ? Text("character_start_need_character", "Choose a character before starting.")
            : missing > 0 ? CharacterReadyGate.ReadyText(missing)
            : !hasSaveNow ? Text("continue_no_save", "No saved run to continue.")
            : "";
        GUI.enabled = previous && canStart && hasSaveNow;
        if (GUILayout.Button(new GUIContent(transferred ? LobbyHostTransfer.ResumeLabel : Text("continue_adventure", "Continue adventure"), continueTip), GUILayout.Height(height))) {
            PreRunScript.instance?.LoadRun();
        }
        GUI.enabled = previous;
    }

    internal static void DrawHostRemindButton(float height, Rect? buttonRect = null) {
        if (!Util.GameIsFull() || !Net.IsServer || Net.IsDedicatedServer || Util.IsInWorld() || !Net.IsRunning) return;

        bool previous = GUI.enabled;
        int missing = CharacterLobby.MissingReadyCount;
        string label = missing > 0
            ? string.Format(Text("lobby_remind_ready_count", "Remind unready players ({0})"), missing)
            : Text("lobby_remind_ready", "Remind unready players");
        string tip = missing > 0
            ? Text("lobby_remind_ready_tip", "Send a non-chat reminder to unready players.")
            : Text("lobby_remind_all_ready", "All players are ready.");
        GUI.enabled = previous && missing > 0;
        var content = new GUIContent(label, tip);
        if (buttonRect.HasValue ? GUI.Button(buttonRect.Value, content) : GUILayout.Button(content, GUILayout.Height(height))) {
            RemindUnready();
        }
        GUI.enabled = previous;
    }

    static void RemindUnready() {
        if (!Util.GameIsFull() || !Net.IsServer || Net.IsDedicatedServer || Util.IsInWorld() || !Net.IsRunning) return;

        var ids = new System.Collections.Generic.List<knetid>();
        foreach (var pair in ScavPlayer.ClientIdToPlayerDict) {
            var player = pair.Value;
            if (player == null || player.IsHost) continue;
            if (!player.characterChosen || !player.lobbyReady) ids.Add(pair.Key);
        }
        if (ids.Count == 0) {
            Multiplayer.DoMultiplayerStatusMessageLog(Text("lobby_remind_all_ready", "All players are ready."));
            return;
        }

        var writer = Net.CreateWriter(PortMsgId.CLIENT_RemindReady);
        writer.Put((byte)Mathf.Min(ids.Count, 255));
        Net.Server_SendToClientsVeryReliable(writer, ids);
        Multiplayer.DoMultiplayerStatusMessageLog(string.Format(Text("lobby_remind_sent", "Reminded {0} unready player(s)."), ids.Count));
    }

    // Client-side: no chat entry, only the existing "last status message" area
    // and two green flashes on the ready button.
    [ClientReceiver((ushort)PortMsgId.CLIENT_RemindReady)]
    static void Client_RemindReady(knetid _, NetDataReader reader) {
        byte missing = 1;
        if (!reader.EndOfData) reader.Get(out missing);
        if (!Util.GameIsFull() || !Net.IsClient || Util.IsInWorld() || !Net.IsConnected) return;

        readyFlashStart = Time.unscaledTime;
        readyFlashUntil = readyFlashStart + 1.6f;
        Multiplayer.DoMultiplayerStatusMessageLog(string.Format(
            Text("lobby_remind_received", "The host is waiting for you to ready up ({0} unready)."), missing));
    }

    // Keep the ready summary below the disconnect / invite row so it cannot
    // push those actions down, and above the last-status message.
    internal static void DrawReadySummary() {
        if (!Util.GameIsFull() || Net.IsDedicatedServer || Util.IsInWorld() || !Net.IsRunning) return;

        GUILayout.Space(4 * UIMainMenu.GetMenuUIScale());
        int ready = CharacterLobby.ReadySummary(out int guests);
        if (guests > 0) {
            GUILayout.Label(string.Format(Text("lobby_ready_summary", "{0}/{1} players ready"), ready, guests));
        }
        // Point 4: explicit status in the room panel for host and client.
        foreach (var player in ScavPlayer.AllPlayers) {
            if (player == null) continue;
            Color previousColor = GUI.color;
            if (player.IsHost) GUI.color = new Color(1f, .82f, .32f);
            else if (!player.characterChosen) GUI.color = new Color(1f, .60f, .20f);
            else if (player.lobbyReady) GUI.color = new Color(.35f, 1f, .45f);
            else GUI.color = new Color(1f, .35f, .35f);
            GUILayout.Label("● " + player.playerName + "  " + CharacterLobby.ReadyLabel(player));
            GUI.color = previousColor;
        }
    }

    internal static void DrawClientReadyButton(float height) {
        if (!Util.GameIsFull() || !Net.IsClient || Util.IsInWorld() || !Net.IsRunning || !Net.IsConnected) return;

        bool previous = GUI.enabled;
        bool chosen = CharacterLobby.LocalPlayerChosen;
        bool ready = CharacterLobby.LocalPlayerReady;
        string text = ready
            ? Text("character_cancel_ready", "Cancel ready")
            : Text("character_ready", "Ready");
        string tip = chosen ? "" : Text("character_ready_need_character", "Choose a character first.");
        GUI.enabled = previous && chosen;
        Color previousBackground = GUI.backgroundColor;
        if (Time.unscaledTime < readyFlashUntil) {
            float elapsed = Time.unscaledTime - readyFlashStart;
            // Four short green flashes, 0.2s on / 0.2s off for 1.6s.
            if (Mathf.Repeat(elapsed, .4f) < .2f)
                GUI.backgroundColor = new Color(.30f, 1f, .35f);
        }
        if (GUILayout.Button(new GUIContent(text, tip), GUILayout.Height(height))) {
            CharacterLobby.ToggleReady();
        }
        GUI.backgroundColor = previousBackground;
        GUI.enabled = previous;
    }
}
#endif

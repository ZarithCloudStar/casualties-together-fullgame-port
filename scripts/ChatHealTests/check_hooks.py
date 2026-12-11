"""Verify chat layout and the warmup/health entry points without a game."""

import sys
from pathlib import Path

source = Path(sys.argv[1]) / "ScavPrototypeMP"


def read(path):
    return (source / path).read_text(encoding="utf-8-sig")


chat = read("Content/Chat.cs")
draw = chat.split("internal static void _GUI_DrawChat()", 1)[1].split("static void DrawShortcutHint(", 1)[0]
assert 'Lang.Get("mmct_steamlobby")' not in draw and "ChatChannel.Lobby" not in draw
assert draw.count("history.yMin +=") == 1 and "DrawChatTabs(tabRow)" in draw
assert "DrawChatInput(input)" in draw
assert "ChatChannel.Lobby => LobbyHistory" in chat and 'key = "chat_room_disconnected"' in chat
steam = read("Net/SteamworksNet.cs")
assert "SteamMatchmaking.SendLobbyChatMsg(lobby" in steam and "Chat.ReceiveLobbyMessage" in steam
print("PASS lobby uses normal chat bounds, world tabs and lobby transport are intact")

mode = read("SyncSystems/Gamemodes.cs")
assert 'Con.RunCommand("godmode' not in mode
assert "StartCoroutine(RunWarmup(GameStartSequence()));" in mode
warmup = mode.split("IEnumerator RunWarmup(", 1)[1].split("private IEnumerator GameStartSequence()", 1)[0]
assert warmup.index("sequence.MoveNext()") < warmup.index("finally") < warmup.index('RestoreWarmupGodmode("warmup ended')
assert 'OnDisable() => RestoreWarmupGodmode(' in mode
assert 'RestoreWarmupGodmode("mode teardown")' in mode
assert 'RestoreWarmupGodmode("scene changed")' in mode
assert 'RestoreWarmupGodmode("round started")' in mode
net = read("Net/Net.cs")
assert 'RestoreWarmupGodmode("network reset")' in net and 'RestoreWarmupGodmode("application quit")' in net
print("PASS normal finish, iterator abort, disable/destroy, scene switch and network reset release the warmup flag")

ui = read("UI/UIBullshit.cs")
old_loop = ui.split("void OGInGameIHandlingBullshit()", 1)[1].split("readonly GodmodeHealPolicy", 1)[0]
assert "ResetHealth" not in old_loop and "Server_HealCharacter" not in old_loop
tick = ui.split("void UpdateGodmodeHealing()", 1)[1].split("void Update()", 1)[0]
assert tick.index("TryCheck(") < tick.index("NeedsRecovery(local") < tick.index("local.ResetHealth()")
assert tick.index("player.IsLocal") < tick.index("NeedsRecovery(player.body") < tick.index("player.Server_HealCharacter")
body = read("Content/NetBody.cs")
assert body.index("GodmodeHealing.ProtectFromDeath(this, last_alive);") < body.index("if (body.alive != last_alive)")
print("PASS full healing needs a world, an eligible state and a cooldown; host healing is not duplicated")

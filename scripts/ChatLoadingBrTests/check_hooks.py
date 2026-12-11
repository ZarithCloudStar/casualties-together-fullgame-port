"""Verify the Unity/Steam call sites that the offline fixtures cannot execute."""

import sys
from pathlib import Path

source = Path(sys.argv[1]) / "ScavPrototypeMP"


def read(path):
    return (source / path).read_text(encoding="utf-8-sig")


menu = read("UI/UIMainMenu.cs")
for entry in ("_GUI_DrawSideMenuWithPlayerList()", "_GUI_DrawMPMainMenu()"):
    assert "LoadReconnectLoading.BlocksInput" in menu.split(f"void {entry}", 1)[1][:260]
ui = read("UI/UIManager.cs")
assert "LoadReconnectLoading.RefreshModUi();" in ui
assert "LoadReconnectLoading.SuppressUi(_canvas);" in read("Skins/SkinMenuUI.cs")
catalog = read("Skins/SkinCatalogBrowser.cs")
assert "SuppressUi(active.screen?.Root)" in catalog and "SuppressUi(active.slotPicker?.Root)" in catalog
loading = read("UI/LoadReconnectLoading.cs")
assert "SuppressUi(UIManager.MP_MENU_BUTTON);" in loading and "SuppressUi(UIManager.MP_LINK_BUTTON);" in loading
assert "image.color = Color.clear" in loading and "image.raycastTarget = true" in loading
assert "inputShield.SetActive(false)" in loading and "inputRoot = inputShield = previousSelection = null" in loading
print("PASS menu and skin UI use the load guard and transparent shielding is released")

chat = read("Content/Chat.cs")
send = chat.split("public static void SendChatMessage(", 1)[1].split("static bool IsWorldChatCommand(", 1)[0]
assert send.index('key = "chat_room_disconnected"') < send.index("KSteam.TrySendRoomChat") < send.index("Client_SendChatMessage")
assert "ChatChannel.Lobby => LobbyHistory" in chat and "MedicalChat.History : CHAT_LOG" in chat
steam = read("Net/SteamworksNet.cs")
assert "SteamMatchmaking.SendLobbyChatMsg(lobby, data, data.Length)" in steam and "Chat.ReceiveLobbyMessage" in steam
print("PASS lobby display and transport remain separate from the world chat path")

game = read("SyncSystems/Gamemodes.cs")
search = game.split("static bool TryScatter(", 1)[1].split("private IEnumerator GameStartSequence()", 1)[0]
assert search.index("search.TryLand(candidate") < search.index("if (!found) return false;")
assert search.index("if (!search.IsSafe(position)) return false;") < search.index("player.Server_TeleportCharacter(position);")
sequence = game.split("private IEnumerator GameStartSequence()", 1)[1]
assert "TryScatter(item.Key, item.Value" in sequence and ".transform.position =" not in sequence
print("PASS initial and final scatter validate candidates before teleport and leave position unchanged on failure")

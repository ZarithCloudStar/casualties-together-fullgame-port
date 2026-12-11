"""Check the scene, network and UI entry points around the offline regressions."""

import sys
from pathlib import Path

source = Path(sys.argv[1]) / "ScavPrototypeMP"


def read(path):
    return (source / path).read_text(encoding="utf-8-sig")


mode = read("SyncSystems/Gamemodes.cs")
assert 'RunSettings.GetPreset("paradise")' in mode
assert "Net.IsRunning && Net.IsServer" in mode.split("static BattleRoyale HostParadise", 1)[1][:240]
assert "runSettings = null;" in mode.split("void RestoreRunSettings()", 1)[1][:240]
world = read("SyncSystems/WorldMP.cs")
assert "DicToTupleList(BattleRoyale.ResolveHostRunSettings(runSettings))" in world
assert "BattleRoyale.EnsureHostParadise();" in world.split("IEnumerator Patched_GenerateWorld(", 1)[1][:120]
assert "ResolveHostRunSettings(SaveSlots.ReadRunSettings(data))" in read("Compatibility/DeferredPlayerSaveRestore.cs")
server = read("ServerMain.cs")
start = server.split("void Server_Announce_GAME_START()", 1)[1]
assert start.index("EnsureHostParadise()") < start.index("ReadPrefs()") < start.index("CompileRunSettings()")
assert "if (BattleRoyale.UsesHostParadise)\n    ambientLightIntensity.Value" in server
assert "WorldMP.CompileRunSettings()" in read("Player.cs")
client = read("ClientMain.cs").split("void ClientReceiver_StartGameAnnouncement(", 1)[1]
assert client.index("WorldMP.ApplyRunSettings(runsettings)") < client.index('LoadScene("SampleScene")')
assert "ShutdownReset(true);" in read("Net/Net.cs") and "if (!keepTransport && GamemodeManager.GetGamemode() is BattleRoyale)" in read("Net/Net.cs")
print("PASS host enforcement runs before local generation and network announcements, including late join and retained transport")

load = read("UI/LoadReconnectLoading.cs")
assert all(f"{root}.HideForLoad();" in load for root in
           ("MenuBigpackHotspot", "SkinMenuUI", "SkinCatalogBrowser", "SkinPreviewBooth"))
assert "modUi.Restore();" in load and "image.color = Color.clear;" in load
hotspot = read("UI/MenuBigpackHotspot.cs")
assert '"TogetherMenuBigpack"' in hotspot and 'Find("MenuBackground/" + ObjectName)' in hotspot
assert hotspot.index("if (LoadReconnectLoading.BlocksInput) return;") < hotspot.index("SkinMenuUI.OpenCatalogFromMenu();")
skin = read("Skins/SkinMenuUI.cs")
assert "LoadReconnectLoading.SuppressUi(_menuButtonRt" in skin
toggle = skin.split("private static void TogglePopup()", 1)[1]
assert toggle.index("if (LoadReconnectLoading.BlocksInput) return;") < toggle.index("SetPopupVisible(true);")
assert "button.onClick.AddListener(TogglePopup);" in skin
assert "ForgetUi(_popupWindow)" in skin and "ResetForSceneDuringLoad();" in read("Skins/Program.cs")
print("PASS actual bigpack, reparented button and modal roots are suppressed while their normal click wiring remains intact")

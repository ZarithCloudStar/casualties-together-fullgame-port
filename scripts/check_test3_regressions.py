"""Check the test3 Unity call sites without starting a game instance."""

from pathlib import Path

SOURCE = Path(__file__).resolve().parents[1] / "ScavPrototypeMP"


def read(relative_path):
    return (SOURCE / relative_path).read_text(encoding="utf-8-sig")


player = read("Player.cs")
assert player.index("if (!QuietLoadArrival)") < player.index("<key:plr_joined>")
destroy = player.split("public void OnDestroy()", 1)[1]
assert destroy.index("&& !QuietLoadDeparture") < destroy.index("AnnounceDeparture(playerName, playerColor)")
admission = read("Compatibility/PendingCharacterAdmission.cs")
assert admission.index("entity.player.QuietLoadArrival =") < admission.index("entry.Promote(entity)")
assert "reason != DetachReason" in read("Compatibility/LoadReconnect.cs")
assert "LoadReconnect.MarkPlannedDetach" in read("Net/Net.cs")
assert "LoadReconnect.MarkPlannedDetach" in read("Net/SteamworksNet.cs")
print("PASS planned leaves and ticket-backed arrivals are checked at the presence call sites")

chat = read("Content/Chat.cs")
draw = chat.split("static void DrawChatInput(Rect input)", 1)[1].split("static void DrawSpeechPreview(", 1)[0]
panel = "UIBullshit._GUI_9SlicePanel(input,"
assert draw.count(panel) == 1
assert draw.index(panel) < draw.index("if (!canType || !HasDraftFocus)") < draw.index("GUI.TextField(input,")
assert "inputStyle.focused" in chat and "state.background = null;" in chat
print("PASS chat panel is painted before either focus branch and the text field")

pump = read("Compatibility/LifepodPumpSync.cs")
awake, loop = pump.split("static class LifepodPump_Awake_MultiplayerPatch", 1)[1].split(
    "static class LifepodPump_PumpLoop_MultiplayerPatch", 1
)
assert "KeepHostBuilding(__instance.GetComponentInParent<BuildingEntity>(true))" in awake
assert "KeepHostBuilding" not in loop and "if (!Net.IsClient) return true;" in loop
sleep = read("Optimizinator/ChunkSleep.cs")
assert "Net.IsServer && body is BuildingEntity building && LifepodPumpSync.HasPump(go)" in sleep
assert sleep.index("if (Ignored(entry))") < sleep.index("Sleep(entry);")
print("PASS pump exemption uses the host building before it can enter the sleep pass")

loading = read("UI/LoadReconnectLoading.cs")
assert "image.color = Color.clear;" in loading and "image.raycastTarget = true;" in loading
assert "loadingInput.interactable = false;" in loading and "loadingInput.blocksRaycasts = true;" in loading
assert "inputShield.SetActive(false);" in loading
dialog = read("UI/ReturnToSingleplayerUI.cs").split("internal static void Draw()", 1)[1]
assert dialog.index("if (LoadReconnectLoading.BlocksInput) return;") < dialog.index("MenuDialogUI.Button(")
print("PASS native raycast shielding and the IMGUI confirmation guard are both connected")

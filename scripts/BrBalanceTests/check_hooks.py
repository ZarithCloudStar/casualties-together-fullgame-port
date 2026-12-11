import json
import re
import string
import sys
from pathlib import Path

source = Path(sys.argv[1]) / "ScavPrototypeMP"
mode = (source / "SyncSystems/Gamemodes.cs").read_text(encoding="utf-8-sig")
keys = set(re.findall(r'"(br_[a-z_]+)"', mode))
assert len(keys) == 21
fields = {
    "br_winner": {"0"},
    "br_won": {"0"},
    "br_died": {"0", "1", "2"},
    "br_outside_direction": {"0", "1"},
    "br_direction_to_player": {"0", "1"},
}
formatter = string.Formatter()
for locale in ("EN", "zh-CN", "zh-TW", "es-ES", "ko-KR", "ru-RU"):
    path = source / "assets/locale" / f"{locale}.json"
    data = json.loads(path.read_text(encoding="utf-8-sig"))
    for key in keys:
        template = data[f"casualtiestogether_{key}"]
        assert template
        assert {field for _, field, _, _ in formatter.parse(template) if field is not None} == fields.get(key, set())
    print(f"PASS {locale}: {len(keys)} messages, directions and format arguments")

weapon = mode.split("public static void SpawnWeapons()", 1)[1].split("void OnWorldgenFinish()", 1)[0]
for gun in ("shotgun", "rifle", "pistol"):
    assert f'Resources.Load("{gun}"), gunMin, gunMax' in weapon
for unchanged in ('"machete"), 0.6f * m, 0.7f * m', '"sledgehammer"), 1f * m, 1.1f * m',
                  '"bandage"), 1f * m, 1.1f * m', '"combatpen"), 1f * m, 1.1f * m',
                  '"riflemagazine"), 0.5f * m, 0.6f * m', '"smallmagazine"), 0.7f * m, 0.9f * m',
                  '"boxof12gauge"), 0.4f * m, 0.8f * m'):
    assert unchanged in weapon
assert "timeGone += Time.deltaTime" not in mode
print("PASS only the three firearms use the reduced loot rates and Battle Royale has no separate line advance")

start = mode.split("private IEnumerator GameStartSequence()", 1)[1]
assert start.index("TryScatter(item.Key") < start.index("GiveStartingGear(player)") < start.index('"br_start"')
gear = mode.split("static void GiveStartingItem(", 1)[1].split("private IEnumerator GameStartSequence()", 1)[0]
assert gear.index("Server_EnsureItemIsNetworkRegistered") < gear.index("body.WearWearable(item)")
assert "GetWearableBySlotID(item.Stats.wearSlotId) == null" in gear
assert "bag.CanHoldItem(item)" in gear and "body.GetItem(slot) == null" in gear and "Drop" not in gear
print("PASS starting gear is registered and issued after scatter into free equipment/inventory without dropping existing items")

reward = mode.split("void TryRewardKill(", 1)[1].split("void OnPlayerJoined(", 1)[0]
assert reward.index("ClaimDeath") < reward.index("victim.netBody.GetLastDamageEvent()") < reward.index("killer.body.ResetHealth")
assert "MedicalSync.Server_QueueSendCharacterHealth" in reward and "killer.Server_DoAlertSingle" in reward
move = mode.split("static bool TryMoveBelowLine(", 1)[1].split("static bool TryScatter(", 1)[0]
assert move.index("search.TryLand") < move.index("search.IsSafe") < move.index("player.Server_TeleportCharacter")
assert "BattleRoyaleSpawn.BelowRadiation" in mode
assert "DamageEventType.Environment" in mode and "DamageEventType.Environment" in (source / "Patches/Patches.cs").read_text(encoding="utf-8-sig")
print("PASS reward uses the latest damage and health sync; relocation reuses the guarded spawn search")

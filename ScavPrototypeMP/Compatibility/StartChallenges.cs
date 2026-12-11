#if FULLGAME
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Together;

internal static class StartChallenges {
    static readonly int[] LimbRoots = { 3, 6, 9, 12 };

    internal static void Initialize(Body body, ScavPlayer player = null) {
        if (!Net.IsServer || WorldGeneration.world == null || WorldGeneration.world.biomeDepth != 0 ||
            body == null || body.skills == null || DeferredPlayerSaveRestore.InProgress)
            return;

        if (player == null && body.TryGetNetBody(out var netBody))
            player = netBody.plr;
        if (player != null && (player.startChallengesResolved || player.ServerPlayerState?.loaded_save == true))
            return;
        if (player != null) player.startChallengesResolved = true;

        bool mindwiped = WorldGeneration.GetRunSettingBool("mindwiped");
        bool zeroskills = WorldGeneration.GetRunSettingBool("zeroskills");
        if (mindwiped) {
            if (!body.TryGetComponent(out MindwipeScript wipe))
                wipe = body.gameObject.AddComponent<MindwipeScript>();
            body.mindWipe = wipe;
            wipe.active = true;
        }
        if (zeroskills) {
            body.skills.STR = body.skills.RES = 0;
            body.skills.expSTR = body.skills.expRES = 0f;
        }
        if (mindwiped || zeroskills) {
            body.skills.INT = 0;
            body.skills.expINT = 0f;
            body.skills.UpdateExpBoundaries();
        }
        if (WorldGeneration.GetRunSettingBool("blind")) {
            body.eyeGone = body.bothEyesGone = true;
            var face = body.GetComponentInChildren<FacialExpression>();
            if (face != null) face.eyeTimeHealed = 500f;
        }
        if (WorldGeneration.GetRunSettingBool("amputee")) {
            foreach (int root in LimbRoots)
                if (body.limbs != null && root < body.limbs.Length && body.limbs[root] != null &&
                    !body.limbs[root].prostheticInfo.hasProsthetic)
                    body.limbs[root].AttachProsthetic(Item.PegLimbInfo(), isLoad: true);
        }
    }
}

[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Start))]
static class WorldGeneration_StartChallenges_MultiplayerPatch {
    // For multiplayer, a single authority applies these four presets after it
    // knows which body is fresh. Clients receive skills, limbs and health via
    // the existing state sync, including when settings arrive after their body.
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var vanilla = AccessTools.Method(typeof(WorldGeneration), nameof(WorldGeneration.GetRunSettingBool), new[] { typeof(string) });
        var gate = AccessTools.Method(typeof(WorldGeneration_StartChallenges_MultiplayerPatch), nameof(UseVanillaSetting));
        foreach (var instruction in instructions) {
            if (instruction.Calls(vanilla)) {
                instruction.opcode = OpCodes.Call;
                instruction.operand = gate;
            }
            yield return instruction;
        }
    }

    static bool UseVanillaSetting(string key) =>
        (!Net.IsRunning || (key != "mindwiped" && key != "zeroskills" && key != "blind" && key != "amputee")) &&
        WorldGeneration.GetRunSettingBool(key);

    static void Postfix(WorldGeneration __instance) {
        if (Net.IsServer && !SaveSystem.loadedRun && PlayerCamera.main != null)
            StartChallenges.Initialize(PlayerCamera.main.body);
    }
}

#endif

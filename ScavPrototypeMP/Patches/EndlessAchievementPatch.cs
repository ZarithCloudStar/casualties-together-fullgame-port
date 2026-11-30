#if FULLGAME
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace Together;

// Endless travel still uses the native BlueHeart coroutine. Select its
// activator on the host and retain that body through the loop's commit.
[HarmonyPatch(typeof(BlueHeart), "Update")]
internal static class EndlessAchievementPatch {
    static readonly ConditionalWeakTable<BlueHeart, Body> Activators = new();
    internal static readonly MethodInfo NativeBody = AccessTools.PropertyGetter(typeof(BlueHeart), "body");
    internal static readonly MethodInfo EventBody = AccessTools.Method(typeof(EndlessAchievementPatch), nameof(GetEventBody));

    internal static Body GetActivator(BlueHeart heart) =>
        Activators.TryGetValue(heart, out var body) ? body : null;

    static Body GetEventBody(BlueHeart heart) {
        var actor = GetActivator(heart);
        return actor != null ? actor : heart.body;
    }

    static bool CanStart(BlueHeart heart) {
        if (!Net.IsRunning || !WorldGeneration.GetRunSettingBool("endless")) return heart.canStartCutscene;
        if (!Net.IsServer || WorldGeneration.world.doingRegen) return false;

        Body activator = null;
        float closest = 10f * 10f;
        foreach (var player in ScavPlayer.AllLivingPlayers) {
            if (player == null) continue;
            var body = player.body;
            if (body == null || !body.standing || (!player.IsLocal && player.ServerPlayerState?.is_loaded_in != true)) continue;
            float distance = (body.transform.position - heart.transform.position).sqrMagnitude;
            if (distance >= closest) continue;
            closest = distance;
            activator = body;
        }
        if (activator == null) return false;
        Activators.Remove(heart);
        Activators.Add(heart, activator);
        return true;
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var codes = instructions.ToList();
        var nativeStart = AccessTools.PropertyGetter(typeof(BlueHeart), "canStartCutscene");
        var freeze = AccessTools.Field(typeof(Body), nameof(Body.forceNoMovement));
        for (int i = 0; i < codes.Count; i++) {
            if (codes[i].Calls(nativeStart))
                codes[i].operand = AccessTools.Method(typeof(EndlessAchievementPatch), nameof(CanStart));
            if (i + 2 < codes.Count && codes[i].Calls(NativeBody) && codes[i + 2].StoresField(freeze))
                codes[i].operand = EventBody;
        }
        return codes;
    }
}

[HarmonyPatch]
internal static class EndlessAchievementCompletion {
    static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(BlueHeart), nameof(BlueHeart.Cutscene)));

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
        var codes = instructions.ToList();
        var cameraBody = AccessTools.Field(typeof(PlayerCamera), nameof(PlayerCamera.body));
        var heart = AccessTools.Field(__originalMethod.DeclaringType, "<>4__this");
        for (int i = codes.Count - 1; i >= 0; i--) {
            var code = codes[i];
            if (code.Calls(EndlessAchievementPatch.NativeBody)) {
                code.operand = EndlessAchievementPatch.EventBody;
            } else if (code.LoadsField(cameraBody)) {
                // Native loop dialogue uses PlayerCamera.main.body directly.
                code.opcode = OpCodes.Pop;
                code.operand = null;
                codes.InsertRange(i + 1, new[] {
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldfld, heart),
                    new CodeInstruction(OpCodes.Call, EndlessAchievementPatch.EventBody)
                });
            }
        }
        return AchievementCall.Route(codes, MPAchievement.ROUNDANDROUNDWEGO, new[] {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Ldfld, heart),
            new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(EndlessAchievementPatch), nameof(EndlessAchievementPatch.GetActivator)))
        });
    }
}
#endif

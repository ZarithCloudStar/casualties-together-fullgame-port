#if FULLGAME
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Together;

// Replace only the achievement call, keeping vanilla's exact outcome and RNG.
internal static class AchievementCall {
    internal static readonly MethodInfo Unlock = AccessTools.Method(typeof(SteamManager), nameof(SteamManager.TryUnlockAchievement));
    internal static readonly MethodInfo Delay = AccessTools.Method(typeof(PlayerCamera), nameof(PlayerCamera.DoAchievementDelayed));
    internal static readonly FieldInfo LimbBody = AccessTools.Field(typeof(Limb), nameof(Limb.body));

    internal static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> instructions, MPAchievement achievement,
            CodeInstruction[] loadBody, bool delayed = false) {
        string id = achievement.ToString();
        var codes = instructions.ToList();
        var source = delayed ? Delay : Unlock;
        int offset = delayed ? 1 : 2;
        for (int call = offset; call < codes.Count; call++) {
            if (!codes[call].Calls(source) || !LoadsId(codes[call - offset], id)) continue;
            codes[call].opcode = OpCodes.Call;
            codes[call].operand = AccessTools.Method(typeof(MultiplayerAchievements),
                delayed ? nameof(MultiplayerAchievements.FromVanillaDelayed) : nameof(MultiplayerAchievements.FromVanilla));
            loadBody[0].MoveLabelsFrom(codes[call]);
            loadBody[0].MoveBlocksFrom(codes[call]);
            codes.InsertRange(call, loadBody);
            return codes;
        }
        log.error("[achievement] Vanilla call site missing for " + id);
        return codes;
    }

    internal static bool LoadsId(CodeInstruction code, string id) =>
        code.opcode == OpCodes.Ldstr && Equals(code.operand, id);

    internal static CodeInstruction[] BodyFromLocal(MethodBase method, int index, Type type, FieldInfo field = null) {
        // These slots are shared by the shipping reference and the 1.0.2 Steam assembly.
        var locals = method.GetMethodBody().LocalVariables;
        if (index >= locals.Count || locals[index].LocalType != type) {
            log.error("[achievement] Vanilla body local changed in " + method);
            return new[] { new CodeInstruction(OpCodes.Ldnull) };
        }
        var load = new CodeInstruction(OpCodes.Ldloc_S, (byte)index);
        return field == null ? new[] { load } : new[] { load, new CodeInstruction(OpCodes.Ldfld, field) };
    }
}

[HarmonyPatch]
internal static class AchievementImmediateEvents {
    static IEnumerable<MethodBase> TargetMethods() {
        yield return AccessTools.Method(typeof(Body), nameof(Body.TryLastStand));
        yield return AccessTools.Method(typeof(SelfHarmer), nameof(SelfHarmer.AttemptHarm));
        yield return AccessTools.Method(typeof(CustomItemBehaviour), nameof(CustomItemBehaviour.Update));
        yield return AccessTools.Method(typeof(Item), nameof(Item.Defibrillate));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
        var type = __originalMethod.DeclaringType;
        if (type == typeof(Body)) {
            return AchievementCall.Route(instructions, MPAchievement.ITREFUSED, new[] {
                new CodeInstruction(OpCodes.Ldarg_0)
            });
        }
        if (type == typeof(SelfHarmer)) {
            return AchievementCall.Route(instructions, MPAchievement.WHATHAVEIDONE, new[] {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(type, "body"))
            });
        }
        if (type == typeof(CustomItemBehaviour)) {
            return AchievementCall.Route(instructions, MPAchievement.CONSEQUENCES,
                AchievementCall.BodyFromLocal(__originalMethod, 1, typeof(Limb), AchievementCall.LimbBody));
        }
        return AchievementCall.Route(instructions, MPAchievement.DEADMANWALKING, new[] {
            new CodeInstruction(OpCodes.Ldarg_1),
            new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(Item.DefibInfo), nameof(Item.DefibInfo.limb))),
            new CodeInstruction(OpCodes.Ldfld, AchievementCall.LimbBody)
        });
    }
}

[HarmonyPatch]
internal static class AchievementEpinephrineEvents {
    static FieldInfo PatientField(Type closure) => AccessTools.Field(closure, "limb") ?? AccessTools.Field(closure, "body");

    static IEnumerable<MethodBase> TargetMethods() {
        // The compiler-generated closure names changed between game releases.
        foreach (var closure in typeof(Liquids).GetNestedTypes(BindingFlags.NonPublic)) {
            var patient = PatientField(closure);
            if (patient == null || (patient.FieldType != typeof(Limb) && patient.FieldType != typeof(Body))) continue;
            foreach (var method in AccessTools.GetDeclaredMethods(closure)) {
                if (method.IsStatic || method.ReturnType != typeof(void) || method.GetParameters().Length != 0) continue;
                if (PatchProcessor.GetOriginalInstructions(method).Any(code => AchievementCall.LoadsId(code, nameof(MPAchievement.DEADMANWALKING))))
                    yield return method;
            }
        }
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
        var patient = PatientField(__originalMethod.DeclaringType);
        var loadBody = new List<CodeInstruction> {
            new(OpCodes.Ldarg_0),
            new(OpCodes.Ldfld, patient)
        };
        if (patient.FieldType == typeof(Limb)) loadBody.Add(new CodeInstruction(OpCodes.Ldfld, AchievementCall.LimbBody));
        return AchievementCall.Route(instructions, MPAchievement.DEADMANWALKING, loadBody.ToArray());
    }
}

[HarmonyPatch]
internal static class AchievementSurvivalEvents {
    static IEnumerable<MethodBase> TargetMethods() {
        yield return AccessTools.Method(typeof(SpiderHandlerTBE), nameof(SpiderHandlerTBE.DamageLimb));
        yield return AccessTools.Method(typeof(TurretScript), nameof(TurretScript.Shoot));
    }

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod) {
        if (__originalMethod.DeclaringType == typeof(SpiderHandlerTBE)) {
            return AchievementCall.Route(instructions, MPAchievement.TISBUTASCRATCH, new[] {
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Ldfld, AchievementCall.LimbBody)
            }, delayed: true);
        }
        return AchievementCall.Route(instructions, MPAchievement.AINTTHATAKICKTOTHEHEAD,
            AchievementCall.BodyFromLocal(__originalMethod, 7, typeof(Body)), delayed: true);
    }
}

[HarmonyPatch(typeof(CrystalEnemy), "Start")]
internal static class AchievementManifestationEvent {
    static readonly ConditionalWeakTable<CrystalEnemy, Body> Spawners = new();

    // CrystalSync's contact or attack scope is available at Awake, before the
    // native Start increments the active manifestation count.
    internal static void RememberSpawner(CrystalEnemy enemy) {
        if (Net.IsServer && CrystalSync.TriggerBody != null)
            Spawners.Add(enemy, CrystalSync.TriggerBody);
    }

    static void Postfix(CrystalEnemy __instance) {
        if (!MultiplayerAchievements.ServerCanAward || CrystalEnemy.enemyCount < 6) return;
        if (!Spawners.TryGetValue(__instance, out var actor)) {
            actor = CrystalSync.EnemyTarget(__instance);
            // Unscoped spawns can only be attributed to a player the new enemy can engage.
            if (actor == null || !actor.alive ||
                (actor.transform.position - __instance.transform.position).sqrMagnitude >= 64f * 64f) return;
        }
        MultiplayerAchievements.ServerAward(actor, MPAchievement.CENTEROFATTENTION);
    }
}
#endif

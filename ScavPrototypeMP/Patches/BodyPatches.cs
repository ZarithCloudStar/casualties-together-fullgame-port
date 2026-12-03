using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteEntitySystem;
using LiteNetLib;
using LiteNetLib.Utils;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using Unity.VisualScripting;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Together;





[HarmonyPatch(typeof(MindwipeScript), nameof(MindwipeScript.Start))]
public static class MindwipeScript_Start_MultiplayerPatch {
    static bool Prefix(MindwipeScript __instance) {
        if (!Net.IsRunning) return true;

        var body = __instance.GetComponent<Body>();
        if (body.IsBodyLocal()) { // do the sequence end sound
            if (ScavPlayer.LocalPlayer != null) {
                if (ScavPlayer.LocalPlayer.TryGetNetBody(out var nb))
                    nb.SetNetHealthSyncIgnoreTime(1f);
            }
            return true;
        } else {
            if (__instance.active) {
                return false;
            }
            __instance.StartCoroutine("WipeRoutine"); // only do the mindwipe sequence
            return false;
        }
    }
}
[HarmonyPatch(typeof(MindwipeScript), nameof(MindwipeScript.WipeRoutine))]
public static class MindwipeScript_WipeRoutine_MultiplayerPatch {

    class MindwipeMPTracker : MonoBehaviour {
        public GameObject go;
        void Update() {
            if (!TryGetComponent<MindwipeScript>(out var mw)) {
                if (go != null) {
                    Destroy(go);
                }
                if (this != null) {
                    Destroy(this);
                }
            }
        }
    }

    public static IEnumerator Copypasted_WipeRoutine(MindwipeScript __instance) {
#if FULLGAME
        bool startedWipe = !__instance.active;
#endif
        yield return new WaitForSeconds(2f);
        var body = __instance.GetComponent<Body>();
        float timer = 0f;
        Limb[] limbs;
        while (timer < 3f) {
            body.Ragdoll();
            body.shock = 20f;
            body.hearingLoss += Time.deltaTime * 50f;
            if (body.IsBodyLocal())
                PlayerCamera.main.bonusAbber += Time.deltaTime * 8f;
            limbs = body.limbs;
            foreach (Limb obj in limbs) {
                obj.rb.angularVelocity += Random.Range(-400f, 400f);
                obj.rb.velocity += Random.insideUnitCircle * 2f;
                obj.pain += Time.deltaTime * 100f;
            }
            timer += Time.deltaTime;
            yield return null;
        }
        limbs = body.limbs;
        for (int i = 0; i < limbs.Length; i++) {
            limbs[i].pain = 0f;
        }
        body.consciousness = 0f;
        body.energy = 0f;
        body.sleeping = true;
        body.hearingLoss = 80f;
        body.strokeAmount = 0f;
        if (body.alive) {
            body.brainHealth += 50f;
        }
        body.skills.INT = 0;
        body.skills.expINT = 0f;
        body.skills.UpdateExpBoundaries();

        // Vanilla clears Recipes.recipes[i].hasMadeBefore on the wiped body's
        // client. In MP that table is a per-player projection, so clear the
        // victim's authoritative set (and push the empty set to them).
        if (Net.IsServer && body.TryGetNetBody(out var wiped))
            PlayerCheckpoint.ClearCrafted(wiped);
        else if (Net.IsClient && body.IsBodyLocal())
            PlayerCheckpoint.ClearClientCrafted();

        if (body.IsBodyLocal()) {
            MusicManager.main.StopSong();
            var vign = GameObject.Instantiate(Resources.Load("Special/MindwipeVignette"), PlayerCamera.main.mainCanvas.transform) as GameObject;
            vign.transform.SetAsFirstSibling();
            vign.AddComponent<MindwipeMPTracker>().go = vign;
        }
        __instance.active = true;
#if FULLGAME
        if (startedWipe)
            MultiplayerAchievements.ServerAward(body, MPAchievement.MINDWIPE);
#endif
    }


    static bool Prefix(MindwipeScript __instance, ref IEnumerator __result) {
        if (!Net.IsRunning) return true;

        __result = Copypasted_WipeRoutine(__instance);
        return false;
    }
}










[HarmonyPatch(typeof(Skills), nameof(Skills.CheckForLevelUp))]
public static class Skills_CheckForLevelUp_MultiplayerPatch {
    static void Prefix(Skills __instance, ref int level, ref float xp, ref int xpToLevel) {
        if (xp >= (float)(int.MaxValue - 1)) { // fix level overflow crash 
            xp = (int.MaxValue - 100);
        } else if (xp < 0) {
            xp = (int.MaxValue / 2);
        }
    }
    static void Postfix(Skills __instance, ref bool __result) {
        if (!Net.IsRunning) return;
        foreach (var item in ScavPlayer.BodyToPlayerDict.Keys) {
            if (item.skills == __instance) {
                if (!Util.IsBodyLocal(item)) {
                    __result = false; // it shouldnt cause any problems, it only triggers the visuals, sound and alert
                }
                break;
            }
        }
    }
}



[HarmonyPatch(typeof(Skills), nameof(Skills.UpdateExpBoundaries))]
static class Skills_UpdateExpBoundaries_MultiplayerPatch {
    static void Postfix(Skills __instance) {  // fix level overflow crash 
        if (__instance.maxSTR < 0) {
            __instance.maxSTR = int.MaxValue;
        }
        if (__instance.maxINT < 0) {
            __instance.maxINT = int.MaxValue;
        }
        if (__instance.maxRES < 0) {
            __instance.maxRES = int.MaxValue;
        }
    }
}




[HarmonyPatch(typeof(Skills), nameof(Skills.AddExp))]
internal static class SkillSync {
    const string MessageName = "together.passive-skill";
    const float FlushGap = 0.5f;
    const float GrantCap = 5000f;
    const float DedupeWindow = 2f;

    struct ExpState {
        public ScavPlayer owner;
        public float before;
        public int level;
    }

    struct Stamp {
        public int stat;
        public float amount;
        public float until;
    }

    static readonly ConditionalWeakTable<Skills, List<Stamp>> recentHostGrants = new();
    static readonly float[] pending = new float[3];
    static ScavPlayer pendingOwner;
    static Skills pendingSkills;
    static Skills hostAwardSkills;
    static bool hostAwardMayBePredicted;
    static float nextFlush;
    static bool registered;

    [CTPostInit]
    static void Register() {
        if (registered) return;
        Multiplayer.RegisterCustomServerReceiver(MessageName, OnPassiveSkill);
        registered = true;
    }

    internal static void Reset() {
        ClearPending();
        recentHostGrants.Clear();
    }

    static void ClearPending() {
        Array.Clear(pending, 0, pending.Length);
        pendingOwner = null;
        pendingSkills = null;
    }

    internal static void TickFlush() {
        if (pendingSkills != null && Time.unscaledTime >= nextFlush)
            Flush();
    }

    // Preserve vanilla presentation on the host and client prediction of host awards.
    internal static void AllowHostVanilla(Body body, int stat, Action award, bool forceHealth = true, bool clientPredicted = true) {
        Skills skills = body.skills;
        Skills previous = hostAwardSkills;
        bool previousPredicted = hostAwardMayBePredicted;
        bool sync = forceHealth && Net.IsRunning && Net.IsServer && skills != null;
        float before = sync ? ExpOf(skills, stat) : 0f;
        hostAwardSkills = skills;
        hostAwardMayBePredicted = clientPredicted;
        try {
            award();
        } finally {
            hostAwardSkills = previous;
            hostAwardMayBePredicted = previousPredicted;
        }
        if (sync && ExpOf(skills, stat) > before && body.TryGetNetBody(out var nb))
            MedicalSync.ForceHealth(nb);
    }

    internal static void HostGrant(Body body, int stat, float xp, bool forceHealth = true, bool clientPredicted = true) {
        if (body == null || body.skills == null || !ValidGrant(xp)) return;
        AllowHostVanilla(body, stat, () => body.skills.AddExp(stat, xp), forceHealth, clientPredicted);
    }

    static bool Prefix(Skills __instance, int stat, float xp, out ExpState __state) {
        __state = default;
        if (!Net.IsRunning || stat < 0 || stat > 2) return true;

        ScavPlayer owner = FindOwner(__instance);
        if (owner == null) return true;

        bool hostAward = hostAwardSkills == __instance;
        bool swingAward = Body_Attack_MultiplayerPatch.IsSwingXp(__instance, stat);
        if (Net.IsServer && !owner.IsLocal) {
            if (hostAward || swingAward) {
                bool applied = ApplyQuiet(__instance, stat, xp);
                if (applied && hostAward && hostAwardMayBePredicted)
                    RememberHostGrant(__instance, stat, xp);
            }
            return false;
        }

        if (Net.IsConnected && Net.IsClient && owner.IsLocal && !hostAward && !swingAward) {
            __state.owner = owner;
            __state.before = ExpOf(__instance, stat);
            __state.level = LevelOf(__instance, stat);
        }
        return true;
    }

    static void Postfix(Skills __instance, int stat, ExpState __state, bool __runOriginal) {
        if (!__runOriginal || __state.owner == null) return;

        // Vanilla overwrites its XP argument with the scaled grant. Recover the base
        // from the bar delta so Dune's 0.5 INT multiplier is applied once on the host.
        float multiplier = Skills.xpGainMult * StatMultiplier(__instance, stat);
        if (multiplier <= 0f || !Util.IsFinite(multiplier)) return;
        float gained = (ExpOf(__instance, stat) - __state.before) / multiplier;
        if (!ValidGrant(gained)) return;

        if (pendingOwner != __state.owner || pendingSkills != __instance) {
            ClearPending();
            pendingOwner = __state.owner;
            pendingSkills = __instance;
            nextFlush = Time.unscaledTime + FlushGap;
        }
        pending[stat] += Mathf.Min(gained, GrantCap);
        if (gained >= 1f || LevelOf(__instance, stat) > __state.level)
            Flush();
    }

    static ScavPlayer FindOwner(Skills skills) {
        var local = ScavPlayer.LocalPlayer;
        if (local != null && local.body != null && local.body.skills == skills)
            return local;
        foreach (var pair in ScavPlayer.BodyToPlayerDict) {
            if (pair.Key != null && pair.Key.skills == skills)
                return pair.Value;
        }
        return null;
    }

    static float ExpOf(Skills skills, int stat) => stat switch {
        0 => skills.expSTR,
        1 => skills.expRES,
        _ => skills.expINT,
    };

    static int LevelOf(Skills skills, int stat) => stat switch {
        0 => skills.STR,
        1 => skills.RES,
        _ => skills.INT,
    };

    static float StatMultiplier(Skills skills, int stat) => stat switch {
        0 => skills.STRGainMult,
        1 => skills.RESGainMult,
        _ => skills.INTGainMult,
    };

    static bool ValidGrant(float xp) => xp > 0f && Util.IsFinite(xp);

    static void Flush() {
        if (Net.IsConnected && Net.IsClient && pendingOwner == ScavPlayer.LocalPlayer &&
            pendingOwner != null && pendingOwner.body != null && pendingOwner.body.skills == pendingSkills) {
            var writer = Multiplayer.CreateNamedWriter(MessageName);
            writer.Put(Mathf.Min(pending[0], GrantCap));
            writer.Put(Mathf.Min(pending[1], GrantCap));
            writer.Put(Mathf.Min(pending[2], GrantCap));
            Net.Client_Send(DeliveryMethod.ReliableUnordered, writer);
        }
        ClearPending();
    }

    static void OnPassiveSkill(ScavPlayer player, NetDataReader reader) {
        if (!Net.IsServer || player == null || player.IsLocal || player.body == null ||
            player.body.skills == null || reader.AvailableBytes != 3 * sizeof(float)) return;

        Skills skills = player.body.skills;
        bool changed = false;
        for (int stat = 0; stat < pending.Length; stat++) {
            float xp = reader.GetFloat();
            if (ValidGrant(xp) && xp <= GrantCap && !ConsumeHostGrant(skills, stat, xp))
                changed |= ApplyQuiet(skills, stat, xp);
        }
        if (changed)
            MedicalSync.ForceHealth(player.netBody);
    }

    static bool ApplyQuiet(Skills skills, int stat, float xp) {
        if (!ValidGrant(xp)) return false;
        xp *= Skills.xpGainMult;
        xp *= StatMultiplier(skills, stat);
        if (!ValidGrant(xp)) return false;

        switch (stat) {
            case 0:
                skills.expSTR += xp;
                skills.CheckForLevelUp(ref skills.STR, skills.expSTR, ref skills.maxSTR);
                break;
            case 1:
                skills.expRES += xp;
                skills.CheckForLevelUp(ref skills.RES, skills.expRES, ref skills.maxRES);
                break;
            case 2:
                skills.expINT += xp;
                skills.CheckForLevelUp(ref skills.INT, skills.expINT, ref skills.maxINT);
                break;
        }
        return true;
    }

    static void RememberHostGrant(Skills skills, int stat, float xp) {
        if (xp < 1f || xp > GrantCap) return;
        var grants = recentHostGrants.GetOrCreateValue(skills);
        float now = Time.unscaledTime;
        grants.RemoveAll(grant => grant.until < now);
        grants.Add(new Stamp { stat = stat, amount = xp, until = now + DedupeWindow });
    }

    static bool ConsumeHostGrant(Skills skills, int stat, float xp) {
        if (xp < 1f || !recentHostGrants.TryGetValue(skills, out var grants)) return false;
        float now = Time.unscaledTime;
        grants.RemoveAll(grant => grant.until < now);
        for (int i = 0; i < grants.Count; i++) {
            var grant = grants[i];
            if (grant.stat != stat || Mathf.Abs(grant.amount - xp) >= 0.05f) continue;
            grants.RemoveAt(i);
            return true;
        }
        return false;
    }
}



[HarmonyPatch(typeof(PantSound), nameof(PantSound.Bark))]
static class PantSound_Bark_MultiplayerPatch {
    static void Postfix(PantSound __instance) {
        if (!Net.IsRunning) return;

        if (__instance.body != null && __instance.body.TryGetNetBody(out var nb)) {
            nb.lastTimeBark = Time.realtimeSinceStartupAsDouble;
        }
    }
}





[HarmonyPatch(typeof(Body), nameof(Body.Jump))]
static class Body_Jump_MultiplayerPatch {
    struct preJumpState {
        public bool last_wantsJumpInput;
        public bool last_reserved1;
    }

    static bool Prefix(Body __instance, ref preJumpState __state) {
        __state.last_wantsJumpInput = PlayerCamera.main.wantsJumpInput;

        if (__instance.TryGetComponent(out NetBody nb)) {
            nb.StopPiggyback(); // jump to cancel piggyback
        }
        return true;
    }
    static void Postfix(Body __instance, ref preJumpState __state) {

        if (__instance.IsBodyLocal()) {
            if (!PlayerCamera.main.wantsJumpInput) { // actually jumped 
                if (Net.IsRunning && Net.IsClient && Util.IsWorldGenerated())
                    Multiplayer.Client_SendSimpleMessageToServer((byte)NetmsgId.SERVER_PlayerJump, false);
            }
        } else { 
            PlayerCamera.main.wantsJumpInput = __state.last_wantsJumpInput;

        }
        if (Net.IsServer) {
            if (__instance.TryGetComponent(out NetBody nb) && nb.syncBody != null) {
                
                var writer = Net.CreateWriter(NetmsgId.CLIENT_PlayerJumpRelay);
                writer.Put(nb.netId);
                Net.Server_SendToClients(DeliveryMethod.Unreliable, writer, ServerMain.GetListOfClientIdsExceptThisAndHost(nb));
                // WRITER END;

            }
        }
    }
}




[HarmonyPatch(typeof(Body), nameof(Body.HandlePeriodicChecks))]
public static class Body_HandlePeriodicChecks_MultiplayerPatch {

        // remote bodies share synced brainHealth; vanilla braindamagefx drives PlayerCamera.main
        // (craft / wound / radial / timescale / etc) so other players' damage was opening local UI.
        struct PeriodicState {
            public bool halfMinuteTick;
            public bool suppressedBrainFx;
            public bool savedForceNoMovement;
        }

        static void Prefix(Body __instance, ref PeriodicState __state) {
            Body body = __instance;

            __state = new PeriodicState {
                halfMinuteTick = body.halfMinuteCheckTime + Time.deltaTime > 30f,
            };

            if (!Net.IsRunning || !__state.halfMinuteTick || body.brainHealth >= 95f) {
                return;
            }

            if (Util.IsBodyLocal(body)) {
                // reenable flash brain for local player (cuz i overriden it with the patch)
                if (body.consciousness > 20f && (double)UnityEngine.Random.value > (double)body.brainHealth * 0.01 && !PlayerCamera.main.lastStandPanel.activeSelf) {
                    if (!UIInGame.SpectatorModeActive) {
                        PlayerCamera.main.ForceFlashBrain();
                    }
                }
                return;
            }

            // vanilla gate: brainHealth < 95 && braindamagefx && !forceNoMovement
            __state.savedForceNoMovement = body.forceNoMovement;
            body.forceNoMovement = true;
            __state.suppressedBrainFx = true;
        }

        static void Postfix(Body __instance, ref PeriodicState __state) {
            Body body = __instance;

            if (__state.suppressedBrainFx) {
                body.forceNoMovement = __state.savedForceNoMovement;
            }

            if (!Net.IsRunning || !__state.halfMinuteTick || Util.IsBodyLocal(body)) {
                return;
            }

            // belt-and-suspenders if any FX still leaked before the suppress
            if (PlayerCamera.main != null && PlayerCamera.main.threatMusicTime == 8f) {
                PlayerCamera.main.threatMusicTime = 0f;
            }
        }

    }




[HarmonyPatch(typeof(Body), nameof(Body.PlaceBody))]
public static class Body_PlaceBody_MultiplayerPatch {
public static bool ShouldKeepLayerXOffset() => !Util.GameIsFull() && Multiplayer.rules.LayerFinishKeepXOffset && WorldGeneration.world != null && !WorldGeneration.world.doPod;

    public static bool has_spawn_location = false;
    public static Vector2 SpawnLocation = new Vector2(0,500);

#if FULLGAME
    internal static bool IsValidLayerSpawn(Vector2 point) {
        var world = WorldGeneration.world;
        return world != null && !float.IsNaN(point.x) && !float.IsInfinity(point.x) &&
            !float.IsNaN(point.y) && !float.IsInfinity(point.y) &&
            Mathf.Abs(point.x) <= world.halfWidth && Mathf.Abs(point.y) <= world.halfHeight;
    }

    // Called only after server placement, or after a generated-world timeout.
    // Never use a corpse/old layer pose; the vanilla scan owns layers 10/11 too.
    internal static bool EnsureLayerSpawn(string reason) {
        if (!Net.IsServer || WorldGeneration.world == null) return false;
        if (has_spawn_location && IsValidLayerSpawn(SpawnLocation)) return true;
        has_spawn_location = false;
        if (Util.IsTutorialWorld()) return false; // SandboxMode publishes its room.
        try {
            var point = Util.PlaceBody_FindSpawnLocation(0f);
            if (!IsValidLayerSpawn(point)) throw new InvalidOperationException("Invalid layer-start position: " + point);
            SpawnLocation = point;
            has_spawn_location = true;
            log.warn($"[spawn] layer-start fallback layer={WorldGeneration.world.biomeDepth} reason={reason} at={point:F3}");
            return true;
        } catch (Exception ex) {
            log.error("[spawn] layer-start fallback failed: " + ex);
            return false;
        }
    }
#endif

    static Vector2 ogcampos;
    static Vector2 ogbodypos;

    static bool Prefix(Body __instance) {
        if (!Net.IsRunning) return true;

        ogbodypos = __instance.transform.position;
        ogcampos = PlayerCamera.main.transform.position;

        // Clients already received the server teleport in WorldPlacePlayer.
        // Never run vanilla Find(ENDLABSPAWN) or a local terrain scan here.
        if (Net.IsClient) return false;
#if FULLGAME
        if (Util.GameIsFull() && WorldGeneration.world.biomeDepth >= 10 && WorldGeneration.world.biomeDepth <= 11) {
            __instance.transform.position = Util.PlaceBody_FindSpawnLocation(0f, __instance.origColSize);
            PlayerCamera.main.transform.position = __instance.transform.position;
            log.l($"[spawn] server layer={WorldGeneration.world.biomeDepth} vanilla final-layer spawn={__instance.transform.position}");
            return false;
        }
#endif

        if (!Util.GameIsFull() && Multiplayer.rules.LayerFinishKeepXOffset && ScavPlayer.TryGetLocalNetBody(out var pb) && Net.IsServer && ScavPlayer.LocalPlayer.IsAlive()) {
            pb.SetBodyPosition(Util.PlaceBody_FindSpawnLocation(ScavPlayer.LocalPlayer.ServerPlayerState.layer_transition_x_offset));
            return false;
        }

        return true;
    }
    static void Postfix(Body __instance) {
        if (!Net.IsRunning) return;
        var body = __instance;
        if (body.IsBodyLocal()) {
            if (Net.IsClient) {
                __instance.transform.position = ogbodypos;
            } else {
#if FULLGAME
                // PlaceBody may still be invoked on a dead local body. Its pose
                // is not an authoritative living-player spawn and must not fan
                // out to every guest (including saved poses / spectators).
                if (Util.GameIsFull() && (!body.alive || !IsValidLayerSpawn(body.transform.position))) return;
#endif
                has_spawn_location = true;
#if FULLGAME
                if (Layer10Spawn.Applies) {
                    // The native finish still has to create the pod at this point.
                    if (!Layer10Spawn.Ready) SpawnLocation = body.transform.position;
                    return;
                }
#endif
                foreach (var item in NetBody.all_instances) {
                    if (item.IsPlayer && !item.IsBodyLocal() && item.syncBody != null) {
#if FULLGAME
                        if (Util.GameIsFull() && item.plr.ServerPlayerState.spawn_placement_completed) continue;
#endif
                        item.plr.ResetEntropy();
#if FULLGAME
                        if (Util.GameIsFull()) {
                            item.plr.Server_TeleportCharacter(body.transform.position);
                            log.l($"[spawn] server placed player={item.plr.GetPersistentId()} layer={WorldGeneration.world.biomeDepth} at={body.transform.position}");
                            continue;
                        }
#endif
                        item.SetBodyPosition(new Vector2(item.transform.position.x, body.transform.position.y));
                    }
                }
            }

            SpawnLocation = body.transform.position;
        } else {
            ogcampos = PlayerCamera.main.transform.position;
        }

#if !RELEASE && false
        KrokoshaScavMultiConsoleCommands.SpawnThingOnPlayer("fentanyl", body, true);
        KrokoshaScavMultiConsoleCommands.SpawnThingOnPlayer("combatpen", body, true);
        KrokoshaScavMultiConsoleCommands.SpawnThingOnPlayer("mp3player", body, true);
#endif

    }
}






// TryLastStand is server-authoritative
[HarmonyPatch(typeof(Body), nameof(Body.TryLastStand))]
public static class Body_TryLastStand_MultiplayerPatch {

    public static void ForceLastStand(this Body b) {
        force = true;
        b.lastHappiness[9] = 100;
        b.TryLastStand();
        force = false;
    }


    // the call for laststand sequence
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
        var codes = new List<CodeInstruction>(instructions);

        bool didit = false;

        for (int i = 0; i < codes.Count - 6; i++) {
            if (
                codes[i].opcode == OpCodes.Ldsfld &&

                codes[i + 1].opcode == OpCodes.Ldsfld &&

                codes[i + 2].opcode == OpCodes.Callvirt &&
                codes[i + 2].operand is MethodInfo method &&
                method.Name == nameof(PlayerCamera.LastStandSequence) &&

                codes[i + 3].opcode == OpCodes.Callvirt &&
                codes[i + 3].operand is MethodInfo method2 &&
                method2.Name == "StartCoroutine" &&

                codes[i + 4].opcode == OpCodes.Pop
            ) {
                var ci = new CodeInstruction(OpCodes.Nop);
                ci.MoveLabelsFrom(codes[i]);

                codes.RemoveRange(i, 5);


                codes.Insert(i, ci);

                i += 1;


                didit = true;
#if DEBUG 
                Plugin.log.LogInfo($"Body_TryLastStand_MultiplayerPatch transpiler: succesfully patched. ");
#endif
            }
        }

        if (!didit) {
            Plugin.log.LogError($"Body_TryLastStand_MultiplayerPatch transpiler: Not a single pattern was found :(  ");
        }

        return codes;
    }




    static bool force = false;

    static bool Prefix(Body __instance, ref bool __state) {
        __state = false;

        if (!__instance.succesfullyRolledLastStand && Util.IsBodyLocal(__instance)) {
            __state = true;
        }
        if (Net.IsRunning) {
            if (!Multiplayer.rules.LastStandAllowed) {
                return false;
            }

            if (Multiplayer.IsNetworkActiveAndIsServer()) {
            } else {
                // client cant roll this
                if (!force) {
                    return false;
                }
            }
            __instance.GetCoUtilsInstance().SelectForMPOverride();
        }

        force = false;
        return true;
    }
    static void Postfix(Body __instance, ref bool __state) {
        CoUtilsMultiplayer.DeselectMPOverride();

        if (__state && __instance.succesfullyRolledLastStand) {

            if (__instance.succesfullyRolledLastStand && Net.IsRunning) {
                Plugin.log.LogInfo($"{ScavPlayer.LocalPlayer.playerName}, rolled Last Stand succesfully. ");
            } else {
                Plugin.log.LogInfo($"Server host character rolled Last stand. outcome: {__instance.succesfullyRolledLastStand} ");
            }

            //OG: Body.TryLastStand V5t3
            PlayerCamera.main.StartCoroutine(PlayerCamera.main.LastStandSequence());

        } else if (Multiplayer.IsNetworkActiveAndIsServer()) {
            if (__instance.TryGetNetPlayer(out var plr)) {
                if (__instance.succesfullyRolledLastStand) {
                    Plugin.log.LogInfo($"{plr.playerName}, rolled Last Stand succesfully ");
                } else {
                    Plugin.log.LogInfo($"Server rolled Last stand for {plr.playerName} outcome: {__instance.succesfullyRolledLastStand} ");
                }

                MedicalSync.Server_SendCharacterHealth(plr.netBody);
            }
        }

    }
}










[HarmonyPatch(typeof(Body), nameof(Body.DoWorkout))]
public static class Body_DoWorkout_MultiplayerPatch {


    [HarmonyReversePatch]
    public static IEnumerator DoWorkout(object instance, Body.WorkoutType type) {
        throw new NotImplementedException();
    }


    public static bool Prefix(Body __instance, Body.WorkoutType type, ref IEnumerator __result) {
        __result = Patched_DoWorkout(__instance, type);
        return false;
    }

    // Body.DoWorkout refuses to switch away from the current exercise (and the
    // other preconditions below). The old patch sent the new type before that
    // early return, so the host copy could start planks while the local body
    // stayed in push-ups; its stamina/oxygen sync then made the rates disagree.
    public static bool CanStartWorkout(Body body) {
        return body != null && !body.exercising && body.rb != null
            && body.rb.velocity.magnitude <= 1f && body.standing
            && body.attackCooldown <= 0f && body.currentClimbable == null;
    }

    public static IEnumerator Patched_DoWorkout(object instance, Body.WorkoutType type) {
        var body = (Body)instance;
        if (!CanStartWorkout(body))
            yield break;

        if (Net.IsRunning) {
            if (Util.IsBodyLocal(body) && body.TryGetNetBody(out var pb)) {
                if (log.verbose) log.l($"Sending StartExcercise  {type}");

                if (Net.IsClient) {
                    Multiplayer.Client_SendSimpleMessageToServer((byte)NetmsgId.SERVER_StartExcercise, (ushort)type, true);
                } else {
                    Server_RelayStartExcercise(Net.SERVER_CLIENTID, type);
                }
            }
        }

        yield return DoWorkout(instance, type);

        if (Net.IsRunning) {
            if (body.TryGetNetBody(out var pb)) {
                if (Net.IsClient) {
                    if (body.IsBodyLocal()) {
                        if (log.verbose) log.l($"CLIENT: Sending RequestStopExcercise ");

                        Multiplayer.Client_SendSimpleMessageToServer((byte)NetmsgId.SERVER_RequestStopExcercise, true);
                    }
                } else {
                    if (log.verbose) log.l($"SERVER: Sending StopExcercise ");

                    Multiplayer.Server_SendRelayMessageToClients((byte)NetmsgId.CLIENT_StopExcercise, pb.netId, true, false);
                }
            }
        }
    }



    public static void ForceStopExcercising(Body body) {

        //OG: Body.DoWorkout V5t3  where it does the break;, attack cooldown must be above zero for it to cancel
        body.attackCooldown = Mathf.Max(body.attackCooldown, Time.deltaTime * 1.1f);
    }

    static void Server_RelayStartExcercise(knetid exorcist, Body.WorkoutType type) {

        var writer = Net.CreateWriter(NetmsgId.CLIENT_StartExcerciseRelay);
        writer.Put(exorcist);
        writer.Put((byte)type);
        Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, ServerMain.AllClientIdsExceptHost);
        // WRITER END;
    }

    [ServerReceiver((byte)NetmsgId.SERVER_StartExcercise)]
    static void ServerReceiver_StartExcercise(knetid clientId, LiteNetLib.Utils.NetDataReader reader) {
        reader.Get(out ushort yup);
        var type = (Body.WorkoutType)yup;

        if (ScavPlayer.TryGetPlayerAndBodyFromClientId(clientId, out var plr, out var body) && body.conscious && CanStartWorkout(body)) {

            body.StartCoroutine(body.DoWorkout(type));

            if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(body.transform.position, $"S: StartExcercise {plr} {type} ");


            Server_RelayStartExcercise(clientId, type);

        }
    }

    [ServerReceiver((byte)NetmsgId.SERVER_RequestStopExcercise)]
    static void Server_RequestStopExcercise(knetid clientId, LiteNetLib.Utils.NetDataReader reader) {
        if (ScavPlayer.TryGetPlayerAndBodyFromClientId(clientId, out var plr, out var body)) {

            ForceStopExcercising(body);

            if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(body.transform.position, $"S: RequestStopExcercise {plr} ");

            // itll be relayed to everyone after it stops because of the postfix
        }
    }

    [ClientReceiver((byte)NetmsgId.CLIENT_StartExcerciseRelay)]
    static void Client_StartExcercise(knetid _, LiteNetLib.Utils.NetDataReader reader) {

        reader.Get(out knetid who);
        reader.Get(out byte yup);
        var type = (Body.WorkoutType)yup;

        if (ScavPlayer.TryGetPlayerAndBodyFromClientId(who, out var plr, out var body) && !plr.IsLocal && CanStartWorkout(body)) {

            body.StartCoroutine(body.DoWorkout(type));

            if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(body.transform.position, $"C: StartExcerciseRelay {plr} {type} ");

        }
    }

    [ClientReceiver((byte)NetmsgId.CLIENT_StopExcercise)]
    static void Client_StopExcercise(knetid _, LiteNetLib.Utils.NetDataReader reader) {
#if !RELEASE
        Plugin.log.LogWarning($"Client_StopExcercise actually works lol ");
#endif

        reader.Get(out knetid who);

        if (ScavPlayer.TryGetPlayerAndBodyFromClientId(who, out var plr, out var body)) {

            ForceStopExcercising(body);

            if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(body.transform.position, $"C: StopExcercise {plr} ");
        }
    }
}





//    // remove heart thumps for remote peers

[HarmonyPatch(typeof(Body), nameof(Body.HandleCirculation))]
public static class Body_HandleCirculation_MultiplayerPatch {
    struct aaaaaaaaaeeeeeeeeeeuhh {
        public float brainHealth;
    }
    static void Prefix(Body __instance, ref aaaaaaaaaeeeeeeeeeeuhh __state) {
        __state.brainHealth = __instance.brainHealth;
        if (!Net.IsRunning) return;

        Sound_Play_MultiplayerPatch.is_the_fucking_updateheart_shit = (!__instance.TryGetNetBody(out var pb) || !((pb.IsLocal || (Util.IsInWoundView() && WoundView.view.body == __instance)) && __instance.alive));

    }
    static void Postfix(Body __instance, ref aaaaaaaaaeeeeeeeeeeuhh __state) {
        Sound_Play_MultiplayerPatch.is_the_fucking_updateheart_shit = false;

        if (!Net.IsRunning) return;

        if (__instance.TryGetComponent(out NetBody nb)) {
            if (__instance.brainDying && __instance.brainHealth < __state.brainHealth) { // if is dying from cardiac arrest 

                var nearestpossiblemedic = ScavPlayer.GetNearestConsciousPlayerToThisBody(nb);
                var last_standing = nearestpossiblemedic.Item1 == null; // no one else was found, this person is the last one

                if (!last_standing) {
                    var timediff = (float)(Time.unscaledTimeAsDouble - nb._lasttime_nobraindamage_from_circulation);

                    const float timeuntilstartdying = 15f;
                    const float timeuntilfullydying = 30f;


                    float movescale = 0f;

                    if (timediff > timeuntilfullydying) { // dying too long
                        movescale = 1;
                    } else if (timediff < timeuntilstartdying) {
                        movescale = 0;
                    } else {
                        movescale = timediff / timeuntilfullydying;
                    }

                    __instance.brainHealth = Mathf.Lerp(__state.brainHealth, __instance.brainHealth, movescale);
                }


            } else {
                nb._lasttime_nobraindamage_from_circulation = Time.unscaledTimeAsDouble;
            }
        }
    }
}




[HarmonyPatch(typeof(Body), nameof(Body.canTakeNap), MethodType.Getter)]
public static class Body_get_canTakeNap_MultiplayerPatch {

#if !RELEASE
    static bool _getter_working_announced = false;
    static void Prefix() {
        if (!_getter_working_announced) {
            _getter_working_announced = true;
            Plugin.log.LogInfo($"MethodType.Getter  is working: {new StackTrace()}");
        }
    }
#endif 


    public static bool force = false;
    public static void Postfix(Body __instance, ref bool __result) {
        if (Net.IsRunning && !force) {
            if (Multiplayer.rules.DisableSleep) {
                __result = false;
            }
            if (Util.IsBodyLocal(__instance)) {
            } else {
                __result = true;
            }
        }
        force = false;
    }
}






#region SELFHARMER_PATCHES

[HarmonyPatch(typeof(SelfHarmer), nameof(SelfHarmer.Update))]
public static class SelfHarmer_Update_MultiplayerPatch {
    static void Postfix(SelfHarmer __instance) {
        // this one is just to stop scary ambience when sad and its not local player
        if (Net.IsRunning) {
            var body = __instance.GetComponent<Body>();
            if (!Util.IsBodyLocal(body)) {
                if (__instance.scarySource.isPlaying) {
                    __instance.scarySource.Stop();
                    __instance.scarySource.volume = 0;
                    __instance.scarySource.loop = false;
                }
            }
        }
    }
}











[HarmonyPatch(typeof(SelfHarmer), nameof(SelfHarmer.AttemptHarm))]
public static class YOU_SHOULD_KILL_YOURSELF_NOOOW {


    public static void DoMoodPenaltyInRadius(Body depressedguy, float emotional_damage, float maxdist) {

        // make everyone in radius sad
        foreach (var witness in ScavPlayer.GetPlayerBodiesInRadius(depressedguy.transform.position, maxdist)) {
            if (witness.body != depressedguy && witness.body.alive) {

                var oldhapines = witness.body.happiness;

                var total_damage = emotional_damage;

                // check if the witness actually saw em
                if (witness.body.conscious && Util.AccurateRaycastInteractionCheckObstruction(depressedguy, witness.body, false)) {
                    total_damage += emotional_damage*0.5f; // and double it
                }

                witness.body.happiness -= total_damage * witness.body.desensitizedMult;

#if !RELEASE
                if (log.verbose) log.l($"DoMoodPenaltyInRadius WITNESS: {witness.playerName} old hap:{oldhapines} cur hap:{witness.body.happiness} ");
#endif
            }
        }
    }


    public static void SelfHarmClawAnim(Body body) {
        //OG: SelfHarmer.ClawAnim V5t5
        var harmer = body.GetComponent<SelfHarmer>();
        var method = Util.GetMethod<SelfHarmer>("ClawAnim");
        method.Invoke(harmer, null);
    }
    public static void SelfHarm_Copypasted(byte type, Body body, ref Limb limb) {

        var isJustSuicide = type == 0;
        var isEye = type == 1;
        var isSelfharm = type == 2;


        if (isSelfharm) {
            //OG: SelfHarmer.SelfHarm V5t5
            var candidates = body.limbs.Where(x => x != null && !x.dismembered).ToList();
            limb ??= (candidates.Count > 0 ? candidates[Random.Range(0, candidates.Count)] : body.limbs[1]);
            limb.muscleHealth -= 13f;
            limb.skinHealth -= 35f;
            limb.bleedAmount += Random.Range(6f, 10f);
            limb.pain += Random.Range(20f, 30f);
            WoundView.view.AddImageToLimb(limb, Resources.Load<Sprite>("Special/selfHarmWound"), flip: false, (Limb l) => l.skinHealth >= 95f);
            body.rb.AddForce(Random.insideUnitCircle * 500f, ForceMode2D.Impulse);
            body.talker.Talk(Locale.GetCharacter("selfharm"), null, force: true);
            body.happiness += 4f;
            Sound.Play("selfharm", body.transform.position);

            if (Util.IsBodyLocal(body)) { // addition
                Sound.Play("harmSting", Vector2.zero, twoDimensional: true, pitchShift: false, null, 0.7f);
            }

            SelfHarmClawAnim(body);

            YOU_SHOULD_KILL_YOURSELF_NOOOW.DoMoodPenaltyInRadius(body, Multiplayer.rules.SelfharmWitnessMoodDebuff * 0.25f, 10); // addition
        } else {
            //OG: SelfHarmer.Suicide V5t5
            limb ??= (isEye ? body.limbs[0] : ((Random.Range(0f, 1f) < 0.5f) ? body.limbs[4] : body.limbs[7]));
            limb.muscleHealth -= 30f;
            limb.skinHealth -= 70f;
            limb.bleedAmount += Random.Range(45f, 60f);
            limb.pain += Random.Range(25f, 35f);
            body.adrenaline += 50f;
            body.rb.AddForce(Random.insideUnitCircle * 700f, ForceMode2D.Impulse);
            if (!isEye) {
                body.talker.Talk(Locale.GetCharacter("suicide"), null, force: true);
            }
            body.happiness += (isEye ? 16f : 12.5f);
            Sound.Play("suicide", body.transform.position);

            if (Util.IsBodyLocal(body)) { // addition: local body check
                MusicManager.main.PlaySong(Resources.Load<AudioClip>("Sounds/music/whathaveidone"));
                Sound.Play("harmSting", Vector2.zero, twoDimensional: true, pitchShift: false, null, 1f, 0.7f);
            }

            WoundView.view.AddImageToLimb(limb, Resources.Load<Sprite>("Special/suicideWound"), flip: false, (Limb l) => l.skinHealth >= 95f);
            if (isEye) {
                body.RemoveEye();
            }
            SelfHarmClawAnim(body);

            YOU_SHOULD_KILL_YOURSELF_NOOOW.DoMoodPenaltyInRadius(body, Multiplayer.rules.SelfharmWitnessMoodDebuff, 25); // addition
        }
    }




    public static void Force(SelfHarmer __instance) {
        force_run = true;

        __instance.AttemptHarm();

        force_run = false;
    }
    static bool force_run = false;

    // body whose WaitForMinigame opened the local self-harm ui. end packet uses this.
    public static Body selfHarmMinigameBody;

    private static bool Prefix(SelfHarmer __instance) {
        if (!Net.IsRunning) return true;

        if (!force_run) {
            var body = __instance.GetComponent<Body>();

            //OG: SelfHarmer.AttemptHarm V5t5
            // so everything except plushie and gun will put user into a minigame, so i must avoid those

            if (body.FindByIdThorough("plushie", out var it)) {
#if !RELEASE
                log.l($"AttemptHarm -> body.FindByIdThorough(\"plushie\" true ");
#endif 

                if (Multiplayer.IsNetworkActiveAndIsServer()) {
                    var writer = Net.CreateWriter(NetmsgId.CLIENT_SelfHarmRelay);
                    writer.Put((byte)20);
                    writer.Put(new LimbNetId(body.GetHead()));
                    Net.Server_SendToClients(DeliveryMethod.ReliableUnordered, writer, clientIds: ServerMain.AllClientIdsExceptHost);
                    // WRITER END;

                    return true;
                }

            } else if (!Util.IsBodyLocal(body)) {
                // remote body. the listen host ticks Update for these too, and Net.IsClient is false there.
                // stock suicide would open the eye minigame on this machine and maim the camera body.
                __instance.cooldownTime = 120f;
                return false;
            } else if (body.totalHappiness > -90f) {
                // local camera body. stock selfharm minigame, other players hear about it from the end packet.
                return true;
            } else if (body.FindByTagThorough("gun", out Item gun)) {
                // local camera body with a gun. stock Suicide stays here. do not relay it.
                if (Multiplayer.IsNetworkActiveAndIsServer() && body.TryGetNetBody(out NetBody nb)) {
                    nb.OnDamageEvent(new BodyDamageEvent(nb, nb, gun, 100));
                }
                return true;
            } else {
                // local camera body, no gun. vanilla RemoveEye hits PlayerCamera.main.body, which is this player.
                return true;
            }

            // all selfharm is completely overriden
            __instance.cooldownTime = 120f;
            return false;

        }

        return true;
    }



    [ClientReceiver((byte)NetmsgId.CLIENT_force_talker_say, true)]
    static void Client_ForceTalkerSay(knetid _, LiteNetLib.Utils.NetDataReader reader) {

        reader.Get(out knetid objm_syncid);
        reader.Get(out byte type);
        reader.Get(out string mmmmm);

        object nammmmmm = null;
        GameObject go = null;
        if (type == 0) {
            if (NetObjectRegistry.TryGetSyncInfoLive(objm_syncid, out var si)) {
#if DEBUG
                log.l($"Client_ForceTalkerSay {si} : {mmmmm} ");
#endif
                go = si.go;
                nammmmmm = si;
            }
        } else if (type == 1) {
            if (ScavPlayer.TryGetPlayerAndNetBodyFromClientId(objm_syncid, out var plr, out var pb)) {
#if DEBUG
                log.l($"Client_ForceTalkerSay {plr} : {mmmmm} ");
#endif
                go = pb.gameObject;
                nammmmmm = pb;
            }
        }
        if (go != null &&  Util.TryGetTalkerOnObject(go, out var foundtalker, out var _)) {


            if (DebugHelp._DEV_VISUALISE_NET_EVENTS) DebugHelp.OnNetEvent(go.transform.position,$"C: {nammmmmm.ToString()} ForceTalkerSay: \"{mmmmm}\"");
#if !RELEASE
            if (log.verbose) log.l($"CLIENT: received ForceTalkerSay {nammmmmm.ToString()} : {mmmmm} ");
#endif
            Talker_Talk_MultiplayerPatch.ForceNoSpeechImpairment(foundtalker, mmmmm, true);
        }
    }


    [ClientReceiver((byte)NetmsgId.CLIENT_SelfHarmRelay)]
    static void Client_SelfHarmMinigameMinigameEnd(knetid servid, LiteNetLib.Utils.NetDataReader reader) {

        reader.Get(out byte type);
        reader.Get(out LimbNetId limbid);

#if !RELEASE
        log.l($"SelfHarmRelay type:{type} ");
#endif 

        if (limbid.TryGetNetBodyAndLimb(out var pb, out var limb)) {
            var body = pb.body;

            if (type == 20) {
                if (body.FindByIdThorough("plushie", out var it)) {
                    YOU_SHOULD_KILL_YOURSELF_NOOOW.Force(body.GetComponent<SelfHarmer>());
                }
            } else if (type == 10) {
                // stale relay. the owner runs Suicide on their own machine, so this must not start it here.
            } else {

                // because local has already done it and seen it 
                if (!Util.IsBodyLocal(body)) {
                    YOU_SHOULD_KILL_YOURSELF_NOOOW.SelfHarm_Copypasted(type, body, ref limb);
                }
            }

        }
    }

}




#endregion




// string StartCoroutine("Suicide") skips the AttemptHarm prefix. only the camera body may run it.
[HarmonyPatch(typeof(SelfHarmer), "Suicide")]
public static class SelfHarmer_Suicide_MultiplayerPatch {
    private static bool Prefix(SelfHarmer __instance, ref IEnumerator __result) {
        if (!Net.IsRunning) {
            return true;
        }

        Body body = __instance.GetComponent<Body>();
        if (body != null && !Util.IsBodyLocal(body)) {
            __instance.harming = false;
            __instance.cooldownTime = 120f;
            __result = Skip();
            return false;
        }

        return true;
    }

    private static IEnumerator Skip() {
        yield break;
    }
}

// remember which body opened the ui, so a stale minigame cannot report itself as our death.
[HarmonyPatch(typeof(SelfHarmer), "WaitForMinigame")]
public static class SelfHarmer_WaitForMinigame_MultiplayerPatch {
    private static void Prefix(SelfHarmer __instance) {
        YOU_SHOULD_KILL_YOURSELF_NOOOW.selfHarmMinigameBody = __instance.GetComponent<Body>();
    }
}

// Pause facial expressions when dead
[HarmonyPatch(typeof(FacialExpression), nameof(FacialExpression.Update))]
static class FacialExpression_Update_MultiplayerPatch {
    class FacialExpressionPause : MonoBehaviour {
        public FacialExpression face => GetComponent<FacialExpression>();

        public bool lastAlive = true;
        public List<Eye> originalEyeList;
        public List<Eye> pausedEyeList;
        void Awake() {
            if (TryGetComponent(out FacialExpression face)) {
                originalEyeList = face.eyeList;
            }
        }
        public void SetPausedEye(Eye curEye) {
            pausedEyeList = new();
            for (int i = 0; i < originalEyeList.Count; i++) {
                pausedEyeList.Add(curEye);
            }
        }
        public (byte, bool) GetCurrentExpressionId() {
            var curEyeSprite = face.eyes.sprite;
            byte index = 2; // Probably no eyes, so it's closed
            var curEye = originalEyeList.Find(x => x.front == curEyeSprite || x.back == curEyeSprite);
            if (curEye.front != null) {
                index = (byte)originalEyeList.IndexOf(curEye);
            }
            return (index, face.doBackEye);
        }
        public Sprite GetEyeSprite(byte? index, bool? doBackEye) {
            var (i, b) = GetCurrentExpressionId();

            i = index.GetValueOrDefault(i);
            b = doBackEye.GetValueOrDefault(b);

            var curEye = originalEyeList[i];
            var curEyeSprite = (b ? curEye.back : curEye.front);
            return curEyeSprite;
        }
        public Eye GetFrozenEye(byte? index, bool? doBackEye) {
            var curEyeSprite = GetEyeSprite(index, doBackEye);

            var curEye = new Eye { front = curEyeSprite, back = curEyeSprite, lightMult = 0f };

            return curEye;
        }
    }
    static bool Prefix(FacialExpression __instance) {
        var face = __instance;
        var body = face.body;

        var data = face.GetOrAddComponent<FacialExpressionPause>();
        if (data.originalEyeList == null) {
            data.originalEyeList = face.eyeList;
        }
        if (body.alive != data.lastAlive) {
            if (body.alive) {
                face.eyeList = data.originalEyeList;
                data.pausedEyeList = null;
            } else {// Replaced all sprites with current
                if (data.pausedEyeList == null) {
                    var (index, doBackEye) = data.GetCurrentExpressionId();

                    if (index == 3 || index == 5 || index == 7) {//Panic or cry face, reset to default
                        index = 0;
                    }

                    var curEye = data.GetFrozenEye(index, doBackEye);
                    data.SetPausedEye(curEye);

                    if (Multiplayer.IsNetworkActiveAndIsServer() && body.TryGetNetBody(out var nb) && nb.syncBody != null) {
                        var writer = Multiplayer.CreateNamedWriter("FacePause");
                        writer.Put(nb.netId);
                        writer.Put(index);
                        writer.Put(doBackEye);
                        Net.Server_SendToClients(DeliveryMethod.Unreliable, writer, ServerMain.AllClientIdsExceptHost);
                    }
                }

                face.eyeList = data.pausedEyeList;

            }
        }
        data.lastAlive = body.alive;
        return true;
    }
    [CTPostInit]
    static void FacePause() {
        Multiplayer.RegisterCustomClientReceiver("FacePause", (r) => {
            r.Get(out knetid nbId);
            r.Get(out byte index);
            r.Get(out bool doBackEye);
            if (NetBody.TryGetNetBodyFromId(nbId, out var nb)) {
                var body = nb.body;
                var face = body.GetFace();
                var data = face.GetOrAddComponent<FacialExpressionPause>();

                var curEye = data.GetFrozenEye(index, doBackEye);

                data.SetPausedEye(curEye);

                if (!body.alive) {
                    face.eyeList = data.pausedEyeList;
                }
            }
        });
    }
}

using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.VisualScripting;
using UnityEngine;


namespace Together;





[HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.StartRun))]
public static class PreRunScript_StartRun_MultiplayerPatch {
    static bool Prefix(PreRunScript __instance, bool __runOriginal) {
        if (!__runOriginal || WorldMP.IsMenuLoadPending) return false;
        if (DedicatedServer.Active && !DedicatedServer.AuthorizingRun) return false;
#if FULLGAME
        if (SaveSlots.Enabled && (SaveSlotMenu.IsOpen || SaveSlots.LoadPrepared || SaveSlots.Busy)) return false;
        if (CharacterReadyGate.LoadQueued) return false;
#endif
        if (Net.IsRunning) {

            //TODO implement this
            //if (PlayerPrefs.GetInt("didbasiccourse") == 0) {
            //    tutorialWarning.SetActive(value: true);
            //    runSettingsScreen.SetActive(value: false);
            //    return false;
            //} 

            if (Net.IsClient) {
                Multiplayer.DoMultiplayerStatusMessageLog("You can't start the game, server can.");
                return false;
            }
            SaveSystem.loadedRun = false;
            SavesystemPatch.DeleteMPSave();
            WorldGeneration.runSettings = __instance.runSettings;

            WorldMP.LoadVanillaGeneratedWorld(false);

            return false;
        } else {
#if FULLGAME
            // Single-player: start a fresh vanilla run. Only session scratch is
            // cleared; the five SP slots stay.
            SpSaveSlots.BeginNewRun();
#endif
            return true;
        }
        return true;
    }
}

[HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.LoadRun))]
public static class PreRunScript_LoadRun_MultiplayerPatch {
    static bool Prefix(PreRunScript __instance, bool __runOriginal) {
        if (!__runOriginal || WorldMP.IsMenuLoadPending) return false;
#if FULLGAME
        if (DedicatedServer.Active && !DedicatedServer.AuthorizingRun && !SaveSlots.LoadPrepared) return false;
#endif
        if (Net.IsRunning) {
            if (Net.IsClient) {
                Multiplayer.DoMultiplayerStatusMessageLog("You can't start the game, server can.");
                return false;
            }

#if FULLGAME
            if (SaveSlots.Enabled && !SaveSlots.LoadPrepared) { SaveSlots.RequestLoad(); return false; }
#endif
            SaveSystem.loadedRun = true;
            WorldMP.LoadVanillaGeneratedWorld(true);

            return false;
        } else {
#if FULLGAME
            // Single-player load: the SP slot page / prepared working copy owns
            // this path. When slots are unavailable, let vanilla LoadRun run.
            return SpSaveSlots.HandleLoadRun();
#else
            return true;
#endif
        }
        return true;
    }
}


[HarmonyPatch(typeof(PreRunScript), nameof(PreRunScript.StartTutorial))]
public static class PreRunScript_StartTutorial_MultiplayerPatch {
    static bool Prefix(PreRunScript __instance, bool __runOriginal) {
        if (DedicatedServer.Active) return false;
        if (!__runOriginal || WorldMP.IsMenuLoadPending) return false;
#if FULLGAME
        if (CharacterReadyGate.LoadQueued) return false;
#endif
        if (Net.IsRunning) {
            if (Net.IsClient) {
                Multiplayer.DoMultiplayerStatusMessageLog("You can't start the game, server can.");
                return false;
            }

            WorldMP.LoadVanillaTutorialWorld();

            return false;
        } else {
            //Multiplayer.DoMultiplayerStatusMessageLog(Multiplayer.CANT_PLAY_SP_MSG);
            //return false;
        }
        return true;
    }
}

/*template
 
    [HarmonyPatch(typeof(), nameof(.))]
    public static class gfdgffffffffffffff {
        static bool Prefix(PreRunScript __instance, ref IEnumerator __result) {

            return true;
        }
    }
*/
























[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GenerateBlockCircle))]
public static class WorldGenerationGenerateBlockCirclePatch {
    public static bool doing_autoUpdateChunk = false;

    public static bool Prefix(WorldGeneration __instance, Vector2 pos, int size, ushort block, float chance, float chanceEnd, bool autoUpdateChunk = false, bool force = false) {
        doing_autoUpdateChunk = autoUpdateChunk;
        return true;
    }
    public static void Postfix(WorldGeneration __instance, Vector2 pos, int size, ushort block, float chance, float chanceEnd, bool autoUpdateChunk = false, bool force = false) {
        doing_autoUpdateChunk = false;
    }
}


[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.DistributeMiniBarrels))]
public static class WorldGeneration_DistributeMiniBarrels_WorldgenPatch {
    public static bool Prefix(WorldGeneration __instance) {
        if (Multiplayer.IsNetworkActiveAndIsClient() || WorldMP.aaaaaaaaaaaaaaaaaaaaaaaaaaa != null) { // leave it up to server to generate this
            return false;
        }
        return true;
    }
}


[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GenerateOres))]
static class WorldGeneration_GenerateOres_MultiplayerPatch {
    static bool Prefix(WorldGeneration __instance) {
        if (Multiplayer.IsNetworkActiveAndIsClient()) { // leave it up to server to generate this
            return false;
        }
        return true;
    }
}



[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Start))]
static class WorldGeneration_Start_MultiplayerPatch {
    static void Postfix(WorldGeneration __instance) {
        if (!DedicatedServer.Active || PlayerCamera.main?.body == null) return;
        // Stock Start initializes world metadata against this object. Keep it
        // inactive and outside the multiplayer roster after initialization.
        var body = PlayerCamera.main.body;
        var root = body.transform.root.gameObject;
        if (root == __instance.transform.root.gameObject || root == PlayerCamera.main.transform.root.gameObject)
            root = body.gameObject;
        root.SetActive(false);
    }

    static bool Prefix(WorldGeneration __instance) {
        if (Multiplayer.WorldSingletons != null) {
            foreach (var type in Multiplayer.WorldSingletons) {
                try {
                    __instance.GetOrAddComponent(type);
                } catch (Exception e) {
                    log.error(e);
                }
            }
        }
        return true;
    }
}














[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.SetBlockNoUpdate))]
static class WorldGenerationSetBlockNoUpdatePatch {
    static bool Prefix(WorldGeneration __instance, Vector2Int pos, ushort block) {
        WorldGeneration_SetBlock_MultiplayerPatch.QueueBlockChange(__instance, pos, block, true);
        return true;
    }
}
[HarmonyPatch]
public static class WorldGeneration_SetBlock_MultiplayerPatch {
    static System.Reflection.MethodBase TargetMethod() {
        // The int/int and Vector2 wrappers both call the Vector2Int implementation.
        return Util.GameIsFull()
            ? AccessTools.Method(typeof(WorldGeneration), nameof(WorldGeneration.SetBlock), new[] { typeof(Vector2Int), typeof(ushort) })
            : AccessTools.Method(typeof(WorldGeneration), nameof(WorldGeneration.SetBlock));
    }

    public struct ChangedBlockInfo : INetSerializeByMemcpy {
        public const float TileChange = -1f;
        public const float BlockBroke = -2f;
        public Vector2Int16 pos; 
        public ushort block;
        public float damage;
        public ChangedBlockInfo(in Vector2Int16 p, in ushort b, float damage) {
            pos = p;
            block = b;
            this.damage = damage;
        }
        public BlockInfo GetBlockInfo() {
            return WorldGeneration.world.GetBlockInfo(block);
        }
        public static implicit operator BlockInfo(ChangedBlockInfo b) {
            return b.GetBlockInfo();
        }
    }

    static readonly int MaxChangedBlocksQueue = 96;
    public static readonly List<ChangedBlockInfo> changedBlocks = new(MaxChangedBlocksQueue);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void QueueBlockChange(in WorldGeneration __instance, in Vector2Int pos, in ushort block, in bool IsNoUpdate) {
        if (!Multiplayer.IsNetworkActiveAndIsServer() || !SharedMain.LocalWorldIsGenerated) return;
        if (WorldGenerationGenerateBlockCirclePatch.doing_autoUpdateChunk) return;

        float change = ChangedBlockInfo.TileChange;
        if (!IsNoUpdate && block == 0 && __instance.GetBlockDamage(pos) is { } damage) {
            ushort previous = __instance.GetBlock(pos);
            if (previous != 0 && damage.damage >= __instance.GetBlockInfo(previous).health)
                change = ChangedBlockInfo.BlockBroke;
        }
        Queue(new ChangedBlockInfo((Vector2Int16)pos, block, change));
    }

    internal static void QueueBlockDamage(Vector2Int pos, ushort block, float damage) {
        Queue(new ChangedBlockInfo((Vector2Int16)pos, block, damage));
    }

    static void Queue(ChangedBlockInfo block) {
        if (!WorldChunkSync._TILE_SYNC_ENABLED) return;
        if (changedBlocks.Count >= MaxChangedBlocksQueue) {
            // Bulk terrain writes can be repaired by the chunk hash. Keep the
            // original ceiling for them, but retain active damage and breaks.
            if (block.damage == ChangedBlockInfo.TileChange) return;
            FlushChangedBlocks();
        }
        changedBlocks.Add(block);
    }

    static NetDataWriter writer = Net.CreateWriter(NetmsgId.SetBlock);
    public static void FlushChangedBlocks() {
        if (changedBlocks.Count == 0) return;
        if (!Multiplayer.IsNetworkActiveAndIsServer() || !SharedMain.LocalWorldIsGenerated || !WorldChunkSync._TILE_SYNC_ENABLED) {
            changedBlocks.Clear();
            return;
        }
        int n = changedBlocks.Count;
        for (int i = 0; i < n; i++) {
            writer.Put(changedBlocks[i]);
        }
        Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, clientIds: ServerMain.AllClientIdsExceptHost);
        writer.ResetKeepMsgId();
        changedBlocks.Clear();
    }

    static bool Prefix(WorldGeneration __instance, Vector2Int pos, ushort block) {
        QueueBlockChange(__instance, pos, block, false);
        return true;
    }
}







[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.CreateExplosion))]
public static class WorldGeneration_CreateExplosion_MultiplayerPatch {

    public static event Action<ExplosionParams> OnExplosion;

    public static void ForceCreateExplosionEffect(ExplosionParams param) {
        _forcerun_tempbool = true;

        try {
            var newparam = param.CloneViaSerialization();
            newparam.structuralDamage = 0;

            // disable all damage 
            newparam.muscleDamage = new RangeF(0f, 0f);
            newparam.skinDamage = new RangeF(0f, 0f);
            newparam.skinDamageChance = 0.0f;
            newparam.boneBreakChance = 0.0f;
            newparam.dislocationChance = 0.0f;
            newparam.disfigureChance = 0.0f;
            newparam.bleedChance = 0.0f;
            newparam.bleedAmount = new RangeF(0f, 0f);
            newparam.structuralDamage = 0f;
            newparam.shrapnelChance = 0.0f;

            WorldGeneration.CreateExplosion(newparam);
        } finally {
            _forcerun_tempbool = false;
        }
    }

    public static ExplosionParams last_explosion_params = null;
    public static bool is_inside_CreateExplosion = false;
    static bool _forcerun_tempbool = false;
    static int hidRemote;
    static bool Prefix(ExplosionParams param) {
        is_inside_CreateExplosion = true;
        last_explosion_params = param;

        if (!Net.IsRunning) return true;
        if (_forcerun_tempbool)  return true;
        if (Net.IsClient) return false;

        // world damage stays here. player damage is a claim, so remote bodies step out of the overlap.
        TrapClaim.HostBoom(param);
        hidRemote++;
        TrapClaim.HideRemoteBodies();
        return true;
    }
    static void Postfix(ExplosionParams param) {
        if (hidRemote > 0) {
            TrapClaim.ShowRemoteBodies();
            hidRemote--;
            if (hidRemote == 0)
                TrapClaim.PublishLocals(param);
        }
        is_inside_CreateExplosion = false;

        try {
            OnExplosion?.Invoke(param);
        } catch (Exception e) {

        }
    }
}





// this is called basically from everywhere to generate next layer
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.RegenerateWorld))]
public static class RegenerateWorldPatch {

    public static void Prefix(WorldGeneration __instance, bool __0) {

        try {
			LobbyHostTransfer.ArmBoundary(__instance, __0);
			
            Con.UnNoclip();

			if (Net.IsRunning) {
				if (Net.IsServer) {

                    var writer = Net.CreateWriter(NetmsgId.CLIENT_Announce_RegenerateWorld);
                    writer.Put((ushort)(__instance.doPod ? 1 : 0));
                    Net.Server_SendToClientsVeryReliable(writer, ServerMain.AllClientIdsExceptHost);
                    // WRITER END;
                    
                    Multiplayer.DoMultiplayerStatusMessageLog("Announced RegenerateWorld.");

					if (!Multiplayer.rules.RespawnKeepInventory) {
						// drop inventory of dead players for the items to get deleted 
						foreach (var gggg in ScavPlayer.BodyToPlayerDict) {
							if ( !gggg.Key.alive) {
                                gggg.Value.Server_DropAllInventory();
							}
						}
					}

				} else {
					ClientMain.ServerIsGeneratingWorld = true;

				}
			}
            NetObjectRegistry.UnregisterAllObjectsButKeepInventory();


			SharedMain.LastWorldgenFinishTime = Time.realtimeSinceStartupAsDouble;

			foreach (var item in ScavPlayer.ClientIdToPlayerDict.Values) {
				if (item.ServerPlayerState != null) {
					item.ServerPlayerState.did_give_spawn_location = false;
					item.ServerPlayerState.is_loaded_in = false;
				}

				item.ResetEntropy();
				item.levelPlayTime = 0;
			}


		}
		catch (Exception e) {
            log.error(e);
        }

    }

}

// create my own special ids for certain objects to sync it properly 
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GenerateEntityAtPos))]
public static class WorldGeneration_GenerateEntityAtPos_MultiplayerPatch {
    public static void Prefix(WorldGeneration __instance, Vector2 pos, GameObject basObj) {
#if FULLGAME
        if (Util.GameIsFull()) SnapshotPrefabCatalog.RegisterEntityPrefab(basObj);
#endif
        foreach (Transform ch in basObj.transform) {
            ScavMPBuildingSynchronizer.RegisterNonUniqueIdBg(ch, false);
        }
    }
}































// this could be avoided if the worldgen was seeded, but also its not required, but i think i need this to truly sync everything
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.ApplyLayerModifiers))]
public static class WorldGeneration_ApplyLayerModifiers_MultiplayerPatch {
    public static bool sent_to_clients = false;

    public static bool Prefix(WorldGeneration __instance) {
        //if (WorldgenMP.current_instruction != null && WorldgenMP.current_instruction.apply_modifiers == false) {   return false;  }

        if (Net.IsClient) return false;
#if FULLGAME
        if (SavedLayerModifier.TryRestore(__instance, WorldMP.aaaaaaaaaaaaaaaaaaaaaaaaaaa != null)) return false;
#endif
        if (Net.IsRunning) {
            if (WorldMP.aaaaaaaaaaaaaaaaaaaaaaaaaaa != null) return false;
            __instance.generatingWorld = true; // because some modifiers spawn shit, i dont want to trigger the server to send all the spawned entities lol
        }
        return true;
    }

    public static void Postfix(WorldGeneration __instance) {
        if (Net.IsRunning && Net.IsServer) Announce();
        sent_to_clients = true;

    }

    internal static void Announce(knetid? client = null) {
        foreach (var modifier in LayerModifier.availableModifiers) {
            if (!modifier.active) continue;
            var writer = Net.CreateWriter(NetmsgId.CLIENT_Announce_LayerModifier);
            writer.Put((ushort)modifier.modifierIndex);
#if FULLGAME
            if (modifier is TurbulentModifier) writer.Put(Physics2D.gravity.y);
#endif
            if (client is knetid id) Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, id);
            else Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, clientIds: ServerMain.AllClientIdsExceptHost);
            log.l($"SERVER: Sending layer modifier index={modifier.modifierIndex} depth={WorldGeneration.world.biomeDepth} recipient={client?.ToString() ?? "all"}");
        }
    }
}

#if FULLGAME
[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.ApplySpecificModifier))]
static class WorldGeneration_ApplySpecificModifier_MultiplayerPatch {
    static void Postfix(WorldGeneration __instance, int index) {
        if (!Net.IsRunning || !Net.IsServer || SavedLayerModifier.Find(index) is not LayerModifier modifier) return;
        SavedLayerModifier.SetTitle(__instance, modifier);
        if (modifier is UnchippedModifier) ChipState.ApplyLayerGameplay();
        WorldGeneration_ApplyLayerModifiers_MultiplayerPatch.Announce();
    }
}

[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.ResetLayerModifiers))]
static class WorldGeneration_ResetLayerModifiers_ChipPatch {
    static void Prefix(out bool __state) => __state = Net.IsRunning && SavedLayerModifier.SolarFlareActive;
    static void Postfix(bool __state) {
        if (__state) ChipState.ApplyLayerGameplay();
    }
}
#endif










[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.Update))]
static class WorldGeneration_Update_EarthquakeBlocksPatch {
    // stock disc is insideUnitCircle * Range(5, 30), so two centers collide inside 60.
    const float DiscReachSqr = 60f * 60f;
    static readonly List<Vector2> quake_centers = new();

    // stock only breaks tiles around the machine's own camera. host copies that roll onto everyone else.
    // overlapping discs keep one roll. the host camera already took its roll, so it wins any cluster it touches.
    static void Postfix(WorldGeneration __instance) {
        if (!Net.IsServer || __instance == null || __instance.earthquakeIntensity <= 0f)
            return;
#if FULLGAME
        if (Util.GameIsFull() && !WorldChunkReadiness.CanApplyEarthquake(__instance)) return;
#endif
        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;
        float gate = 16f * __instance.earthquakeIntensity;
        quake_centers.Clear();
        var cam = PlayerCamera.main;
        if (cam != null && cam.body != null)
            quake_centers.Add(cam.body.transform.position);
        foreach (var plr in ScavPlayer.BodyToPlayerDict.Values) {
            if (plr == null || plr.IsLocal || plr.body == null || !plr.IsAlive())
                continue;
            Vector2 center = plr.body.transform.position;
            if (DiscHits(center))
                continue;
            quake_centers.Add(center);
            if (UnityEngine.Random.value / dt >= gate)
                continue;
            Vector2 at = center + UnityEngine.Random.insideUnitCircle * UnityEngine.Random.Range(5f, 30f);
            __instance.SetBlock(__instance.WorldToBlockPos(at), 0);
        }
    }

    static bool DiscHits(Vector2 center) {
        for (int i = 0; i < quake_centers.Count; i++) {
            if ((quake_centers[i] - center).sqrMagnitude <= DiscReachSqr)
                return true;
        }
        return false;
    }
}

[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.DamageBlock), new Type[] { typeof(Vector2Int), typeof(float), typeof(bool), typeof(bool), typeof(bool) })]
public static class WorldGenerationDamageBlockAnnouncePatch {
    public static void Postfix(WorldGeneration __instance, Vector2Int pos) {
        if (!Net.IsRunning || !Net.IsServer || !SharedMain.LocalWorldIsGenerated) return;
        ushort block = __instance.GetBlock(pos);
        if (block != 0 && __instance.GetBlockDamage(pos) is { } damage && damage.damage >= 0f)
            WorldGeneration_SetBlock_MultiplayerPatch.QueueBlockDamage(pos, block, damage.damage);
    }

}








[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.FinishWorldGeneration))]
public static class WorldGeneration_FinishWorldGeneration_MultiplayerPatch {

    [HarmonyReversePatch]
    public static IEnumerator FinishWorldGeneration(object instance) {
        throw new NotImplementedException();
    }


    public static bool Prefix(WorldGeneration __instance, ref IEnumerator __result) {
        __result = WorldMP.Patched_FinishWorldGeneration();
        return false;
    }
}




[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.WorldPlacePlayer))]
public static class WorldGeneration_WorldPlacePlayer_MultiplayerPatch {

    [HarmonyReversePatch]
    public static IEnumerator WorldPlacePlayer(object instance) {
        throw new NotImplementedException();
    }

    public static bool Prefix(WorldGeneration __instance, ref IEnumerator __result) {
        __result = WorldMP.Patched_WorldPlacePlayer();
        return false;
    }
}



































#region WORLDGEN





[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.IncreaseDepthByLayer))]
static class WorldGeneration_IncreaseDepthByLayer_MultiplayerPatch {

    // stock pays 80 intelligence to the camera body only. a skip calls this twice
    static void Postfix() {
        if (!Net.IsServer) return;
        foreach (var body in ScavPlayer.BodyToPlayerDict.Keys) {
            if (body == null || body.skills == null)
                continue;
            if (!body.IsBodyLocal()) // It was already given to local player
                SkillSync.HostGrant(body, 2, 80f, forceHealth: false);
            if (body.TryGetNetBody(out NetBody nb))
                MedicalSync.Server_QueueSendCharacterHealth(nb, true);
        }
    }
}



[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.GenerateWorld))]
public static class WorldGeneration_GenerateWorld_MultiplayerPatch {

    [HarmonyReversePatch]
    public static IEnumerator GenerateWorld(object instance) {
        throw new NotImplementedException();
    }



    public static LastBeforeGenerationState firstworldgenparams;
    public static bool client_firstworldgenparams_are_used = true;
    
    public static void InitializeSpecialResourcePrefabs() {
#if FULLGAME
        if (Util.GameIsFull()) SnapshotPrefabCatalog.Initialize();
#endif
        {
            var ticks = (GameObject)Resources.Load("CaveTicks");
            ticks.GetOrAddComponent<TrackerStaticCaveTicks>();
        }
        {
            var sandvine = (GameObject)Resources.Load("Special/sandvinerope");
            var c = sandvine.GetOrAddComponent<TrackerClimbableEntity>();
            var b = sandvine.GetComponent<BuildingEntity>();
            if (String.IsNullOrEmpty(c.og_id)) 
                c.og_id = b.id;
            b.id = TrackerClimbableEntity.sandvine_new_id; // cuz originally its "sandvine" which is not a valid resource

            var mushroomrope = (GameObject)Resources.Load("Special/mushroomrope");
            c = mushroomrope.GetOrAddComponent<TrackerClimbableEntity>();
            b = mushroomrope.GetComponent<BuildingEntity>();
            if (String.IsNullOrEmpty(c.og_id))
                c.og_id = b.id;
            b.id = TrackerClimbableEntity.mushroomrope_new_id; // cuz originally its just "mushroomrope" but its in the special folder so i need to specify that

            var climbingropeextended = (GameObject)Resources.Load("climbingropeextended"); 
            c = climbingropeextended.GetOrAddComponent<TrackerClimbableEntity>(); // for some reason it doesnt get put on ? (OR NAH, ITS PROLLY CUZ ITS FROM BUILTINGS)

            var ladder = (GameObject)Resources.Load("ladder");
            c = ladder.GetOrAddComponent<TrackerClimbableEntity>();

            var defibrack = (GameObject)Resources.Load("Special/defibrack");
            defibrack.GetComponent<BuildingEntity>().id = "Special/defibrack";

        }
        {

            /*
    KMPSR_Lifepod -> Lifepod
    KMPSR_BioContainer -> BioContainer
    KMPSR_SteelBridge -> SteelBridge
             */

#if TESTING
            log.l("Force-registering backgrounds...");
#endif
            foreach (var item in new string[] {
                "Lifepod",
                "BioContainer",
                "structures/SteelBridge"
            }) {
                GameObject basObj = null;
                try {
                    basObj = Resources.Load<GameObject>(item);
                    foreach (Transform ch in basObj.transform) {
                        ScavMPBuildingSynchronizer.RegisterNonUniqueIdBg(ch, false);
                    }
                } catch (Exception ex) { log.error($"{item} force-register fail {basObj}:\n" + ex.ToString()); }

            }

        }
        {
            // patch heavy drill sound

            var basObj = Resources.Load<GameObject>("heavydrill");
            var audio = basObj?.GetComponent<AudioSource>();

            if (audio != null) {
                audio.spatialBlend = 1;
                audio.volume *= 0.6f;

                audio.maxDistance = 150;
                audio.minDistance = 30;
                audio.rolloffMode = AudioRolloffMode.Linear;
            }

        }

        {
            // adding despawn component
            foreach (var item in NetObjectRegistry.lowpriority_objects_resourceids) {
                GameObject basObj = null;
                try {
                    basObj = Resources.Load<GameObject>(item);
                    basObj.GetOrAddComponent<ItemDespawnerIfUntouched>();
                } catch (Exception ex) { log.error($"{item} despawn component fail {basObj}:\n" + ex.ToString()); }
            }
        }


    }

    public static bool Prefix(WorldGeneration __instance, ref IEnumerator __result) {
        __result = WorldMP.Patched_GenerateWorld(__instance);
#if FULLGAME
        if (LoadReconnect.HostLoading) __result = LoadReconnect.GuardHostLoad(__result);
#endif
        return false;
    }


}





[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.SaveAndExit))]
public static class WorldGenerationSaveAndExitPatch {
    // Client host-dead requests must run before the host-only slot-save guard.
    [HarmonyPriority(Priority.First + 100)]
    public static bool Prefix(WorldGeneration __instance) {
        if (Net.IsRunning) {
            PlayerCamera.main.body.forceWalk = false;
#if FULLGAME
            if (Net.IsServer && SavesystemPatch.DebugWorldUsesSave) {
                SaveCurrentLayerExit.Request();
                return false;
            }
#endif
            if (Net.IsClient) {
                if (LayerExitWhenHostDead.ClientAsk(__instance, true)) return false;
                PlayerCamera.main.DoAlert(Lang.Get("wait_for_host"));
                return false;
            } else {

            }
        }
        return true;
    }
}



[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.ContinueRun))]
public static class WorldGeneration_ContinueRun_MultiplayerPatch {
    static bool Prefix(WorldGeneration __instance, bool __runOriginal) {
        if (!__runOriginal) return false;
        ServerMain._ded_server_switch_counter = -20;

        if (Net.IsRunning) {
            PlayerCamera.main.body.forceWalk = false;

            if (Net.IsClient) {
                if (LayerExitWhenHostDead.ClientAsk(__instance, false)) return false;
                PlayerCamera.main.DoAlert(Lang.Get("wait_for_host"));
                return false;
            } else {

                if (!ServerMain.CheckIfEnoughPeopleAreAtLayerFinish()) {

                    PlayerCamera.main.DoAlert(Lang.Get("layerfinish_not_enough_plrs"));

                    __instance.savePanel.SetActive(value: false);

                    return false;
                }

                //OG: WorldGeneration.ContinueRun
                // here i just dont check how far the player is, and do the exact same thing that method does
                // because of ForNextLayerAllMustReachEnd, and anyway this menu only opens at the end or someone finishes

                var doingRegen = (bool)Traverse.Create(__instance).Field("doingRegen").GetValue();

                if (!doingRegen && !__instance.generatingWorld && __instance.worldExists) {

                    Multiplayer.DoMultiplayerStatusMessageLog($"Host pressed ContinueRun button and everything checks out! ");
                    log.l($"[layer] transition source=ContinueRun from={__instance.biomeDepth} to={__instance.biomeDepth + 1}");
                    Chat.Server_ChatAnnouncement("<key:host_continue_run_announcement>");

                    // biomeDepth has not moved yet, so SaveGame's stored depth+1 is the next layer.
                    PlayerCheckpoint.WriteLayerTransition();

                    __instance.savePanel.SetActive(value: false);
                    __instance.StartCoroutine(__instance.RegenerateWorld());

                    return false;
                }
            }
            return false;
        }
        return true;
    }
}




[HarmonyPatch(typeof(Heater), "OnWillRenderObject")]
public static class Heater_OnWillRenderObject_MultiplayerPatch {
    public static bool Prefix(Heater __instance) {
        if (Net.IsRunning) {
            // heating is completely moved to  Krokosha_Heater_MultiplayerReplacementComponent 
            return false;
        }
        return true;
    }
}





#endregion







[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.UpdateAmbientLight))]
public static class WorldGeneration_UpdateAmbientLight_MultiplayerPatch {
    //OG: WorldGeneration.UpdateAmbientLight V7.0.1
    public static float GetRunSettingsAmbientLightIntensity() {
        float intensity = 0f;
        var settings = CasualtiesMultiplayerAPI.BattleRoyale.ResolveHostRunSettings(WorldMP.runSettings);
        switch (settings?.GetValueOrDefault("ambientlight", 1) ?? 1) {
            case 1:
            intensity = 0.12f;
            break;
            case 2:
            intensity = 0.4f;
            break;
        }
        return intensity;
    }


    static void Postfix(WorldGeneration __instance) {
        float intensity = 0;

        var worldState = ClientMain.ServerWorldState;
        if (worldState != null) {
            intensity = worldState.ambientLightIntensity.Value;
        } else {
            intensity = GetRunSettingsAmbientLightIntensity();
        }

        if (ConsoleScript.instance.fullBright || (!PlayerCamera_HandleScreenShaders_MultiplayerPatch.ShouldOverrideVisualsToDefault() && __instance.body.bothEyesGone)) {
            intensity = 0.7f;
        }
        __instance.ambientLight.intensity = intensity;
    }
}












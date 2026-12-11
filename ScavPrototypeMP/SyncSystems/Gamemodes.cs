using Together;
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.VisualScripting;
using UnityEngine;
using UnityEngine.SceneManagement;
using static WorldGeneration;

namespace CasualtiesMultiplayerAPI;







public static class GamemodeManager {

    static GamemodeBase gamemode = null;

    public static bool HasGamemode() {
        return gamemode != null;
    }
    public static GamemodeBase GetGamemode() {
        return gamemode;
    }
    public static void DeleteGamemode() {
        if (!HasGamemode())
            return;
        var previous = gamemode;
        gamemode = null;
        try {
            if (previous is BattleRoyale battle) battle.RestoreLobbyRules();
        } finally {
            previous.enabled = false;
            GameObject.Destroy(previous.gameObject);
        }
    }

    public static Type[] GetAllAvailableGamemodes() {
        return AppDomain.CurrentDomain.GetAssemblies().SelectMany(x => x.GetTypesSafely()).Where(myType => !myType.IsAbstract && myType.IsSubclassOf(typeof(GamemodeBase))).ToArray();
    }

    public static T SetGamemode<T>() where T : GamemodeBase {
        return (T)SetGamemode(typeof(T));
    }
    public static GamemodeBase SetGamemode(Type gamemodetype) {
        DeleteGamemode();

        if (!gamemodetype.IsSubclassOf(typeof(GamemodeBase))) {
            log.error($"{gamemodetype}  IS NOT A GAMEMODE");
            return null;
        }

        if (!Multiplayer.IsNetworkActiveAndIsServer()) {
            log.error("GAMEMODE CAN BE SET ONLY ON SERVER");
            return null;
        }

        var go = new GameObject("KROKMP_GAMEMODE_" + gamemodetype.Name);
        gamemode = (GamemodeBase)go.AddComponent(gamemodetype);
        GameObject.DontDestroyOnLoad(go);
        return gamemode;
    }
}

[HarmonyPatch]
static class BattleRoyale_EnvironmentalDeathPatch {
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
        foreach (string name in new[] { "Update", "FixedUpdate", "HandleRadiationSickness", "HandlePeriodicChecks" })
            if (AccessTools.Method(typeof(Body), name) is { } method) yield return method;
    }

    static void Prefix(Body __instance, out NetBody __state) {
        __state = null;
        if (GamemodeManager.GetGamemode() is BattleRoyale { RoundActive: true } && __instance.alive &&
            __instance.TryGetNetBody(out var nb) && nb.IsPlayer) __state = nb;
    }

    static void Postfix(Body __instance, NetBody __state, System.Reflection.MethodBase __originalMethod) {
        if (__state == null || __instance.alive) return;
        // A stale attack entry must not override a fatal radiation tick or a
        // vanilla environmental death. Ordinary combat bleed-out stays attributed.
        var name = __originalMethod.Name;
        if (name == "HandleRadiationSickness" || name == "HandlePeriodicChecks" ||
            (__instance.inWater && __instance.bloodOxygen <= 1f && !__instance.IsAirBreathable()) ||
            __instance.hunger <= 1f || __instance.temperature < 27f || __instance.temperature > 42f ||
            __instance.septicShock > 81f) {
            __state.OnDamageEvent(new BodyDamageEvent(BodyDamageEvent.DamageEventType.Environment, __state));
        }
    }
}

[HarmonyPatch(typeof(Limb), "OnCollisionEnter2D")]
static class BattleRoyale_FatalTerrainImpactPatch {
    static void Prefix(Limb __instance, Collision2D __0, out NetBody __state) {
        __state = null;
        if (GamemodeManager.GetGamemode() is BattleRoyale { RoundActive: true } &&
            __0.gameObject.layer == LayerMask.NameToLayer("Ground") &&
            __instance.body != null && __instance.body.alive &&
            __instance.body.TryGetNetBody(out var nb) && nb.IsPlayer) __state = nb;
    }

    static void Postfix(NetBody __state) {
        if (__state != null && !__state.body.alive)
            __state.OnDamageEvent(new BodyDamageEvent(BodyDamageEvent.DamageEventType.Environment, __state));
    }
}

public abstract class GamemodeBase : MonoBehaviour {
    public virtual void Init(string[] args) {

    }


    protected virtual void Update() {
        if (Multiplayer.IsNetworkActiveAndIsClient()) {
            GamemodeManager.DeleteGamemode();
        }
    }
}


public class BattleRoyale : GamemodeBase {
    MultiplayerGameRules? lobbyRules;
    BattleRoyaleRunSettings runSettings;
    BattleRoyaleGodmode warmupGodmode;
    int paradisePresetIndex;
    bool radlineWasEnabled;
    WorldGeneration roundWorld;
    int roundLayer;
    readonly HashSet<ScavPlayer> issuedGear = new();
    readonly Dictionary<NetBody, uint> rewardedDeaths = new();
    internal bool RoundActive => GAME_ON && Net.IsRunning && Net.IsServer && roundWorld == world;
    static BattleRoyale HostParadise => Net.IsRunning && Net.IsServer &&
        GamemodeManager.GetGamemode() is BattleRoyale battle && battle.runSettings != null ? battle : null;
    internal static bool UsesHostParadise => HostParadise != null;

    internal static Dictionary<string, object> ResolveHostRunSettings(Dictionary<string, object> settings) =>
        HostParadise?.runSettings.Resolve(settings) ?? settings;

    internal static int HostPresetIndex(int otherwise) => HostParadise?.paradisePresetIndex ?? otherwise;

    internal static void EnsureHostParadise() => HostParadise?.ApplyParadise();

    void ApplyParadise() {
        var menu = PreRunScript.instance;
        var effective = runSettings.Resolve(WorldMP.runSettings);
        if (ReferenceEquals(WorldGeneration.runSettings, effective) &&
            (menu == null || ReferenceEquals(menu.runSettings, effective) && menu.currentPreset == paradisePresetIndex))
            return;
        WorldMP.ApplyRunSettings(effective, paradisePresetIndex);
    }

    void RestoreRunSettings() {
        var previous = runSettings;
        runSettings = null; // Deactivate the override before applying the saved dictionaries.
        if (previous == null) return;
        var menu = PreRunScript.instance;
        var settings = menu != null && !Util.IsInWorld()
            ? previous.PreviousMenu ?? previous.PreviousWorld
            : previous.PreviousWorld ?? previous.PreviousMenu;
        WorldMP.ApplyRunSettings(settings ?? WorldMP.GetNormalRunSettings(), previous.PreviousMenuPreset);
        if (menu != null && !Util.IsInWorld()) WorldGeneration.runSettings = previous.PreviousWorld;
        if (Net.IsRunning && Net.IsServer && ClientMain.ServerWorldState is { } state)
            state.ambientLightIntensity.Value = WorldGeneration_UpdateAmbientLight_MultiplayerPatch.GetRunSettingsAmbientLightIntensity();
    }

    internal void RestoreLobbyRules() {
        RestoreWarmupGodmode("mode teardown");
        if (lobbyRules is not { } prior)
            return;
        lobbyRules = null;
        ref var rules = ref Multiplayer.rules;
        rules.AutoContinue = prior.AutoContinue;
        rules.SelfharmWitnessMoodDebuff = prior.SelfharmWitnessMoodDebuff;
        rules.PVPMoodDebuff = prior.PVPMoodDebuff;
        rules.LayerFinishPlrPercent = prior.LayerFinishPlrPercent;
        rules.LateJoinAllowed = prior.LateJoinAllowed;
        rules.LateJoinSpectate = prior.LateJoinSpectate;
        rules.SavePlayerInventory = prior.SavePlayerInventory;
        rules.PVP = prior.PVP;
        rules.ScatterPunishDistance = prior.ScatterPunishDistance;
        rules.ShowPlayerDirections = prior.ShowPlayerDirections;
        WorldMP.SetRadlinePlayerPrefs(radlineWasEnabled);
        RestoreRunSettings();
    }

    public static WorldGeneration world => WorldGeneration.world;
    public static uint width => world.width;
    public static uint height => world.height;
    public static uint chunkWidth => world.chunkWidth;
    public static uint chunkHeight => world.chunkHeight;
    public static uint halfWidth => world.halfWidth;
    public static uint halfHeight => world.halfHeight;

    public static int happening_layer = 0;

    public override void Init(string[] args) {

        var layer = 0;
        if (args.Length > 0) {
            layer = (int)Con.con.ParseFloat(args[0]);
        }
        log.l($"Battleroyale Layer: {layer}");
        
        BattleRoyale.happening_layer = layer;

    }

    void Awake() {
        lobbyRules = Multiplayer.rules;
        radlineWasEnabled = PlayerPrefs.GetInt("radlinedisable") == 0;
        SetMainMenuRules();
        //Multiplayer.rules.DServerMinPlrsToStart = (ushort)Mathf.Max(Multiplayer.rules.DServerMinPlrsToStart,6);
        Multiplayer.rules.AutoContinue = true;
        Multiplayer.rules.SelfharmWitnessMoodDebuff = -10;
        Multiplayer.rules.PVPMoodDebuff = -8;
        Multiplayer.rules.LayerFinishPlrPercent = 101;
        Multiplayer.rules.LateJoinAllowed = true;
        Multiplayer.rules.LateJoinSpectate = true;
        Multiplayer.rules.SavePlayerInventory = false;
        WorldMP.SetRadlinePlayerPrefs(false);
        if (Net.IsRunning && Net.IsServer) {
            var preset = RunSettings.GetPreset("paradise");
            var menu = PreRunScript.instance;
            paradisePresetIndex = RunSettings.presets.IndexOf(preset);
            runSettings = new BattleRoyaleRunSettings(WorldMP.GetNormalRunSettings(), preset.presetValues,
                menu != null ? menu.runSettings : null, WorldGeneration.runSettings, menu != null ? menu.currentPreset : 6);
            ApplyParadise();
        }
    }

    void Start() {

        WorldMP.OnWorldgenFinish += OnWorldgenFinish;
        NetBody.OnPlayerDeath += OnPlayerDeath;
        ScavPlayer.OnPlayerJoined += OnPlayerJoined;
        ScavPlayer.OnPlayerLeft += OnPlayerLeft;
        SceneManager.sceneLoaded += OnSceneLoaded;


        InvokeRepeating("SUpdate", 1f, 1f);
        InvokeRepeating("SlowUpdate", 1f, 10f);
        InvokeRepeating("VerySlowUpdate", 10f, 30f);
        
        log.l("Battleroyal gamemode activated");
        Chat.Server_ChatAnnouncement(BattleRoyaleMessages.Pack("br_mode"));
    }

    void OnDestroy() {
        RestoreLobbyRules();
        WorldMP.OnWorldgenFinish -= OnWorldgenFinish;
        NetBody.OnPlayerDeath -= OnPlayerDeath;
        ScavPlayer.OnPlayerJoined -= OnPlayerJoined;
        ScavPlayer.OnPlayerLeft -= OnPlayerLeft;
        SceneManager.sceneLoaded -= OnSceneLoaded;
    }

    void OnDisable() => RestoreWarmupGodmode("mode disabled");

    public static void DistributeEntities_But_for_items_and_load_ammo(GameObject basObj, float minPerChunk, float maxPerChunk, float spawnYOffset = 0f, float randomRotation = 0f, float spawnYOffsetDeviation = 0f, bool spawnInGround = false, PlaceCheckDelegate checkFunc = null,  Vector2 dir = default(Vector2)) {
        if (dir == Vector2.zero) {
            dir = Vector2.down;
        }

        float num = (float)(chunkWidth * chunkHeight) * UnityEngine.Random.Range(minPerChunk, maxPerChunk);
        for (int i = 0; (float)i < num; i++) {
            Vector2 vector = new Vector2(UnityEngine.Random.Range(0L - (long)halfWidth, halfWidth), UnityEngine.Random.Range(0L - (long)halfHeight,  ((float)halfHeight)));
            if (!(!Physics2D.OverlapPoint(vector, LayerMask.GetMask("Ground")) || spawnInGround)) {
                continue;
            }

            RaycastHit2D raycastHit2D = Physics2D.Raycast(vector, dir, CHUNKSIZE, LayerMask.GetMask("Ground"));
            if (!raycastHit2D || !(Math.Abs(raycastHit2D.point.x) < (float)halfWidth - 1f) || !(Math.Abs(raycastHit2D.point.y) < (float)halfHeight - 1f) || (checkFunc != null && !checkFunc(world.WorldToBlockPos(raycastHit2D.point - Vector2.up * 0.5f)))) {
                continue;
            }

            GameObject gameObject = UnityEngine.Object.Instantiate(basObj, raycastHit2D.point - dir * UnityEngine.Random.Range(spawnYOffset - spawnYOffsetDeviation, spawnYOffset + spawnYOffsetDeviation), Quaternion.Euler(0f, 0f, basObj.transform.eulerAngles.z + UnityEngine.Random.Range(0f - randomRotation, randomRotation)));
            if (gameObject.TryGetComponent(out GunScript gun)) {
                
            }
            if (gameObject.TryGetComponent(out AmmoScript ammo)) {
                ammo.rounds = UnityEngine.Random.Range(0,ammo.maxRounds);
            }

        }
    }



    public static void SpawnWeapons() {
        world.generatingWorld = true;
        try {
            var m = world.lootRarityMultiplier;

            float gunMin = BattleRoyaleBalance.GunMinPerChunk * m, gunMax = BattleRoyaleBalance.GunMaxPerChunk * m;
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("shotgun"), gunMin, gunMax, 0.1f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("rifle"), gunMin, gunMax, 1, 360, 0f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("pistol"), gunMin, gunMax, 0f, 360, 0f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("machete"), 0.6f * m, 0.7f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("sledgehammer"), 1f * m, 1.1f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("bandage"), 1f * m, 1.1f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("combatpen"), 1f * m, 1.1f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("hoodie"), 0.1f * m, 0.2f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("riflemagazine"), 0.5f * m, 0.6f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("smallmagazine"), 0.7f * m, 0.9f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("boxof12gauge"), 0.4f * m, 0.8f * m, 0f, 360, 0.1f, false);
            DistributeEntities_But_for_items_and_load_ammo((GameObject)Resources.Load("scaffoldingpack"), 0.2f * m, 0.22f * m, 0f, 360, 0.1f, false);

        }
        catch (Exception e) {
            log.error(e);
        }
        world.generatingWorld = false;
    }


    void OnWorldgenFinish() {
        if (!Net.IsRunning || !Net.IsServer || world == null || (roundWorld == world && roundLayer == world.biomeDepth)) return;
        roundWorld = world;
        roundLayer = world.biomeDepth;
        GAME_ON = false;
        issuedGear.Clear();
        rewardedDeaths.Clear();
        ServerMain.Server_AnnounceAlert(BattleRoyaleMessages.Pack("br_waiting"), true);
        RadiationLine.line?.Deactivate();

        StartCoroutine(RunWarmup(GameStartSequence()));
    }
    void OnPlayerDeath(ScavPlayer plr) {
        if (!Net.IsRunning || !Net.IsServer || plr == null) return;
        ServerMain._ded_server_switch_counter = -20;
        if (RoundActive) TryRewardKill(plr);

        if (Util.IsWorldGenerated() && plr.levelPlayTime > 3) {
            var living = ScavPlayer.AllLivingPlayers.Where(player => player != null && player != plr && player.IsAlive()).ToArray();
            if (living.Length == 1) {
                AnnounceWinner(living[0]);
            } else {
                ServerMain.Server_AnnounceAlert(BattleRoyaleMessages.Pack("br_died", PlayerName(plr),
                    living.Length.ToString(), ScavPlayer.BodyToPlayerDict.Count.ToString()), false);
            }
        }
    }

    static string PlayerName(ScavPlayer player) => Multiplayer.SanitizeRichText(player.playerName ?? "");

    static void AnnounceWinner(ScavPlayer winner) {
        var name = PlayerName(winner);
        Chat.Server_ChatAnnouncement(BattleRoyaleMessages.Pack("br_winner", name));
        var message = BattleRoyaleMessages.Pack("br_won", name);
        ServerMain.Server_AnnounceAlert(message, false);
        Chat.Server_ChatAnnouncement(message);
    }

    void TryRewardKill(ScavPlayer victim) {
        var victimBody = victim.netBody;
        if (victimBody == null || victimBody.body == null || victimBody.body.alive ||
            !BattleRoyaleBalance.ClaimDeath(rewardedDeaths, victimBody, victimBody.LifeSequence)) return;
        var last = victim.netBody.GetLastDamageEvent();
        var attacker = last?.attackerBody;
        var killer = attacker != null ? attacker.plr : null;
        bool playerAttack = last?.type == BodyDamageEvent.DamageEventType.PlayerAttack &&
            last.victim == victimBody && last.attackerBuilding == null;
        if (!BattleRoyaleBalance.ValidKill(playerAttack,
                attacker == victimBody || killer == victim, killer != null && killer.netBody == attacker &&
                killer.body == attacker.body && killer.IsAlive())) return;
        try {
            killer.body.ResetHealth(unmindwipe: false);
            MedicalSync.Server_QueueSendCharacterHealth(killer.netBody, true);
            string reward = "br_reward_healed";
            var line = RadiationLine.line;
            var current = killer.netBody.GetPosition();
            if (line != null && line.active && current.y > line.transform.position.y) {
                Physics2D.SyncTransforms();
                if (TryMoveBelowLine(killer, line, current)) reward = "br_reward_safe";
                else log.warn($"BattleRoyale: no safe point below radiation for {killer.playerName}; keeping current position.");
            }
            killer.Server_DoAlertSingle(BattleRoyaleMessages.Pack(reward), true, true);
        } catch (Exception ex) {
            log.error($"BattleRoyale: kill reward failed for {killer.playerName}: {ex}");
        }
    }
    void OnPlayerJoined(ScavPlayer plr) {
        
    }
    void OnPlayerLeft(ScavPlayer plr) {

    }
    public static void OnSceneLoaded(Scene a, LoadSceneMode b) {
        if (b == LoadSceneMode.Single && GamemodeManager.GetGamemode() is BattleRoyale battle)
            battle.RestoreWarmupGodmode("scene changed");

        var is_world = a.name == "SampleScene";

        if (is_world) {

            Util.CallLambdaWhen(() => { return world != null; },
                () => {
                    world.biomeDepth = happening_layer;
                }
            );

        }
    }


    void SetMainMenuRules() {
        Multiplayer.rules.PVP = false;
        Multiplayer.rules.ScatterPunishDistance = 64999;
    }

    protected override void Update() {
        base.Update();

        if (!Net.IsRunning || !Net.IsServer || !Util.IsInWorld())
            RestoreWarmupGodmode("left the host world");

        if (!Util.IsInWorld()) {
            SetMainMenuRules();
            GAME_ON = false;
        } else {
            if (!Net.IsRunning) {
                Destroy(this);
            }
        }
    }

    void SUpdate() {
        if (GAME_ON && Net.IsRunning) {

            var lviing = ScavPlayer.AllLivingPlayers;


            if (
                Multiplayer.rules.AutoExitWhenAllDied && 
                ServerMain._ded_server_switch_counter > 10 &&
                lviing.Count <= 1
            ) {
                if (lviing.Count == 1) {
                    Chat.Server_ChatAnnouncement(BattleRoyaleMessages.Pack("br_winner", PlayerName(lviing[0])));
                }

                PlayerCamera.main.ToMainMenu();
            }

            if (ScavPlayer.AllLivingPlayers.Any(x => x.netBody.chip_punishment_protocol)) {
                AnnounceDirectionsForAll();
            }
            

        }
    }
    void SlowUpdate() {
        if (GAME_ON && Net.IsRunning) {

            Multiplayer.ApplyGameRules();

            var required_dist  = (KM.RemapClamped(RadiationLine_Update_MultiplayerPatch.timeGone, RadiationLine_Update_MultiplayerPatch.timeGone_limit - 200, 0, 64, 1024));

            foreach (var plr in ScavPlayer.AllLivingPlayers)       {

                var count_plrs_in_range = ScavPlayer.AllLivingPlayers.Count;

                var required_count_plrs_in_range = 0f;
                var max_recorded_dist = 0f;

                if (!plr.IsAlive() || plr.levelPlayTime < 20) {
                } else {
                    if (count_plrs_in_range <= 1) {
                    } else {
                        var plrs = new List<ScavPlayer>(ScavPlayer.AllLivingPlayers);
                        plrs.RemoveAll(x => ( x.levelPlayTime < 20 ));
                        if (Net.IsServer) {
                            plrs.RemoveAll( x => ( !x.ServerPlayerState.is_loaded_in ) );
                        }
                        
                        if (plrs.Count <= 1) {
                        } else {
                            required_count_plrs_in_range = Math.Max(1, (int)Mathf.Ceil(((float)plrs.Count) * 0.5f));

                            var presqr = Util.MetersToTiles(Multiplayer.rules.ScatterPunishDistance);
                            presqr *= presqr;
                            var pos = plr.body.transform.position;
                            count_plrs_in_range = 0;
                            foreach (var x in ScavPlayer.AllLivingPlayers) {
                                var d = KM.DistanceSqr(x.body.transform.position, pos);
                                if (d < presqr) {
                                    count_plrs_in_range++;
                                    if (d > max_recorded_dist) {
                                        max_recorded_dist = d;
                                    }
                                }
                            }
                            max_recorded_dist = Mathf.Sqrt(max_recorded_dist);

                            if (count_plrs_in_range < required_count_plrs_in_range) {
                                plr.netBody.chip_punishment_protocol = true;
                                plr.body.radiationSickness += 0.1f;

                                var direction = GetDirectionKey(plr, 999999, out var cb);
                                if (direction != null)
                                    plr.Server_DoAlertSingle(BattleRoyaleMessages.Pack("br_outside_direction", Multiplayer.SanitizeRichText(cb.bodyName), direction), false);
                                else
                                    plr.Server_DoAlertSingle(BattleRoyaleMessages.Pack("br_outside"), false);

                            }
                        }
                    }
                }

            }

        }
    }

    public void AnnounceDirectionsForAll() {
        foreach (var item in ScavPlayer.AllLivingPlayers) {
            var direction = GetDirectionKey(item, 70, out var cb);
            if (direction != null)
                item.Server_DoAlertSingle(BattleRoyaleMessages.Pack("br_direction_to_player", Multiplayer.SanitizeRichText(cb.bodyName), direction), true);
        }
    }

    public string GetDirections(ScavPlayer item, float maxdist, out NetBody cbaaaa) {
        var key = GetDirectionKey(item, maxdist, out cbaaaa);
        return key == null ? null : Lang.Get(key);
    }

    static string GetDirectionKey(ScavPlayer item, float maxdist, out NetBody nearest) {
        var result = ScavPlayer.GetNearestConsciousPlayerToThisBody(item.netBody);
        nearest = result.Item1;
        if (nearest == null || result.Item2 <= maxdist * maxdist) return null;
        var norm = KM.NormalTo(item.pos, nearest.pos);
        if (norm.y > .5f) return norm.x > .5f ? "br_dir_up_right" : norm.x < -.5f ? "br_dir_up_left" : "br_dir_up";
        if (norm.y < -.5f) return norm.x > .5f ? "br_dir_down_right" : norm.x < -.5f ? "br_dir_down_left" : "br_dir_down";
        return norm.x < 0 ? "br_dir_left" : "br_dir_right";
    }

    void VerySlowUpdate() {
        if (GAME_ON && Net.IsRunning) {
            AnnounceDirectionsForAll();
        }
    }

    bool GAME_ON = false;

    sealed class SpawnSearch {
        readonly ScavPlayer player;
        readonly WorldGeneration map;
        readonly FluidManager fluids;
        readonly Vector2 offset, size, origin;
        readonly int ground = LayerMask.GetMask("Ground");
        readonly Func<int, int, bool> solid, wet;
        readonly float spacing;
        readonly RadiationLine safeSideOf;

        internal SpawnSearch(ScavPlayer player, WorldGeneration map, FluidManager fluids, RadiationLine safeSideOf = null) {
            this.player = player;
            this.map = map;
            this.fluids = fluids;
            var collider = player.body.col;
            var bounds = collider.bounds;
            size = bounds.size;
            offset = (Vector2)(collider.transform.TransformPoint(collider.offset) - player.body.transform.position);
            // The standing clearance is required even if the player is crouching.
            float standingHeight = player.body.origColSize.y * Mathf.Abs(collider.transform.lossyScale.y);
            if (standingHeight > size.y) {
                offset.y += (standingHeight - size.y) * .5f;
                size.y = standingHeight;
            }
            this.safeSideOf = safeSideOf;
            spacing = safeSideOf == null ? BattleRoyaleSpawn.MinimumSpacing : Mathf.Max(2f, size.x);
            origin = new Vector2(map.halfWidth, map.halfHeight);
            solid = (x, y) => this.map.worldBlocks[x, y] != 0;
            wet = (x, y) => this.fluids.GetLiquid(x, y) != 0;
        }

        bool HasClearance(Vector2 point) {
            var center = point + offset;
            if (safeSideOf != null && !BattleRoyaleSpawn.BelowRadiation(center.y + size.y * .5f, safeSideOf.transform.position.y))
                return false;
            var min = center + origin - size * .5f;
            var max = min + size;
            // The tile grid is authoritative even where distant chunk colliders are inactive.
            return BattleRoyaleSpawn.Clear(min.x, max.x, min.y, max.y, (int)map.width, (int)map.height, solid, wet) &&
                !Physics2D.OverlapBox(center, size, 0, ground);
        }

        internal bool IsSafe(Vector2 point) {
            if (!HasClearance(point)) return false;
            var center = point + offset + origin;
            float bottom = center.y - size.y * .5f;
            if (!BattleRoyaleSpawn.Supported(center.x, bottom, solid)) return false;
            foreach (var other in ScavPlayer.AllLivingPlayers) {
                if (other == null || other == player || other.body == null) continue;
                var otherPosition = other.body.standing || other.netBody == null
                    ? (Vector2)other.body.transform.position : other.netBody.GetPosition();
                Vector2 delta = otherPosition - point;
                if (!BattleRoyaleSpawn.Separated(delta.x, delta.y, spacing)) return false;
            }
            return true;
        }

        internal bool TryLand(Vector2 candidate, out Vector2 point) {
            point = default;
            if (!HasClearance(candidate)) return false;
            var feet = candidate + offset + origin - new Vector2(0, size.y * .5f);
            if (!BattleRoyaleSpawn.TryFindFloor(feet.x, feet.y, solid, out float surface)) return false;
            point = new Vector2(candidate.x,
                surface + BattleRoyaleSpawn.FloorGap - origin.y - offset.y + size.y * .5f);
            // Check the entire swept vertical column so we do not pass through a ledge
            // or pool that the center-column floor search missed.
            if (point.y < candidate.y) {
                var center = point + offset + origin;
                if (!BattleRoyaleSpawn.Clear(center.x - size.x * .5f, center.x + size.x * .5f,
                    center.y - size.y * .5f, center.y + size.y * .5f + candidate.y - point.y,
                    (int)map.width, (int)map.height, solid, wet)) return false;
            }
            return IsSafe(point);
        }
    }

    static bool CanSearch(ScavPlayer player) =>
        player != null && player.body != null && player.body.alive && player.body.standing && player.netBody != null &&
        player.body.col != null && player.body.col.enabled && world?.worldBlocks != null &&
        FluidManager.main != null && FluidManager.main.fluid != null;

    static bool TryMoveBelowLine(ScavPlayer player, RadiationLine line, Vector2 current) {
        if (!CanSearch(player)) return false;
        var search = new SpawnSearch(player, world, FluidManager.main, line);
        // Search nearer columns first and leave room above the candidate's head.
        float top = line.transform.position.y - 3f;
        float bottom = 2f - world.halfHeight;
        if (top <= bottom) return false;
        for (int depth = 0; depth < 5; depth++) {
            float y = top - 24f * depth;
            if (y <= bottom) break;
            for (int step = 0; step <= 40; step++) {
                float x = current.x + ((step + 1) / 2) * (step % 2 == 0 ? 3f : -3f);
                if (!search.TryLand(new Vector2(x, y), out var point) || !search.IsSafe(point)) continue;
                player.netBody.StopPiggyback();
                player.Server_TeleportCharacter(point);
                return true;
            }
        }
        return false;
    }

    static bool TryScatter(ScavPlayer player, Vector2? preferred, out Vector2 position) {
        position = default;
        if (!CanSearch(player)) return false;
        var search = new SpawnSearch(player, world, FluidManager.main);
        if (preferred.HasValue && search.IsSafe(preferred.Value)) {
            position = preferred.Value;
        } else {
            bool found = false;
            for (int attempt = 0; attempt < 160 && !found; attempt++) {
                var candidate = new Vector2(
                    UnityEngine.Random.Range(Mathf.Max(-500f, 2f - world.halfWidth), Mathf.Min(500f, world.width - (float)world.halfWidth - 2f)),
                    UnityEngine.Random.Range(Mathf.Max(-10f - attempt * 12f, 2f - world.halfHeight), Mathf.Min(480f, world.height - (float)world.halfHeight - 2f)));
                found = search.TryLand(candidate, out position);
            }
            if (!found) return false;
        }
        if (!search.IsSafe(position)) return false;
        player.Server_TeleportCharacter(position);
        return true;
    }

    void GiveStartingGear(ScavPlayer player) {
        if (!Net.IsRunning || !Net.IsServer || player == null || !player.IsAlive()) return;
        BattleRoyaleBalance.GiveStartingGear(issuedGear, player, id => GiveStartingItem(player, id),
            (id, ex) => log.warn($"BattleRoyale: could not give {id} to {player.playerName}: {ex.Message}"));
    }

    static void GiveStartingItem(ScavPlayer player, string id) {
        var prefab = Resources.Load<GameObject>(id);
        if (prefab == null || prefab.GetComponent<Item>() == null)
            throw new InvalidOperationException("Missing item prefab.");
        var body = player.body;
        var go = UnityEngine.Object.Instantiate(prefab, player.netBody.GetPosition(), Quaternion.identity);
        var item = go.GetComponent<Item>();
        var sync = NetObjectRegistry.Server_EnsureItemIsNetworkRegistered(go);
        if (sync == null) throw new InvalidOperationException("Could not register the item on the server.");
        try {
            if (item.Stats.wearable && body.GetWearableBySlotID(item.Stats.wearSlotId) == null) {
                var limb = body.LimbByName(item.Stats.desiredWearLimb);
                if (limb != null && !limb.dismembered) {
                    body.WearWearable(item);
                    if (body.GetWearableBySlotID(item.Stats.wearSlotId) == item) return;
                }
            }
            foreach (var carried in body.GetSurfaceInventoryItems()) {
                var bag = carried != null ? carried.container : null;
                if (bag == null || carried.TryGetParentContainer(out _) || !bag.CanHoldItem(item)) continue;
                bag.LoadItem(item);
                if (item.TryGetParentContainer(out var parent) && parent == bag) return;
            }
            if (body.FirstEmptySlot() is int slot && body.GetItem(slot) == null) {
                body.PickUpItem(item, slot, force: true);
                if (body.GetItem(slot) == item) return;
            }
            log.l($"BattleRoyale: left {id} at {player.playerName}'s feet; no usable equipment or inventory space.");
        } finally {
            sync.WriteObjectIntoPacket();
        }
    }

    internal void RestoreWarmupGodmode(string reason) {
        var scope = warmupGodmode;
        warmupGodmode = null;
        if (scope?.Restore(ref Con._DEV_GODMODE) == true)
            log.l($"[battle royale] restored godmode to off ({reason})");
    }

    IEnumerator RunWarmup(IEnumerator sequence) {
        RestoreWarmupGodmode("warmup replaced");
        var scope = new BattleRoyaleGodmode(ref Con._DEV_GODMODE);
        var matchWorld = roundWorld;
        int matchLayer = roundLayer;
        warmupGodmode = scope;
        try {
            if (scope.EnabledByWarmup) log.l("[battle royale] enabled godmode for warmup");
            else if (log.verbose) log.l("[battle royale] warmup kept existing godmode");
            while (ReferenceEquals(scope, warmupGodmode) && Net.IsRunning && Net.IsServer &&
                   matchWorld != null && matchWorld == world && matchLayer == matchWorld.biomeDepth &&
                   sequence.MoveNext())
                yield return sequence.Current;
        } finally {
            try { (sequence as IDisposable)?.Dispose(); }
            finally {
                if (ReferenceEquals(scope, warmupGodmode))
                    RestoreWarmupGodmode("warmup ended or was interrupted");
            }
        }
    }

    private IEnumerator GameStartSequence() {
        var matchWorld = roundWorld;

        while (true) {
            var lviing = ScavPlayer.AllLivingPlayers;

            if (lviing.All(x => ( x.levelPlayTime > 20))) {
                break;
            }
            if (matchWorld == null || matchWorld != world || !Net.IsRunning || !Net.IsServer) yield break;

            yield return new WaitForSecondsRealtime(1f); 
        }

        yield return new WaitForSecondsRealtime(5f);
        if (matchWorld == null || matchWorld != world || !Net.IsRunning || !Net.IsServer) yield break;


        yield return new WaitForSecondsRealtime(1f);
        if (matchWorld == null || matchWorld != world || !Net.IsRunning || !Net.IsServer) yield break;

        var plr_positions = new Dictionary<ScavPlayer, Vector2?>();

        ServerMain.Server_AnnounceAlert(BattleRoyaleMessages.Pack("br_scatter"), true, false);

        Physics2D.SyncTransforms();
        var plrs = new List<ScavPlayer>(ScavPlayer.AllLivingPlayers);
        foreach (var item in plrs) {
            if (item == null || !item.IsAlive()) continue;
            Util.Body_DropAllItems(item.body);

            item.netBody?.StopPiggyback();
            bool placed = TryScatter(item, null, out var pos);
            if (!placed) log.warn($"BattleRoyale: no safe scatter point for {item.playerName}; keeping current position.");
            plr_positions[item] = placed ? pos : null;
            Util.DelayCallLambda(3, () => {
                if (matchWorld == null || matchWorld != world || item == null || item.body == null || WorldChunkSync.singleton == null) return;
                WorldChunkSync.singleton.timer_TilemapSync = 10;
                item.Server_RemindPlayersCurrentState(false, true);
            });


            SkillSync.HostGrant(item.body, 0, 1000);
            SkillSync.HostGrant(item.body, 1, 1000);
            SkillSync.HostGrant(item.body, 2, 1000);

            item.body.ResetHealth();
            yield return new WaitForSecondsRealtime(0.01f);
        }
        WorldChunkSync.singleton.timer_TilemapFluidSync = 10;
        WorldChunkSync.singleton.timer_TilemapSync = 10;

        yield return new WaitForSecondsRealtime(4f);
        if (matchWorld == null || matchWorld != world || !Net.IsRunning || !Net.IsServer) yield break;

        ServerMain.Server_AnnounceAlert($"5", true, false);
        yield return new WaitForSecondsRealtime(1f);
        Chat.Server_ChatAnnouncement(BattleRoyaleMessages.Pack("br_welcome"));

        ServerMain.Server_AnnounceAlert($"4", true, false);

        Multiplayer.rules.ShowPlayerDirections = false;
        Multiplayer.ApplyGameRules();

        yield return new WaitForSecondsRealtime(1f);
        ServerMain.Server_AnnounceAlert($"3", true, false);
        yield return new WaitForSecondsRealtime(1f);
        WorldChunkSync.singleton.timer_TilemapFluidSync = 10;
        WorldChunkSync.singleton.timer_TilemapSync = 10;
        ServerMain.Server_AnnounceAlert($"2", true,false);
        RadiationLine.line.Activate();
        yield return new WaitForSecondsRealtime(1f);
        ServerMain.Server_AnnounceAlert($"1", true,false);
        yield return null;
        log.l("battle royale: spawning weapons and items");
        SpawnWeapons();
        yield return new WaitForSecondsRealtime(1f);
        if (matchWorld == null || matchWorld != world || !Net.IsRunning || !Net.IsServer) yield break;
        WorldChunkSync.singleton.timer_TilemapFluidSync = 10;
        WorldChunkSync.singleton.timer_TilemapSync = 10;
        Physics2D.SyncTransforms();
        foreach (var player in ScavPlayer.AllLivingPlayers)
            if (player != null) plr_positions.TryAdd(player, null);
        foreach (var item in plr_positions) {
            try {
                if (item.Key == null || item.Key.body == null || !item.Key.body.alive) continue;
                item.Key.netBody?.StopPiggyback();
                if (!TryScatter(item.Key, item.Value, out _))
                    log.warn($"BattleRoyale: no safe final point for {item.Key.playerName}; keeping current position.");
                item.Key.Server_RemindPlayersCurrentState(false, true);
            }
            catch (Exception e) {
                log.error("BattleRoyale, final spawn sequence ERROR:" +  e.ToString());
            }
        }

        foreach (var player in plr_positions.Keys) GiveStartingGear(player);
        ServerMain.Server_AnnounceAlert(BattleRoyaleMessages.Pack("br_start"), true);
        yield return new WaitForSecondsRealtime(1f);
        WorldChunkSync.singleton.timer_TilemapFluidSync = 10;
        WorldChunkSync.singleton.timer_TilemapSync = 10;

        RestoreWarmupGodmode("round started");
        GAME_ON = true;
        Multiplayer.rules.PVP = true;
        Multiplayer.ApplyGameRules();




    }


}












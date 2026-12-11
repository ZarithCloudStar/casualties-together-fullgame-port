using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Together;

// host copies of a body. live players already keep their body across a descent.
// this file is the copy that survives a process restart, and a disconnect whose suitcase was lost.
public static class PlayerCheckpoint {
    const float Interval = 30f;

    static float _wait;
    static int _cursor;
    static bool _writing;
    internal static bool RestoringBody { get; private set; }
    static readonly HashSet<int> clientCrafted = new();
    static readonly HashSet<ScavPlayer> craftedLoaded = new();
    static object clientCraftedOwner;
    internal static bool ClientCraftedReceived { get; private set; }

    internal static void ResetCraftState() {
        clientCrafted.Clear(); craftedLoaded.Clear();
        ClientCraftedReceived = false; clientCraftedOwner = null;
    }
#if FULLGAME
    static bool checkedWrite;
    // Only the explicit save-and-exit batch requests exception propagation.
    // Existing automatic/disconnect checkpoints retain their logging behavior.
    internal static void RunChecked(Action write) {
        if (_writing || checkedWrite) throw new InvalidOperationException("A checkpoint is already being written.");
        checkedWrite = true;
        try { write(); }
        finally { checkedWrite = false; }
    }
#endif
    // mp species lock. separate from the bep config gg uses for a solo run.
    static readonly Dictionary<string, string> _species = new Dictionary<string, string>();
    static readonly Dictionary<string, int> _speciesSlot = new Dictionary<string, int>();

#if FULLGAME
    internal static void ResetSaveCaches() {
        _species.Clear(); _speciesSlot.Clear(); _gear.Clear(); _born.Clear();
        ResetCraftState();
        _capture = false; _wait = 0; _cursor = 0;
    }
#endif

    public static void Tick() {
#if FULLGAME
        // Do not overwrite the checkpoint with a fresh, not-yet-restored body
        // in the frames between worldgen completion and deferred restoration.
        if (Util.GameIsFull() && DeferredPlayerSaveRestore.InProgress) return;
#endif
        if (_writing || !Net.IsServer || !Util.IsWorldGenerated())
            return;
        var world = WorldGeneration.world;
        if (world == null || world.generatingWorld)
            return;

        _wait += Time.unscaledDeltaTime;
        if (_wait < Interval)
            return;
        _wait = 0f;

        var players = new List<ScavPlayer>(ScavPlayer.BodyToPlayerDict.Values);
        if (players.Count == 0)
            return;
        if (_cursor >= players.Count)
            _cursor = 0;

        for (int n = 0; n < players.Count; n++) {
            int i = (_cursor + n) % players.Count;
            var plr = players[i];
            if (plr == null || plr.body == null)
                continue;
            _cursor = i + 1;
            WriteOne(plr, false);
            if (!File.Exists(Path.Combine(SavesystemPatch.mpsavefolder, SavesystemPatch.mpsaveheaderfile)))
                WriteRules(true);
            return;
        }
    }

    public static bool HasPlayerFile(ScavPlayer plr) {
        if (plr == null)
            return false;
        return File.Exists(Path.Combine(Folder(plr), "save.sv"));
    }

    // called before RegenerateWorld, while biomeDepth is still the layer they just finished.
    public static void WriteLayerTransition() {
        if (!Net.IsServer)
            return;
        foreach (var plr in ScavPlayer.BodyToPlayerDict.Values) {
            if (plr == null || plr.body == null)
                continue;
            WriteOne(plr, true);
        }
        WriteRules(false);
    }

    public static void WriteOne(ScavPlayer plr, bool nextLayer) {
#if FULLGAME
        if (Util.GameIsFull() && DeferredPlayerSaveRestore.InProgress) return;
#endif
        if (SavesystemPatch.PreserveSave)
            return;
        if (_writing || plr == null || plr.body == null || PlayerCamera.main == null)
            return;
        if (!Net.IsServer)
            return;
        if (plr.checkpointRestoreFailed) {
#if FULLGAME
            if (checkedWrite) throw new IOException($"Player checkpoint still requires recovery: {plr.playerName}");
#endif
            return;
        }

        _writing = true;
        var previousPath = SavesystemPatch.savedatapathreplacement;
        try {
            var folder = Folder(plr);
            Directory.CreateDirectory(folder);
            // read before WriteForced replaces the file
            TryReadSpecies(plr.GetPersistentId(), out string keepSpecies, out int keepSlot);
            SavesystemPatch.savedatapathreplacement = folder;
            SaveSystem_SaveGame_MultiplayerPatch.WriteForced(plr.body);
            if (!nextLayer && WorldGeneration.world != null)
                StoreCurrentBiome(folder, WorldGeneration.world.biomeDepth);
            if (!string.IsNullOrEmpty(keepSpecies))
                StampSpecies(folder, keepSpecies, keepSlot);
            if (plr.IsLocal)
                CopyHostFlag(folder);
        } catch (Exception e) {
            log.error($"PlayerCheckpoint.WriteOne {plr}\n{e}");
#if FULLGAME
            if (checkedWrite) throw;
#endif
        } finally {
            SavesystemPatch.savedatapathreplacement = previousPath;
            _writing = false;
        }
    }

    public static bool TryLoadBodyOnly(ScavPlayer plr) {
        if (SavesystemPatch.PreserveSave || RestoringBody)
            return false;
        if (!Net.IsServer || plr == null || plr.body == null)
            return false;
        if (plr.ServerPlayerState != null && plr.ServerPlayerState.loaded_save)
            return false;
        var folder = Folder(plr);
        if (!File.Exists(Path.Combine(folder, "save.sv")))
            return false;
        if (PlayerCamera.main == null)
            return false;

        var snap = WorldRunSnapshot.Capture();
        var pos = plr.netBody != null ? plr.netBody.GetPosition() : (Vector2)plr.body.transform.position;
        var previousPath = SavesystemPatch.savedatapathreplacement;
        var camera = PlayerCamera.main;
        var previousBody = camera.body;
        List<ParkedGear> previousGear = null;
        HashSet<MonoBehaviour> previousComponents = null;
        CharacterHealthStateSyncPacket previousHealth = default;
        var previousSkills = plr.body.skills;
        bool captureStarted = false;
        bool committed = false;
        ItemSync.SuppressContainerWrite++;
        bool wasRestoring = RestoringBody;
        RestoringBody = true;
        try {
            SavesystemPatch.savedatapathreplacement = folder;
            // Vanilla assumes an empty inventory: an occupied saved slot is
            // interpreted as a bag containing the next record. Deferred restore
            // may run on an already equipped body. Validate before replacing it.
            var saved = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(Path.Combine(folder, "save.sv"))));
            if (saved["items"] is not JArray || saved["itemComponents"] is not JArray ||
                saved["body"] is not JObject || saved["limbs"] is not JArray)
                throw new InvalidDataException("Incomplete body checkpoint.");
            if (((JArray)saved["items"]).Count != ((JArray)saved["itemComponents"]).Count)
                throw new InvalidDataException("Checkpoint item/component count mismatch.");
            if (saved["bodyComponents"] is not JObject || saved["limbComponents"] is not JArray ||
                ((JArray)saved["limbs"]).Count != plr.body.limbs.Length ||
                ((JArray)saved["limbComponents"]).Count != plr.body.limbs.Length)
                throw new InvalidDataException("Incomplete body or limb component data.");

            previousComponents = new HashSet<MonoBehaviour>(SavedComponents(plr.body));
            previousHealth.Write(plr.body);
            previousGear = new List<ParkedGear>();
            ParkInventory(plr.body, previousGear);
            BeginGearCapture();
            captureStarted = true;
            SaveSystem.loadedRun = true;
            SaveSystem_HasSave_MultiplayerPatch.force = true;
            camera.body = plr.body;
            SaveSystem_LoadGame_MultiplayerPatch.ForceLoad();
            // Vanilla can catch a failed item creation internally and continue.
            if (_born.Count != ((JArray)saved["items"]).Count || _born.Any(item => item == null))
                throw new InvalidDataException("Checkpoint did not recreate every inventory record.");
            RecipeProgress.RestoreBlueprintXp(saved, plr);

            committed = true;
            plr.checkpointRestoreFailed = false;
            if (plr.ServerPlayerState != null)
                plr.ServerPlayerState.loaded_save = true;
#if FULLGAME
            plr.startChallengesResolved = true;
#endif
            int born = _born.Count;
            EndGearCapture(plr, true);
            foreach (var component in previousComponents)
                if (component != null) UnityEngine.Object.DestroyImmediate(component);
            plr.body.mindWipe = plr.body.GetComponent<MindwipeScript>();
            foreach (var gear in previousGear)
                RetireInventoryItem(gear.item);
            log.l($"LOAD: body-only player={plr.playerName} items={born} freeSlots={FreeSlots(plr.body)}/{plr.body.slots?.Length ?? 0}");

            if (plr.netBody != null) plr.netBody.SetBodyPosition(pos);
            else plr.body.transform.position = pos;
            if (plr.ServerPlayerState != null)
                plr.ServerPlayerState.did_give_spawn_location_from_a_save = false;
            return true;
        } catch (Exception e) {
            if (!committed) plr.checkpointRestoreFailed = true;
            log.error($"PlayerCheckpoint.TryLoadBodyOnly {plr}\n{e}");
            return committed;
        } finally {
            try {
                if (captureStarted && !committed) {
                    EndGearCapture(plr, false);
                    foreach (var component in SavedComponents(plr.body).ToArray())
                        if (!previousComponents.Contains(component)) UnityEngine.Object.DestroyImmediate(component);
                    plr.body.mindWipe = plr.body.GetComponent<MindwipeScript>();
                    previousHealth.Apply(plr.body);
                    plr.body.skills = previousSkills;
                }
                if (!committed && previousGear != null)
                    foreach (var gear in previousGear) gear.Restore();
            } finally {
                ItemSync.SuppressContainerWrite--;
                RestoringBody = wasRestoring;
                snap.Restore();
                SaveSystem_HasSave_MultiplayerPatch.force = false;
                SavesystemPatch.savedatapathreplacement = previousPath;
                camera.body = previousBody;
            }
            if (previousGear != null) RegisterBody(plr.body);
            ApplyLocalCraftMarkers();
#if FULLGAME
            // ForceLoad temporarily targets another player's body and changes
            // vanilla UI. Restore both players from their per-save choices.
            ChipState.ApplyGameplay(plr);
            if (ScavPlayer.LocalPlayer != plr) ChipState.ApplyGameplay(ScavPlayer.LocalPlayer);
#endif
            if (!RestoringBody && plr.netBody != null) SendCrafted(plr.netBody);
        }
    }

    public static void RegisterBody(Body body) {
        if (!Net.IsServer || body == null)
            return;

        // GetAllItemsThorough only walks one container level. A rejoin can carry
        // nested bags/pouches; a shallow register leaves their children without
        // a live network entity, so the client sees the container but no items.
        var items = body.GetComponentsInChildren<Item>(true);
        for (int i = 0; i < items.Length; i++) {
            var item = items[i];
            if (item == null || item.gameObject == null) continue;
            if (!NetObjectRegistry.ObjectShouldBeSynced(item.gameObject)) continue;
            NetObjectRegistry.Server_EnsureItemIsNetworkRegistered(item.gameObject);
        }

        // Publish links after every container in the hierarchy has an ID.
        for (int i = 0; i < items.Length; i++) {
            var item = items[i];
            if (item == null || item.gameObject == null) continue;
            if (NetObjectRegistry.IsSaveStateItem(item.gameObject)) continue;
            if (NetObjectRegistry.TryGetSyncInfo(item.gameObject, out var si) && si != null && !si.IsDestroyed)
                si.WriteContainerInfo();
        }
    }

    static IEnumerable<MonoBehaviour> SavedComponents(Body body) {
        foreach (var component in body.GetComponents<MonoBehaviour>())
            if (component != null && component.GetType().IsDefined(typeof(Saveable), true)) yield return component;
        foreach (var limb in body.limbs)
            foreach (var component in limb.GetComponents<MonoBehaviour>())
                if (component != null && component.GetType().IsDefined(typeof(Saveable), true)) yield return component;
    }

    readonly struct ParkedGear {
        internal readonly Item item;
        readonly Transform parent;
        readonly Vector3 position, scale;
        readonly Quaternion rotation;
        readonly int sibling;
        readonly bool active;

        internal ParkedGear(Item item) {
            this.item = item;
            var transform = item.transform;
            parent = transform.parent;
            position = transform.localPosition;
            scale = transform.localScale;
            rotation = transform.localRotation;
            sibling = transform.GetSiblingIndex();
            active = item.gameObject.activeSelf;
        }

        internal void Restore() {
            if (item == null) return;
            var transform = item.transform;
            transform.SetParent(parent, false);
            transform.localPosition = position;
            transform.localScale = scale;
            transform.localRotation = rotation;
            transform.SetSiblingIndex(sibling);
            item.gameObject.SetActive(active);
        }
    }

    static void ParkInventory(Body body, List<ParkedGear> parked) {
        // Only move the outer item. Bag contents stay attached and inactive.
        foreach (var item in body.GetComponentsInChildren<Item>(true)) {
            if (item == null || !item.transform.IsChildOf(body.transform)) continue;
            if (item.transform.parent.GetComponentInParent<Item>(true) != null) continue;
            parked.Add(new ParkedGear(item));
            item.gameObject.SetActive(false);
            item.transform.SetParent(null);
        }
    }

    static void RetireInventoryItem(Item item) {
        if (item == null) return;
        var hierarchy = item.GetComponentsInChildren<Item>(true);
        for (int i = hierarchy.Length - 1; i >= 0; i--) {
            var part = hierarchy[i];
            if (part == null) continue;
            if (part.TryGetComponent<Wearable>(out var wear)) wear.ClearSprites();
            part.gameObject.SetActive(false);
            part.transform.SetParent(null);
            if (NetObjectRegistry.TryGetSyncInfo(part.gameObject, out var sync) && sync != null && !sync.IsDestroyed)
                sync.Destroy();
            UnityEngine.Object.Destroy(part.gameObject);
        }
    }

    public static void RememberSpecies(string persistentId, string species, int slot) {
        if (string.IsNullOrEmpty(persistentId) || string.IsNullOrEmpty(species))
            return;
        _species[persistentId] = species;
        _speciesSlot[persistentId] = slot;
        StampSpecies(Path.Combine(SavesystemPatch.mpsavefolder, persistentId), species, slot);
    }

    public static bool TryReadSpecies(string persistentId, out string species, out int slot) {
        species = null;
        slot = 0;
        if (string.IsNullOrEmpty(persistentId))
            return false;
        if (_species.TryGetValue(persistentId, out species) && !string.IsNullOrEmpty(species)) {
            _speciesSlot.TryGetValue(persistentId, out slot);
            return true;
        }
        if (!ReadSpeciesFile(Path.Combine(SavesystemPatch.mpsavefolder, persistentId), out species, out slot))
            return false;
        _species[persistentId] = species;
        _speciesSlot[persistentId] = slot;
        return true;
    }

    // the first-craft payout is per player. the stock recipe flags in the file are one global table.
    internal static void StampCrafted(string folder, NetBody body) {
        var path = Path.Combine(folder, "save.sv");
        if (!File.Exists(path))
            return;
        try {
            var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(path)));
            var crafted = body.RecipesHasCrafterBefore;
            if (crafted != null) {
                var arr = new JArray();
                for (int i = 0; i < crafted.Count; i++)
                    arr.Add(crafted[i]);
                root["craftedBefore"] = arr;
            }
            var intel = RecipeProgress.CaptureForSave();
            if (intel != null)
                root["sharedRecipeINT"] = JArray.FromObject(intel);
            RecipeProgress.StampBlueprintXp(root, body.plr);
            File.WriteAllBytes(path, SaveSystem.Zip(root.ToString(Newtonsoft.Json.Formatting.None)));
        } catch (Exception e) {
            log.error($"PlayerCheckpoint.StampCrafted\n{e}");
#if FULLGAME
            if (checkedWrite) throw;
#endif
        }
    }

    internal static void ReadCrafted(string folder) {
        if (!Net.IsServer || PlayerCamera.main == null || PlayerCamera.main.body == null)
            return;
        if (!PlayerCamera.main.body.TryGetNetBody(out NetBody nb) || nb == null || !nb.IsPlayer)
            return;
        ReadCrafted(nb, folder);
        SendCrafted(nb);
    }

    static void ReadCrafted(NetBody nb, string folder) {
        MarkCraftedLoaded(nb);
        nb.RecipesHasCrafterBefore.Clear();
        var path = Path.Combine(folder, "save.sv");
        if (!File.Exists(path)) return;
        JArray arr;
        try {
            var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(path)));
            arr = root["craftedBefore"] as JArray;
        } catch (Exception e) {
            log.error($"PlayerCheckpoint.ReadCrafted\n{e}");
            return;
        }
        if (arr == null)
            return;
        for (int i = 0; i < arr.Count; i++) {
            if (arr[i] == null || arr[i].Type != JTokenType.Integer)
                continue;
            int index = arr[i].Value<int>();
            if (index >= 0 && Recipes.recipes != null && index < Recipes.recipes.Count && !nb.RecipesHasCrafterBefore.Contains(index))
                nb.RecipesHasCrafterBefore.Add(index);
        }
    }

    internal static void MarkCraftedLoaded(NetBody nb) {
        if (nb?.plr != null) craftedLoaded.Add(nb.plr);
    }

    internal static void EnsureCraftedLoaded(NetBody nb) {
        if (!Net.IsServer || nb?.plr == null || !craftedLoaded.Add(nb.plr)) return;
        // Read only personal markers early. Body/inventory loading stays deferred.
        if (!SavesystemPatch.PreserveSave && (SaveSystem.loadedRun || nb.plr.LateJoin)) ReadCrafted(nb, Folder(nb.plr));
    }

    internal static void NoteLocalCrafted(int index) {
        if (!Net.IsClient || index < 0) return;
        ApplyLocalCraftMarkers(); // Drop any set from a previous client manager first.
        clientCrafted.Add(index);
        if (ScavPlayer.LocalPlayer?.netBody != null && !ScavPlayer.LocalPlayer.netBody.RecipesHasCrafterBefore.Contains(index))
            ScavPlayer.LocalPlayer.netBody.RecipesHasCrafterBefore.Add(index);
    }

    internal static void ClearClientCrafted() {
        clientCrafted.Clear();
        LocalNetBody()?.RecipesHasCrafterBefore.Clear();
        ApplyLocalCraftMarkers();
    }

    // Mindwipe resets the victim's "made before" table, not the whole team's.
    // On the host every player shares the same static Recipes list, so clear
    // the authoritative per-body set and let ApplyLocalCraftMarkers project it.
    internal static void ClearLocalCrafted() {
        if (Net.IsClient) { ClearClientCrafted(); return; }
        NetBody nb = LocalNetBody();
        if (nb == null) return;
        nb.RecipesHasCrafterBefore?.Clear();
        ApplyLocalCraftMarkers();
    }

    internal static void ClearCrafted(NetBody nb) {
        if (nb == null) return;
        nb.RecipesHasCrafterBefore?.Clear();
        if (!Net.IsServer) return;
        if (nb.plr != null && nb.plr.IsLocal) ApplyLocalCraftMarkers();
        else SendCrafted(nb);
    }

    static NetBody LocalNetBody() {
        var plr = ScavPlayer.LocalPlayer;
        return plr != null && plr.body != null && plr.body.TryGetNetBody(out var nb) ? nb : null;
    }

    // Never project a loaded/global hasMadeBefore table onto another player.
    internal static void ApplyLocalCraftMarkers() {
        if (!Net.IsRunning || Recipes.recipes == null) return;
        if (Net.IsClient && !ReferenceEquals(clientCraftedOwner, Net.ClientEntityManager)) {
            clientCrafted.Clear(); ClientCraftedReceived = false;
            clientCraftedOwner = Net.ClientEntityManager;
        }
        var nb = LocalNetBody();
        for (int i = 0; i < Recipes.recipes.Count; i++) {
            Recipe recipe = Recipes.recipes[i];
            if (recipe != null)
                recipe.hasMadeBefore = Net.IsClient ? clientCrafted.Contains(recipe.index) : nb?.RecipesHasCrafterBefore?.Contains(recipe.index) == true;
        }
    }

    // the craft screen is local. a rejoin has a fresh table, so the owner has to be told which ones they already made.
    internal static void SendCrafted(NetBody nb) {
        if (!Net.IsServer || nb == null || !nb.IsPlayer || nb.plr == null) return;
        EnsureCraftedLoaded(nb);
        if (nb.plr.IsLocal) { ApplyLocalCraftMarkers(); return; }
        RecipeProgress.SendShared(nb.plr.playerId);
        var list = nb.RecipesHasCrafterBefore;
        int n = list == null ? 0 : list.Count;
        var writer = Net.CreateWriter(NetmsgId.CLIENT_CraftedBefore);
        writer.Put((ushort)n);
        for (int i = 0; i < n; i++)
            writer.Put(list[i]);
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, nb.plr.playerId);
    }

    [ClientReceiver((byte)NetmsgId.CLIENT_CraftedBefore)]
    static void Client_CraftedBefore(knetid _, NetDataReader reader) {
        reader.Get(out ushort count);
        var got = new HashSet<int>();
        for (int i = 0; i < count; i++) {
            reader.Get(out int index);
            if (index >= 0 && Recipes.recipes != null && index < Recipes.recipes.Count) got.Add(index);
        }
        clientCraftedOwner = Net.ClientEntityManager;
        clientCrafted.Clear(); clientCrafted.UnionWith(got); ClientCraftedReceived = true;
        var nb = LocalNetBody();
        if (nb != null) { nb.RecipesHasCrafterBefore.Clear(); nb.RecipesHasCrafterBefore.AddRange(got); }
        RecipeProgress.RefreshPanel();
    }

    static void StampSpecies(string folder, string species, int slot) {
        var path = Path.Combine(folder, "save.sv");
        if (!File.Exists(path))
            return;
        try {
            var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(path)));
            root["ggSpecies"] = species;
            root["ggSpeciesSlot"] = slot;
            File.WriteAllBytes(path, SaveSystem.Zip(root.ToString(Newtonsoft.Json.Formatting.None)));
        } catch (Exception e) {
            log.error($"PlayerCheckpoint.StampSpecies\n{e}");
#if FULLGAME
            if (checkedWrite) throw;
#endif
        }
    }

    static bool ReadSpeciesFile(string folder, out string species, out int slot) {
        species = null;
        slot = 0;
        var path = Path.Combine(folder, "save.sv");
        if (!File.Exists(path))
            return false;
        try {
            var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(path)));
            species = root.Value<string>("ggSpecies");
            slot = root.Value<int?>("ggSpeciesSlot") ?? 0;
            return !string.IsNullOrEmpty(species);
        } catch {
            return false;
        }
    }

    static string Folder(ScavPlayer plr) {
        return Path.Combine(SavesystemPatch.mpsavefolder, plr.GetPersistentId());
    }

    static void CopyHostFlag(string folder) {
        var from = Path.Combine(folder, "save.sv");
        var to = Path.Combine(SavesystemPatch.mpsavefolder, "save.sv");
        if (File.Exists(from))
            File.Copy(from, to, true);
    }

    // SaveGame stores biomeDepth + 1. a mid-layer tick wants the layer they are standing on.
    static void StoreCurrentBiome(string folder, int biomeDepth) {
        var path = Path.Combine(folder, "save.sv");
        var root = JObject.Parse(SaveSystem.Unzip(File.ReadAllBytes(path)));
        root["biome"] = biomeDepth;
        File.WriteAllBytes(path, SaveSystem.Zip(root.ToString(Newtonsoft.Json.Formatting.None)));
    }

    public static void WriteRules(bool midlevel) {
        try {
            if (WoundView.view == null || WoundView.view.cInfo == null || WoundView.view.cInfo.Length < 3)
                return;
            Directory.CreateDirectory(SavesystemPatch.mpsavefolder);
            var dict = new Dictionary<string, object>();
            dict["hello"] = "Multiplayer Mod created by Krokosha666";
            dict["MPVERSION"] = Plugin.MOD_VERSION;
            dict["GAMEVERSION"] = Application.version;
            dict["SAVEID"] = WoundView.view.cInfo[2];
            dict["LEVEL"] = midlevel;
            // Rules are live lobby state; never persist them in a checkpoint.
            dict[AchievementBreakSync.SaveHeaderKey] = SteamManager.disableAchievements;
            dict["PLRCHARS"] = ScavPlayer.ClientIdToPlayerDict.Values.Where(p => p != null && p.body != null)
                .ToDictionary(p => p.GetPersistentId(), p => p.body.charType);
#if FULLGAME
            SavedLayerModifier.WriteMultiplayer(dict, midlevel);
#else
            dict["MODIFIER"] = midlevel ? (WorldMP.GetLayerModifier()?.modifierIndex ?? -1) : -1;
#endif
            // Keep everyone's coordinates so a mid-layer save resumes exactly there.
            var positions = new Dictionary<string, (float, float)>();
            if (Util.GameIsFull()) {
                foreach (var pair in ScavPlayer.BodyToPlayerDict) {
                    try {
                        if (pair.Key == null || pair.Value == null) continue;
                        var p = pair.Key.transform.position;
                        positions[pair.Value.GetPersistentId()] = (p.x, p.y);
                    } catch (Exception posError) {
                        log.warn($"PlayerCheckpoint.WriteRules: could not record a position: {posError.Message}");
                    }
                }
                foreach (var pair in positions) log.l($"CHECKPOINT: position player={pair.Key} x={pair.Value.Item1:0.##} y={pair.Value.Item2:0.##}");
            }
            dict["PLRPOS"] = positions;
            var recipeIntel = RecipeProgress.CaptureForSave();
            if (recipeIntel != null) dict["RECIPES"] = recipeIntel;
#if FULLGAME
            var poses = PlayerPlacementCheckpoint.Capture();
            dict["PLRPOS"] = poses.ToDictionary(p => p.Key, p => (p.Value.x, p.Value.y));
            dict["PLRPOSE"] = poses;
            if (EndingFlow.Active) dict["ENDING"] = EndingFlow.Capture();
#endif
            var text = Newtonsoft.Json.JsonConvert.SerializeObject(dict, Newtonsoft.Json.Formatting.Indented);
            File.WriteAllText(Path.Combine(SavesystemPatch.mpsavefolder, SavesystemPatch.mpsaveheaderfile), text);
        } catch (Exception e) {
            log.error($"PlayerCheckpoint.WriteRules\n{e}");
#if FULLGAME
            if (checkedWrite) throw;
#endif
        }
    }

    // items born while a save is being applied. stock parks the extras at the body, then the spawn move leaves them there.
    static bool _capture;
    static readonly List<Item> _born = new List<Item>();
    // keyed by persistent id, not playerId: a reconnect can be handed a new playerId,
    // and reusing a retired playerId must never hand a player another player's gear.
    static readonly Dictionary<string, List<Item>> _gear = new Dictionary<string, List<Item>>(StringComparer.Ordinal);

    internal static void BeginGearCapture() {
        _capture = true;
        _born.Clear();
    }

    internal static void NoteGear(Item item) {
        if (!_capture || item == null)
            return;
        if (!_born.Contains(item))
            _born.Add(item);
    }

    static void EndGearCapture(ScavPlayer plr, bool succeeded) {
        _capture = false;
        var captured = _born.ToArray();
        _born.Clear();
        if (!succeeded) {
            foreach (var item in captured)
                RetireInventoryItem(item);
            return;
        }

        string id = PersistentKey(plr);
        var list = new List<Item>(captured);
        if (id != null) _gear[id] = list;
        Reclaim(plr.body, list, id);
    }

    internal static void ReclaimGear(ushort playerId) {
        if (!ScavPlayer.TryGetPlayerFromClientId(playerId, out ScavPlayer plr) || plr == null)
            return;
        string key = PersistentKey(plr);
        if (string.IsNullOrEmpty(key) || !_gear.TryGetValue(key, out List<Item> list))
            return;
        if (list.Count > 0)
            log.l($"[gear] reclaim player={plr.playerName} key={key} items={list.Count}");
        if (Reclaim(plr.body, list, key))
            RegisterBody(plr.body);
    }

    internal static void ForgetGear(ScavPlayer plr) {
        string key = PersistentKey(plr);
        if (!string.IsNullOrEmpty(key))
            _gear.Remove(key);
    }

    static string PersistentKey(ScavPlayer plr) {
        if (plr == null || (Net.IsRunningSteam ? plr.SteamId == 0 : string.IsNullOrEmpty(plr.playerName)))
            return null;
        try {
            return plr.GetPersistentId();
        } catch (Exception e) {
            log.warn($"PlayerCheckpoint.PersistentKey {plr}: {e.Message}");
            return null;
        }
    }

    // in a slot, on a limb, or inside a bag counts. sitting on the body root does not, the spawn pass tries again.
    static bool Seated(Item item, Body body) {
        Transform parent = item.transform.parent;
        if (parent == null)
            return false;
        if (parent.GetComponentInParent<Body>() != body)
            return false;
        if (parent.GetComponent<InventorySlot>() != null)
            return true;
        if (parent.GetComponent<Limb>() != null)
            return true;
        return parent.GetComponent<Container>() != null;
    }

    static bool Reclaim(Body body, List<Item> list, string ownerKey) {
        if (body == null || list == null)
            return false;
        int moved = 0;
        int foreign = 0;
        // walk backwards so a reference that outlived its owner can be dropped here.
        for (int i = list.Count - 1; i >= 0; i--) {
            Item item = list[i];
            if (item == null) {
                list.RemoveAt(i);
                continue;
            }
            Body owner = OwnerBody(item);
            if (GearOwner.IsForeign(owner != null, owner == body, OwnerKey(owner), ownerKey)) {
                // Reconnect, body rebuild or a reused player id can leave a gear
                // reference pointing at somebody else's body. Never pull that gear
                // onto this player: that is how a rejoin "stole" a teammate's bag.
                if (foreign < 3)
                    log.l($"[gear] skip {item.id} owned by {owner.name} (target={body.name})");
                list.RemoveAt(i);
                foreign++;
                continue;
            }
            if (Seated(item, body) || (owner == null && item.transform.parent != null)) {
                list.RemoveAt(i);
                continue;
            }
            try {
                Transform before = item.transform.parent;
                if (Seat(body, item) && item.transform.parent != before)
                    moved++;
                list.RemoveAt(i); // A published, loose overflow item is immediately fair to pick up.
                if (item.transform.parent == null)
                    NetObjectRegistry.Server_EnsureItemIsNetworkRegistered(item.gameObject)?.WriteObjectIntoPacket();
            } catch (Exception e) {
                log.error($"PlayerCheckpoint.Reclaim {item}\n{e}");
            }
        }
        if (foreign > 0)
            log.l($"load gear: dropped {foreign} reference(s) now held by another body");
        if (moved > 0 && log.verbose)
            log.l($"load gear back on {body} x{moved}");
        return moved > 0;
    }

    // The body that currently parents this item, if any. Body roots and bags all
    // sit under the owning Body, so one walk covers slots, limbs and containers.
    static Body OwnerBody(Item item) {
        if (item == null)
            return null;
        for (Transform t = item.transform.parent; t != null; t = t.parent) {
            if (t.TryGetComponent(out Body body))
                return body;
        }
        return null;
    }

    // Persistent id of the player whose body this is, or null when it cannot be
    // resolved (no NetBody / no player yet). Used only to compare owners, never as
    // the source of truth for what to reclaim.
    static string OwnerKey(Body body) {
        if (body == null)
            return null;
        return body.TryGetNetBody(out NetBody nb) && nb.plr != null &&
            ReferenceEquals(nb.plr.body, body) ? PersistentKey(nb.plr) : null;
    }

    static int FreeSlots(Body body) {
        if (body == null || body.slots == null)
            return 0;
        int free = 0;
        for (int i = 0; i < body.slots.Length; i++) {
            if (!body.HoldingItem(i))
                free++;
        }
        return free;
    }

    // A body-root parent has no wire representation (it is published as ground).
    // If no seat exists, keep a real loose item at the body rather than a ghost.
    static bool Seat(Body body, Item item) {
        if (item.Stats != null && item.Stats.wearable && TryWear(body, item))
            return true;
        if (TrySlot(body, item))
            return true;
        if (TryBag(body, item))
            return true;
        item.transform.SetParent(null);
        item.transform.position = body.transform.position;
        HeldSeat.Release(item);
        log.warn($"LOAD: no inventory seat for {item.id}; retained as a world item (freeSlots={FreeSlots(body)} onlyHoldInHands={item.Stats != null && item.Stats.onlyHoldInHands})");
        return false;
    }

    static bool TryWear(Body body, Item item) {
        Item worn = body.GetWearableBySlotID(item.Stats.wearSlotId);
        if (worn == item)
            return true;
        if (worn != null)
            return false;
        body.WearWearable(item);
        return item.transform.parent != null && item.transform.parent.GetComponent<Limb>() != null;
    }

    // a hand that is about to drop its contents is not a seat. the next frame would throw it back onto the old spot.
    static bool TrySlot(Body body, Item item) {
        if (body.slots == null)
            return false;
        bool handsOnly = item.Stats != null && item.Stats.onlyHoldInHands;
        for (int i = 0; i < body.slots.Length; i++) {
            InventorySlot slot = body.slots[i];
            if (slot == null || body.HoldingItem(i))
                continue;
            if (handsOnly && !slot.isHand)
                continue;
            if (slot.dropWhenUnconscious && slot.limb != null && !slot.canPickUp)
                continue;
            body.PickUpItem(item, i, true);
            if (item.transform.parent == slot.transform)
                return true;
            HeldSeat.Seat(body, item, i);
            if (item.transform.parent == slot.transform)
                return true;
        }
        return false;
    }

    static bool TryBag(Body body, Item item) {
        if (item.Stats != null && item.Stats.wearable && item.TryGetComponent(out Container own) && own.GetHoldingWeight() > 0f)
            return false;
        if (TryBagList(item, body.GetSurfaceInventoryItems()))
            return true;
        return TryBagList(item, body.GetAllWearables());
    }

    static bool TryBagList(Item item, IEnumerable<Item> hosts) {
        if (hosts == null)
            return false;
        foreach (Item host in hosts) {
            if (host == null || host == item || host.container == null)
                continue;
            if (!host.container.CanHoldItem(item))
                continue;
            item.transform.position = host.transform.position;
            ItemSync.Container_ForceLoadItem(item, host.container);
            if (item.transform.parent == host.container.transform)
                return true;
        }
        return false;
    }

    struct WorldRunSnapshot {
        bool hadWorld;
        int biomeDepth;
        int totalTraveled;
        float lootRarity;
        float trapRarity;
        Dictionary<string, object> runSettings;
        int caloriesConsumed;
        float savedRunTime;
        int[] woundInfo;
        int[] recipeIntel;
        int biomeOverride;
        bool unchipped;
        int endlessLoops;
        bool isMercRun, loadedRun;

        internal static WorldRunSnapshot Capture() {
            var s = new WorldRunSnapshot();
            s.loadedRun = SaveSystem.loadedRun;
            var world = WorldGeneration.world;
            if (world != null) {
                s.hadWorld = true;
                s.biomeDepth = world.biomeDepth;
                s.endlessLoops = world.endlessLoops;
                s.isMercRun = world.isMercRun;
                s.totalTraveled = world.totalTraveled;
                s.lootRarity = world.lootRarityMultiplier;
                s.trapRarity = world.trapRarityMultiplier;
                s.biomeOverride = (int)world.biomeOverride;
                s.unchipped = world.unchippedMode;
                s.runSettings = WorldGeneration.runSettings;
            }
            if (PlayerCamera.main != null)
                s.caloriesConsumed = PlayerCamera.main.caloriesConsumed;
            s.savedRunTime = SaveSystem.savedRunTime;
            if (WoundView.view != null && WoundView.view.cInfo != null && WoundView.view.cInfo.Length >= 4) {
                s.woundInfo = new int[4];
                Array.Copy(WoundView.view.cInfo, s.woundInfo, 4);
            }
            if (Recipes.recipes != null) {
                s.recipeIntel = new int[Recipes.recipes.Count];
                for (int i = 0; i < Recipes.recipes.Count; i++) {
                    var recipe = Recipes.recipes[i];
                    if (recipe != null)
                        s.recipeIntel[i] = recipe.INT;
                }
            }
            return s;
        }

        internal void Restore() {
            SaveSystem.loadedRun = loadedRun;
            var world = WorldGeneration.world;
            if (hadWorld && world != null) {
                world.biomeDepth = biomeDepth;
                world.endlessLoops = endlessLoops;
                world.isMercRun = isMercRun;
                world.totalTraveled = totalTraveled;
                world.lootRarityMultiplier = lootRarity;
                world.trapRarityMultiplier = trapRarity;
                world.biomeOverride = (WorldGeneration.OverrideSceneType)biomeOverride;
                world.unchippedMode = unchipped;
                if (runSettings != null)
                    WorldGeneration.runSettings = runSettings;
            }
            if (PlayerCamera.main != null)
                PlayerCamera.main.caloriesConsumed = caloriesConsumed;
            SaveSystem.savedRunTime = savedRunTime;
            if (woundInfo != null && WoundView.view != null && WoundView.view.cInfo != null && WoundView.view.cInfo.Length >= 4) {
                for (int i = 0; i < 4; i++)
                    WoundView.view.cInfo[i] = woundInfo[i];
            }
            if (recipeIntel != null && Recipes.recipes != null) {
                int n = Math.Min(recipeIntel.Length, Recipes.recipes.Count);
                for (int i = 0; i < n; i++) {
                    var recipe = Recipes.recipes[i];
                    if (recipe == null)
                        continue;
                    recipe.INT = recipeIntel[i];
                }
            }
        }
    }
}

// stock TryLoadGame instantiates each saved item before it parents it. this is the only window that sees the ones the slot refused.
[HarmonyPatch(typeof(Item), "Awake")]
static class Item_Awake_LoadGear {
    static void Postfix(Item __instance) {
        PlayerCheckpoint.NoteGear(__instance);
    }
}

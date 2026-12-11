using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Together;

// INT unlocks belong to the team. hasMadeBefore is only a local UI projection.
internal static class RecipeProgress {
    const float BlueprintIntXp = 30f;
    const string UsedBlueprintsKey = "sharedBlueprintUses";
    const string CreditedBlueprintsKey = "creditedBlueprintUses";

    static int[] baseIntel;
    static int[] pendingSavedIntel;
    static readonly List<int> usedBlueprints = new();
    static readonly Dictionary<string, int> creditedBlueprints = new();
    static readonly ConditionalWeakTable<Body, object> readyBodies = new();
    static int revision = 1;
    static readonly Dictionary<knetid, int> sent = new();
    internal static void ForgetRecipient(knetid client) => sent.Remove(client);
    static bool sharedReceived, openPending;
    static float nextRequest;
    // A worldgen-baseline state packet can arrive before Recipes.SetUpRecipes().
    static List<int> pendingShared;

    internal static void ResetNetwork() {
        ResetSync();
        pendingSavedIntel = null;
        pendingShared = null;
        usedBlueprints.Clear();
    }

    static void ResetSync() {
        sent.Clear(); revision++;
        creditedBlueprints.Clear();
        readyBodies.Clear();
        sharedReceived = openPending = false; nextRequest = 0;
        PlayerCheckpoint.ResetCraftState();
    }

    internal static int[] CaptureForSave() {
        if (Recipes.recipes == null) return null;
        return Recipes.recipes.Select(r => r != null ? r.INT : 0).ToArray();
    }

    internal static void RecipesCreated() {
        ResetSync();
        if (pendingSavedIntel == null) usedBlueprints.Clear();
        baseIntel = Recipes.recipes.Select(r => r?.INT ?? 0).ToArray();
        ApplyPendingShared();
        if (pendingShared != null) {
            List<int> pending = pendingShared;
            pendingShared = null;
            ApplyShared(pending);
        } else if (Net.IsClient && Net.IsConnected) {
            RequestShared();
        }
    }

    static void RequestShared() {
        Net.Client_Send(DeliveryMethod.ReliableOrdered, Net.CreateWriter(NetmsgId.SERVER_RequestRecipeState));
    }

    static void ApplyShared(List<int> unlocked) {
        if (Recipes.recipes == null) {
            pendingShared = unlocked;
            return;
        }
        var set = new HashSet<int>(unlocked);
        for (int i = 0; i < Recipes.recipes.Count; i++) {
            if (Recipes.recipes[i] == null) continue;
            if (set.Contains(i)) Recipes.recipes[i].INT = 0;
            else if (baseIntel != null && i < baseIntel.Length) Recipes.recipes[i].INT = baseIntel[i];
        }
        sharedReceived = true;
        RefreshPanel();
    }

    static bool Valid(int index) => Recipes.recipes != null && index >= 0 && index < Recipes.recipes.Count && Recipes.recipes[index] != null;

    internal static void RestoreShared(JObject data) {
        if (!Net.IsServer || data == null) return;
        int[] saved = ReadSavedIntel(data);
        if (saved == null) return;
        pendingSavedIntel = saved;
        usedBlueprints.Clear();
        if (data[UsedBlueprintsKey] is JArray uses) {
            try { usedBlueprints.AddRange(uses.ToObject<int[]>()); }
            catch (Exception e) { log.warn("[recipes] blueprint XP history could not be read: " + e.Message); }
        }
        ApplyPendingShared();
    }

    internal static void StampBlueprintXp(JObject data, ScavPlayer player) {
        data[UsedBlueprintsKey] = JArray.FromObject(usedBlueprints);
        creditedBlueprints.TryGetValue(player.GetPersistentId(), out int credited);
        data[CreditedBlueprintsKey] = credited;
    }

    internal static void RestoreBlueprintXp(JObject data, ScavPlayer player) {
        string id = player.GetPersistentId();
        // A reconnect in this process already has the authoritative receipt.
        if (creditedBlueprints.ContainsKey(id) || data[UsedBlueprintsKey] is not JArray uses) return;
        try {
            int credited = Math.Min(data.Value<int?>(CreditedBlueprintsKey) ?? 0, Math.Min(uses.Count, usedBlueprints.Count));
            int matching = 0;
            // The personal body file may predate the loaded team checkpoint.
            while (matching < credited && uses[matching].Value<int>() == usedBlueprints[matching]) matching++;
            creditedBlueprints[id] = matching;
        } catch (Exception e) {
            log.warn("[recipes] blueprint XP receipt could not be read: " + e.Message);
        }
    }

    static int[] ReadSavedIntel(JObject data) {
        try {
            var explicitTable = data["sharedRecipeINT"] as JArray;
            if (explicitTable != null)
                return explicitTable.ToObject<int[]>();
        } catch (Exception e) {
            log.warn("[recipes] sharedRecipeINT could not be read: " + e.Message);
        }
        if (data["savedRecipeData"] == null) return null;
        try {
            var saved = data["savedRecipeData"].ToObject<SavedRecipeData>()?.saved;
            if (saved == null) return null;
            return saved.Select(x => x.Item2).ToArray();
        } catch (Exception e) {
            log.warn("[recipes] savedRecipeData could not be read: " + e.Message);
            return null;
        }
    }

    // Apply only after recipes exist. The host writes this table into the save
    // itself, and restores it again after every deferred player load, because a
    // per-player save can apply an older savedRecipeData table afterwards.
    internal static void ApplyPendingShared() {
        if (!Net.IsServer || pendingSavedIntel == null || Recipes.recipes == null) return;
        int count = Math.Min(pendingSavedIntel.Length, Recipes.recipes.Count);
        for (int i = 0; i < count; i++) {
            Recipe recipe = Recipes.recipes[i];
            if (recipe == null) continue;
            recipe.INT = pendingSavedIntel[i];
            if (recipe.INT == 0) recipe.specialKnown = true;
        }
        revision++;
        PlayerCheckpoint.ApplyLocalCraftMarkers();
        log.l("[recipes] restored shared blueprint state unlocked=" +
            Recipes.recipes.Count(r => r != null && r.INT == 0));
    }

    internal static void FinishRestore() {
        if (!Net.IsServer) return;
        bool restoredTable = pendingSavedIntel != null;
        if (restoredTable) ApplyPendingShared();
        pendingSavedIntel = null;
        foreach (var player in ScavPlayer.ClientIdToPlayerDict.Values) {
            if (player == null) continue;
            GrantMissingBlueprintXp(player, finishRestore: true);
            if (restoredTable) SendShared(player.playerId, true);
        }
    }

    internal static void Learn(Body body, int index) {
        if (!Valid(index)) return;
        if (!Net.IsRunning) {
            Recipes.recipes[index].INT = 0;
            SkillSync.HostGrant(body, 2, BlueprintIntXp);
            Notify(index);
        } else if (Net.IsServer) LearnServer(index);
    }

    static void LearnServer(int index) {
        // The server item action records each consumed copy. Two blueprints
        // can teach the same recipe, but each item is spent only once.
        usedBlueprints.Add(index);
        foreach (var player in ScavPlayer.ClientIdToPlayerDict.Values)
            GrantMissingBlueprintXp(player);

        if (pendingSavedIntel != null && index < pendingSavedIntel.Length) pendingSavedIntel[index] = 0;
        if (Recipes.recipes[index].INT == 0) return;
        Recipes.recipes[index].INT = 0; revision++;
        Notify(index);
        Multiplayer.Server_SendRelayMessageToClients((byte)NetmsgId.CLIENT_BlueprintThing, (knetid)index, true, false);
        log.l("[recipes] shared blueprint learned index=" + index);
    }

    static void GrantMissingBlueprintXp(ScavPlayer player, bool finishRestore = false) {
        // Wait for Body.Start and any disk restore that can replace the skills.
#if FULLGAME
        if (!finishRestore && DeferredPlayerSaveRestore.InProgress) return;
#endif
        if (usedBlueprints.Count == 0 || pendingSavedIntel != null || PlayerCheckpoint.RestoringBody ||
            player == null || player.body == null || player.body.skills == null ||
            !readyBodies.TryGetValue(player.body, out _)) return;

        string id = player.GetPersistentId();
        creditedBlueprints.TryGetValue(id, out int credited);
        int used = usedBlueprints.Count;
        if (used <= credited) return;

        // Commit before sending the health snapshot, which is retried by the normal health sync.
        creditedBlueprints[id] = used;
        SkillSync.HostGrant(player.body, 2, BlueprintIntXp * (used - credited), clientPredicted: false);
    }

    internal static void BodyReady(NetBody body) {
        readyBodies.GetOrCreateValue(body.body);
        GrantMissingBlueprintXp(body.plr);
        // A late joiner still gets the one-shot scanner INT/recipe after restore.
        NanoScannerSync.OnBodyReady(body);
    }

    internal static void ReceiveLearned(int index) {
        if (!Net.IsClient || !Valid(index)) return;
        bool changed = Recipes.recipes[index].INT != 0;
        Recipes.recipes[index].INT = 0;
        if (changed) Notify(index);
        RefreshPanel();
    }

    static void Notify(int index) {
        if (PlayerCamera.main != null && Valid(index))
            PlayerCamera.main.DoAlert(Locale.GetOther("learnedrecipe").Replace("r1", Locale.GetItem(Recipes.recipes[index].simpleName)));
    }

    internal static void SendShared(knetid client, bool force = false) {
        // ForceLoad temporarily installs a personal save's global table. The
        // body-load finally restores the team table and sends the state then.
        if (!Net.IsServer || PlayerCheckpoint.RestoringBody || Recipes.recipes == null || (!force && sent.TryGetValue(client, out int prior) && prior == revision)) return;
        var unlocked = Recipes.recipes.Select((r, i) => (r, i)).Where(p => p.r != null && p.r.INT == 0).Select(p => p.i).ToArray();
        var writer = Net.CreateWriter(NetmsgId.CLIENT_BlueprintState);
        writer.Put((ushort)unlocked.Length);
        foreach (int index in unlocked) writer.Put(index);
        Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, client);
        sent[client] = revision;
    }

    [ClientReceiver((byte)NetmsgId.CLIENT_BlueprintState)]
    static void ReceiveShared(knetid _, NetDataReader reader) {
        int count = reader.GetUShort();
        var unlocked = new List<int>(count > 0 ? count : 0);
        for (int i = 0; i < count; i++) {
            int index = reader.GetInt();
            if (index >= 0) unlocked.Add(index);
        }
        if (!Net.IsClient) return;
        // The worldgen baseline can arrive before Recipes.SetUpRecipes().
        ApplyShared(unlocked);
    }

    [ServerReceiver((byte)NetmsgId.SERVER_RequestRecipeState)]
    static void RequestState(knetid client, NetDataReader _) {
        if (!Net.IsServer || !ScavPlayer.TryGetPlayerAndNetBodyFromClientId(client, out var player, out var nb) || player.body == null) return;
        GrantMissingBlueprintXp(player);
        SendShared(client, true);
        PlayerCheckpoint.SendCrafted(nb);
    }

    internal static bool Ready(bool opening) {
        if (!Net.IsRunning) return true;
        PlayerCheckpoint.ApplyLocalCraftMarkers();
#if FULLGAME
        if (Net.IsServer && DeferredPlayerSaveRestore.InProgress) return false;
#endif
        if (!Net.IsClient || (sharedReceived && PlayerCheckpoint.ClientCraftedReceived)) return true;
        if (opening) openPending = true;
        if (Time.realtimeSinceStartup >= nextRequest) {
            nextRequest = Time.realtimeSinceStartup + 2f;
            Net.Client_Send(DeliveryMethod.ReliableOrdered, Net.CreateWriter(NetmsgId.SERVER_RequestRecipeState));
        }
        return false;
    }

    internal static void RefreshPanel() {
        PlayerCheckpoint.ApplyLocalCraftMarkers();
        var cam = PlayerCamera.main;
        if (cam == null || cam.craftingPanel == null) return;
        if (openPending && sharedReceived && PlayerCheckpoint.ClientCraftedReceived) {
            openPending = false;
            cam.OpenCraftScreen();
        } else if (cam.craftingPanel.activeSelf) cam.RefreshRecipeList();
    }
}

[HarmonyPatch(typeof(Recipes), nameof(Recipes.SetUpRecipes))]
internal static class RecipeProgress_Setup {
    [HarmonyPriority(Priority.Last)]
    static void Postfix() => RecipeProgress.RecipesCreated();
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.OpenCraftScreen))]
internal static class RecipeProgress_Open {
    [HarmonyPriority(Priority.First)]
    static bool Prefix() {
        if (RecipeProgress.Ready(true)) return true;
        Util.DoAlert("正在同步你的制作记录和全队蓝图，请稍候。 / Syncing your crafting progress and team blueprints.");
        return false;
    }
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.RefreshRecipeList))]
internal static class RecipeProgress_Refresh {
    [HarmonyPriority(Priority.First)]
    static void Prefix() { PlayerCheckpoint.ApplyLocalCraftMarkers(); }
}

[HarmonyPatch(typeof(NetBody), nameof(NetBody.ResetMind))]
internal static class RecipeProgress_MindReset {
    static void Postfix(NetBody __instance) {
        if (Net.IsServer) {
            PlayerCheckpoint.MarkCraftedLoaded(__instance);
            PlayerCheckpoint.SendCrafted(__instance);
        } else if (Net.IsClient && __instance.IsLocal) PlayerCheckpoint.ClearClientCrafted();
    }
}

[HarmonyPatch(typeof(Body), "Start")]
internal static class RecipeProgress_BodyReady {
    [HarmonyPriority(Priority.Last)]
    static void Postfix(Body __instance) {
        if (!Net.IsRunning || !Net.IsServer || !__instance.TryGetNetBody(out var nb) || !nb.IsPlayer || nb.plr == null) return;
        // Other Body.Start patches restore the disk/disconnect copy first.
        RecipeProgress.BodyReady(nb);
        if (!nb.plr.IsLocal) RecipeProgress.SendShared(nb.plr.playerId, true);
        PlayerCheckpoint.SendCrafted(nb);
    }
}

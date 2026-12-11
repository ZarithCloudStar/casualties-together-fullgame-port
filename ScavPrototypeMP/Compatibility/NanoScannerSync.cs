using System.Collections.Generic;
using System.Linq;
using CasualtiesTogetherUtils;
using HarmonyLib;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

// Vanilla runs the scanner useAction on the local machine only: one body gets
// the 200 INT and the recipe table changes are never replicated. The server
// owns the one-shot unlock, grants 200 INT to every player (including late
// joiners), and sets the mercenary scarf recipe to INT 18 for the whole team.
[HarmonyPatch(typeof(Item), nameof(Item.SetupItems))]
internal static class NanoScannerSetup
{
    [HarmonyPriority(Priority.Last)]
    static void Postfix() => NanoScannerSync.Install();
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.RefreshRecipeList))]
internal static class NanoScannerRecipeRefresh
{
    [HarmonyPriority(Priority.First)]
    static void Prefix() => NanoScannerSync.ApplyLocal();
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.RefreshCurrentlySelectedRecipe))]
internal static class NanoScannerRecipeDetails
{
    [HarmonyPriority(Priority.First)]
    static void Prefix() => NanoScannerSync.ApplyLocal();
}

[HarmonyPatch(typeof(PlayerCamera), nameof(PlayerCamera.OpenCraftScreen))]
internal static class NanoScannerRecipeOpen
{
    [HarmonyPriority(Priority.First)]
    static void Prefix() => NanoScannerSync.RequestState();
}

[HarmonyPatch(typeof(Recipes), nameof(Recipes.SetUpRecipes))]
internal static class NanoScannerRecipesCreated
{
    [HarmonyPriority(Priority.Last)]
    static void Postfix() => NanoScannerSync.OnRecipesCreated();
}

internal static class NanoScannerSync
{
    private const int TeamInt = 18;
    private const float TeamIntXp = 200f;

    private static bool installed;
    private static ulong ownerSteamId;
    private static readonly HashSet<string> granted = new HashSet<string>();

    internal static bool IsUsed =>
        WorldGeneration.world != null && WorldGeneration.world.isMercRun;

    internal static void Install()
    {
        if (installed) return;
        if (!Item.GlobalItems.TryGetValue("nanotechscanner", out var info)) return;
        var original = info.useAction;
        info.useAction = (body, item) => Use(body, item, original);
        installed = true;
    }

    private static void Use(Body body, Item item, ItemInfo.Use original)
    {
        if (body == null || item == null) return;

        if (!Net.IsRunning)
        {
            original(body, item);
            return;
        }

        if (Net.IsClient && !Net.IsServer)
        {
            if (!body.IsBodyLocal()) return;
            if (IsUsed)
            {
                Alert(body, "alertnanotechrepeat");
                return;
            }
            if (ItemSync.TryGetSyncInfo(item, out var si))
            {
                var writer = Net.CreateWriter(PortMsgId.SERVER_NanoScannerUse);
                writer.Put(si.syncId);
                Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
            }
            return;
        }

        if (Net.IsServer)
            ServerUse(body, item);
    }

    internal static void ServerUse(Body body, Item item)
    {
        var world = WorldGeneration.world;
        if (world == null || body == null || item == null || item.id != "nanotechscanner") return;

        if (world.isMercRun)
        {
            Alert(body, "alertnanotechrepeat");
            SendState();
            return;
        }
        if (!world.canStartMercRun)
        {
            Alert(body, "alertnanotechfail");
            return;
        }

        if (!body.TryGetNetBody(out var nb) || nb.plr == null || nb.plr.SteamId == 0)
            return;

        ownerSteamId = nb.plr.SteamId;
        world.isMercRun = true;
        world.canStartMercRun = false;
        granted.Clear();

        var merc = Recipes.recipes?.FirstOrDefault(r => r != null && r.result.id == "mercscarf");
        if (merc != null)
        {
            merc.specialKnown = true;
            merc.INT = TeamInt;
        }

        foreach (var player in ScavPlayer.AllPlayers)
        {
            if (player == null || player.body == null) continue;
            granted.Add(player.GetPersistentId());
            SkillSync.HostGrant(player.body, 2, TeamIntXp);
        }

        ApplyLocal();
        SendState();

        if (body.IsBodyLocal())
            PlayerCamera.main?.DoAlert(Locale.GetOther("alertnanotechsuccess"));

        if (PlayerCamera.main != null && PlayerCamera.main.craftingPanel != null &&
            PlayerCamera.main.craftingPanel.activeSelf)
            PlayerCamera.main.RefreshRecipeList();
    }

    // A player who joins after the scan still gets the INT and the recipe.
    internal static void OnBodyReady(NetBody nb)
    {
        if (!Net.IsServer || !IsUsed || nb == null || nb.plr == null || nb.body == null) return;
        string id = nb.plr.GetPersistentId();
        if (!granted.Add(id)) return;
        SkillSync.HostGrant(nb.body, 2, TeamIntXp);
        SendState();
    }

    internal static void OnRecipesCreated()
    {
        if (!IsUsed)
        {
            granted.Clear();
            ownerSteamId = 0;
            return;
        }
        ApplyLocal();
        RequestState();
    }

    internal static void ApplyLocal()
    {
        if (!IsUsed) return;
        var merc = Recipes.recipes?.FirstOrDefault(r => r != null && r.result.id == "mercscarf");
        if (merc == null) return;
        merc.specialKnown = true;
        merc.INT = TeamInt;
    }

    internal static void RequestState()
    {
        if (!Net.IsClient || Net.IsServer) return;
        Net.Client_Send(DeliveryMethod.ReliableOrdered,
            Net.CreateWriter(PortMsgId.SERVER_RequestNanoScannerState));
    }

    private static void SendState(knetid? recipient = null)
    {
        if (!Net.IsServer) return;
        var writer = Net.CreateWriter(PortMsgId.CLIENT_NanoScannerState);
        writer.Put(ownerSteamId);
        writer.Put((byte)(IsUsed ? 1 : 0));
        // This is a CLIENT receiver; sending it to the host makes the host log
        // "I AM HOST, I CANT DO THIS SHIT" on every state update.
        if (recipient is knetid client)
            Net.Server_SendTo(DeliveryMethod.ReliableOrdered, writer, client);
        else
            Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, ServerMain.AllClientIdsExceptHost);
    }

    private static void Alert(Body body, string key)
    {
        if (body == null || !body.IsBodyLocal() || PlayerCamera.main == null) return;
        PlayerCamera.main.DoAlert(Locale.GetOther(key));
    }

    [ServerReceiver((ushort)PortMsgId.SERVER_NanoScannerUse)]
    static void ServerUseMessage(knetid clientId, NetDataReader reader)
    {
        reader.Get(out knetid syncId);
        if (!ItemSync.TryGetItem(syncId, out _, out var item) || item == null || item.id != "nanotechscanner")
            return;
        if (!ScavPlayer.TryGetPlayerFromClientId(clientId, out var player) || player.body == null)
            return;
        ServerUse(player.body, item);
    }

    [ServerReceiver((ushort)PortMsgId.SERVER_RequestNanoScannerState)]
    static void ServerStateRequest(knetid client, NetDataReader _)
    {
        if (ServerMain.AllClientIdsExceptHost.Contains(client))
            SendState(client);
    }

    [ClientReceiver((ushort)PortMsgId.CLIENT_NanoScannerState)]
    static void ClientState(knetid _, NetDataReader reader)
    {
        reader.Get(out ulong owner);
        reader.Get(out byte usedByte);
        ownerSteamId = owner;

        var world = WorldGeneration.world;
        if (world != null && usedByte != 0)
        {
            world.isMercRun = true;
            world.canStartMercRun = false;
        }

        ApplyLocal();
        if (PlayerCamera.main != null && PlayerCamera.main.craftingPanel != null &&
            PlayerCamera.main.craftingPanel.activeSelf)
            PlayerCamera.main.RefreshRecipeList();
    }
}

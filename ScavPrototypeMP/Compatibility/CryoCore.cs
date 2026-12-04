#if FULLGAME
using LiteNetLib;
using UnityEngine;

namespace Together;

internal sealed class CryoSpent : MonoBehaviour {
    internal bool Reported;
    internal float NextTry;
}

internal static class CryoCore {
    internal const string ItemId = "cryogeniccore";
    const string SpentCommand = "cryo_spent";
    const float Reach = 8f;

    internal static bool IsSpent(Item item) => Net.IsRunning && Net.IsClient &&
        item.id == ItemId && item.TryGetComponent<CryoSpent>(out _);

    internal static void MarkSpent(Item item) {
        if (!item.TryGetComponent(out CryoSpent spent)) {
            // Keep the local spend even when the sync entity has not arrived yet.
            spent = item.gameObject.AddComponent<CryoSpent>();
        }
        TryReport(item, spent);
    }

    // A late-registered replica still needs its one authoritative spend.
    internal static void Tick(Item item) {
        if (item != null && item.TryGetComponent(out CryoSpent spent) &&
            !spent.Reported && Time.realtimeSinceStartup >= spent.NextTry)
            TryReport(item, spent);
    }

    static void TryReport(Item item, CryoSpent spent) {
        if (spent.Reported)
            return;
        spent.NextTry = Time.realtimeSinceStartup + 0.5f;
        if (!ItemSync.TryGetItemSyncInfo(item, out var si) || si == null || si.ItemUnavailable)
            return;

        var writer = Multiplayer.CreateNamedWriter("CustomCommand");
        writer.Put($"{SpentCommand} {si.syncId.id} {si.Version}");
        Net.Client_Send(DeliveryMethod.ReliableOrdered, writer);
        spent.Reported = true;
    }

    [CTPostInit]
    static void Init() {
        ServerMain.ServerCustomCommandsDict[SpentCommand] = (player, _, args) => {
            if (!Net.IsServer || !Multiplayer.IsNetworkActiveAndIsWorldGenerated() ||
                player == null || !player.IsAlive() || args.Length != 3 ||
                !ushort.TryParse(args[1], out ushort syncId) || syncId == 0 ||
                !byte.TryParse(args[2], out byte version))
                return;

            if (!ItemSync.TryGetItem(syncId, out var si, out var item) ||
                si == null || si.Version != version ||
                item.id != ItemId || !(item.condition > 0f))
                return;

            var body = player.body;
            // Temperature is host-authoritative; a cold player cannot spend the core.
            if (body.temperature <= 41.5f ||
                !ItemSync.CheckIfBodyReachThisItem(item, body, Reach) ||
                !(Vector2.Distance(item.transform.position, body.transform.position) <= Reach))
                return;

            item.condition = 0f;
            si.WriteObjectIntoPacket();
            // The client already ran the native cooling; mirror the authoritative
            // chill so the next health snapshot cannot undo it.
            body.temperature -= 10f;
            if (player.TryGetNetBody(out var pb))
                MedicalSync.ForceHealth(pb);
            ItemSync.SpentDestroy(item);
        };
    }
}
#endif

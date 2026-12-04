using UnityEngine;

namespace Together;

internal sealed class ThrowOpening {
    const double Lifetime = 1.0;
    readonly Item item;
    readonly Rigidbody2D rb;
    readonly knetid clientId;
    readonly Vector2 position;
    readonly float rotation;
    readonly double started;
    bool firstSendTick;
    bool done;

    ThrowOpening(Item item, Rigidbody2D rb, knetid clientId) {
        this.item = item;
        this.rb = rb;
        this.clientId = clientId;
        position = rb.position;
        rotation = rb.rotation;
        started = Time.realtimeSinceStartupAsDouble;
    }

    internal static void Begin(SyncInfo info, Body thrower, knetid clientId) {
        Item item = info.item;
        if (item == null || item.transform.parent != null || thrower.HoldingItem(item) ||
            item.rb == null || !item.rb.simulated)
            return;

        var opening = new ThrowOpening(item, item.rb, clientId);
        info.WriteThrowOpeningPacket(opening.rb);
        info.throwOpening = opening;
        opening.Log(info, "tx1", 0.0);
    }

    bool IsReleased(SyncInfo info) => item != null && info.go == item.gameObject &&
        item.transform.parent == null && rb != null && item.rb == rb;

    internal static bool OwnsSampling(SyncInfo info) =>
        info.throwOpening is { done: false } opening && opening.IsReleased(info);

    internal static void Tick(SyncInfo info) {
        var opening = info.throwOpening;
        if (opening == null) return;

        double elapsed = Time.realtimeSinceStartupAsDouble - opening.started;
        if (opening.done || elapsed >= Lifetime || !opening.IsReleased(info)) {
            info.throwOpening = null;
            return;
        }

        // LES sends after entity Update. Keep tx1 intact through that first send.
        if (!opening.firstSendTick) {
            opening.firstSendTick = true;
            return;
        }

        if (!opening.rb.simulated || !opening.PoseChanged()) return;
        opening.done = true;
        info.WriteThrowOpeningPacket(opening.rb);
        opening.Log(info, "tx2", elapsed);
    }

    bool PoseChanged() {
        Vector2 now = rb.position;
        Vector2_4byte_512 first = position;
        Vector2_4byte_512 next = now;
        if ((now - position).sqrMagnitude > 0.0001f && (first.x != next.x || first.y != next.y))
            return true;

        float angle = rb.rotation;
        return Mathf.Abs(Mathf.DeltaAngle(rotation, angle)) > 0.5f &&
            Mathf.Abs(Mathf.DeltaAngle(Mathf.Round(rotation), Mathf.Round(angle))) >= 1f;
    }

    void Log(SyncInfo info, string sample, double elapsed) {
#if !RELEASE || PLAYTEST
        Plugin.Logger?.LogInfo($"[throw-opening] host {sample} item={item.id} sync={info.Id} client={clientId} ms={elapsed * 1000.0:F1}");
#endif
    }
}

#if FULLGAME
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace Together;

// The generic object sync registers at most 16 objects per pass. Crystal
// biomes are dense, so clients see the terrain first and crystals pop in over
// several seconds. Preload only crystals that are already near a remote client;
// spend at most 2ms/frame and let the normal stream pick up everything else.
internal static class CrystalStream {
    const float Radius = 160f;
    const float ScanInterval = 1f;
    const int MaxPerFrame = 8;
    const long BudgetMs = 2;

    static readonly List<CrystalBehaviour> Crystals = new();
    static readonly List<BuildingEntity> Queue = new();
    static readonly HashSet<BuildingEntity> Queued = new();
    static float nextScan, nextLog;
    static int loaded, lastLoaded;

    internal static void Tick() {
        if (!Net.IsRunning || !Net.IsServer) return;
        float now = Time.unscaledTime;
        if (now >= nextScan) {
            Crystals.Clear();
            Crystals.AddRange(Object.FindObjectsOfType<CrystalBehaviour>(true));
            nextScan = now + ScanInterval;
        }
        if (Queue.Count == 0) {
            foreach (CrystalBehaviour crystal in Crystals) {
                if (crystal == null) continue;
                BuildingEntity build = crystal.GetComponentInParent<BuildingEntity>(true);
                if (build == null || NetObjectRegistry.IsRegistered(build) || !NearRemoteClient(build.transform.position)) continue;
                if (Queued.Add(build)) Queue.Add(build);
            }
        }
        if (Queue.Count == 0) return;

        Stopwatch watch = Stopwatch.StartNew();
        int processed = 0;
        while (Queue.Count > 0 && processed < MaxPerFrame && watch.ElapsedMilliseconds < BudgetMs) {
            BuildingEntity build = Queue[0];
            Queue.RemoveAt(0);
            if (build == null) continue;
            Queued.Remove(build);
            if (NetObjectRegistry.IsRegistered(build) || !NearRemoteClient(build.transform.position)) continue;
            try {
                NetObjectRegistry.SafeNewGO(build.gameObject);
                loaded++;
            } catch (System.Exception ex) {
                log.warn("[crystal-stream] register failed: " + ex.Message);
            }
            processed++;
        }
        if (now >= nextLog) {
            nextLog = now + 5f;
            if (loaded != lastLoaded)
                log.l($"[crystal-stream] preloaded={loaded - lastLoaded} queued={Queue.Count}");
            lastLoaded = loaded;
        }
    }

    static bool NearRemoteClient(Vector2 pos) {
        foreach (ScavPlayer plr in ScavPlayer.ClientIdToPlayerDict.Values) {
            if (plr == null || plr.IsLocal || plr.body == null) continue;
            Vector2 at = plr.ServerPlayerState?.last_client_position ?? plr.pos;
            if (Vector2.Distance(pos, at) <= Radius) return true;
        }
        return false;
    }
}
#endif

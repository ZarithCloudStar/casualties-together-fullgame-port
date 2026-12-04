#if FULLGAME
using HarmonyLib;
using LiteEntitySystem;
using LiteEntitySystem.Internal;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Together;
using UnityEngine;
using AliveSet = LiteEntitySystem.Collections.AVLTree<LiteEntitySystem.Internal.InternalEntity>;

namespace KrokV5Optimization;

internal static class SyncInfoPark {
    const float QuietSeconds = 0.5f;
    const float WakeInterval = 0.2f;

    sealed class Activity {
        public GameObject Mesh;
        public Vector2 Position;
        public Quaternion Rotation;
        public double ChangedAt;
    }

    static readonly ConditionalWeakTable<SyncInfo, Activity> ActivityByEntity = new();
    static readonly HashSet<SyncInfo> Pending = new();
    static readonly HashSet<SyncInfo> Parked = new();
    static readonly List<SyncInfo> Waking = new();

    static FieldInfo _aliveField;
    static Action<AliveSet, InternalEntity> _add;
    static Func<AliveSet, InternalEntity, bool> _remove;
    static ClientEntityManager _manager;
    static AliveSet _alive;
    static float _wakeAt;
    static bool _armed;

    internal static void Install(Harmony harmony) {
        const BindingFlags methods = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        MethodInfo delta = AccessTools.DeclaredMethod(typeof(ClientEntityManager), "ApplyEntityDelta");
        if (delta == null) {
            OptimizerMain.Log.LogWarning("[KrokV5Opt] SyncInfoPark skipped: ApplyEntityDelta missing");
            return;
        }

        MethodInfo update = AccessTools.DeclaredMethod(typeof(ClientEntityManager), nameof(ClientEntityManager.Update));
        FieldInfo field = AccessTools.Field(typeof(ClientEntityManager), "AliveEntities");
        if (update != null && field?.FieldType == typeof(AliveSet)) {
            var parameters = new[] { typeof(InternalEntity) };
            _add = typeof(AliveSet).GetMethod("Add", methods, null, parameters, null)
                ?.CreateDelegate(typeof(Action<AliveSet, InternalEntity>)) as Action<AliveSet, InternalEntity>;
            _remove = typeof(AliveSet).GetMethod("Remove", methods, null, parameters, null)
                ?.CreateDelegate(typeof(Func<AliveSet, InternalEntity, bool>)) as Func<AliveSet, InternalEntity, bool>;
            if (_add != null && _remove != null) {
                harmony.Patch(update, postfix: new HarmonyMethod(typeof(SyncInfoPark), nameof(AfterTick)));
                _aliveField = field;
            }
        }

        harmony.Patch(delta, postfix: new HarmonyMethod(typeof(SyncInfoPark), nameof(AfterDelta)));
        _armed = true;
        OptimizerMain.Log.LogDebug(_aliveField != null
            ? "[KrokV5Opt] SyncInfoPark uses AliveEntities"
            : "[KrokV5Opt] SyncInfoPark uses the SyncInfo.Update early return");
    }

    static bool IsActive =>
        _armed && OptimizerMain.SyncInfoParkEnabled.Value && Net.IsRunning && Net.IsClient && !Net.IsServer;

    static bool CanPark(SyncInfo si, bool afterApply) {
        if (!IsActive || si.IsLocal || si.IsLocalControlled || si.ItemUnavailable ||
            si.ClientManager != Net.ClientEntityManager || WorldSnapshotTransfer.BlockClientObjects ||
            WorldSnapshotTransfer.Applying || si.container_data1.Value != 0 || si.freshitemdrop.Value ||
            si.HasThrowPrediction) {
            return false;
        }

        GameObject mesh = si.go;
        if (mesh == null || si.tracker == null || si.tracker.gameObject != mesh ||
            !ReferenceEquals(si.tracker.syncInfo, si)) {
            return false;
        }

        Vector2 position = mesh.transform.position;
        if (ClientViewRange.Contains(position) ||
            !NetObjectRegistry.NetIdToSyncInfoDict.TryGetValue(si.Id, out var indexed) || !ReferenceEquals(indexed, si) ||
            !NetObjectRegistry.SyncRegistry.TryGetValue(mesh, out var tracked) || !ReferenceEquals(tracked, si) ||
            mesh.GetComponentInParent<Container>(true) != null || mesh.GetComponentInParent<Body>(true) != null ||
            mesh.TryGetComponent<TraderScript>(out _) || mesh.TryGetComponent<SpiderHandler>(out _) ||
            mesh.TryGetComponent<TurretScript>(out _) || mesh.TryGetComponent<CeilingTurret>(out _) ||
            si.resourceId.Value == LayerBuildingStream.SlimTurretId ||
            si.resourceId.Value == LayerBuildingStream.TurretId || si.IsIgnored()) {
            return false;
        }

        if (!ActivityByEntity.TryGetValue(si, out Activity activity)) {
            if (!afterApply)
                return false;
            activity = ActivityByEntity.GetValue(si, static _ => new Activity());
        }

        double now = Time.realtimeSinceStartupAsDouble;
        Quaternion rotation = mesh.transform.rotation;
        if (activity.Mesh != mesh || (activity.Position - position).sqrMagnitude > 0.0001f ||
            activity.Rotation != rotation) {
            activity.Mesh = mesh;
            activity.Position = position;
            activity.Rotation = rotation;
            activity.ChangedAt = now;
            return false;
        }

        return now - activity.ChangedAt >= QuietSeconds && now - si.lastPositionUpdateTime >= QuietSeconds;
    }

    internal static bool SkipUpdate(SyncInfo si) => _aliveField == null && CanPark(si, false);

    internal static void AfterApply(SyncInfo si) {
        // Normal mesh creation, snapshot adoption and packet application have run.
        if (CanPark(si, true) && _aliveField != null)
            Pending.Add(si);
    }

    static void AfterTick(ClientEntityManager __instance) {
        if (Pending.Count == 0)
            return;
        if (IsActive && __instance == Net.ClientEntityManager) {
            if (_manager != __instance) {
                Parked.Clear();
                _manager = __instance;
                _alive = (AliveSet)_aliveField.GetValue(__instance);
                _wakeAt = 0f;
            }

            // Both the logic and visual traversals of AliveEntities have finished.
            foreach (SyncInfo si in Pending) {
                if (CanPark(si, false) && _remove(_alive, si))
                    Parked.Add(si);
            }
        }
        Pending.Clear();
    }

    static void AfterDelta(ClientEntityManager __instance, InternalEntity __0) {
        if (!IsActive || __instance != Net.ClientEntityManager || __0 is not SyncInfo si)
            return;
        if (ActivityByEntity.TryGetValue(si, out Activity activity))
            activity.ChangedAt = Time.realtimeSinceStartupAsDouble;

        Pending.Remove(si);
        if (__instance == _manager)
            Wake(si);
    }

    static void Wake(SyncInfo si) {
        if (Parked.Remove(si) && !si.IsDestroyed && !si.IsRemoved &&
            ReferenceEquals(_manager.GetEntityById<SyncInfo>(si), si) && !_alive.Contains(si)) {
            _add(_alive, si);
        }
    }

    internal static void Tick() {
        if (_manager == null)
            return;
        if (_manager != Net.ClientEntityManager) {
            ShutdownState();
            return;
        }
        if (Parked.Count == 0)
            return;

        bool active = IsActive;
        float now = Time.unscaledTime;
        if (active && now < _wakeAt)
            return;
        _wakeAt = now + WakeInterval;

        foreach (SyncInfo si in Parked) {
            if (!active || !CanPark(si, false))
                Waking.Add(si);
        }
        foreach (SyncInfo si in Waking)
            Wake(si);
        Waking.Clear();
    }

    internal static void Shutdown() {
        _armed = false;
        Tick();
        ShutdownState();
        _aliveField = null;
    }

    static void ShutdownState() {
        Pending.Clear();
        Parked.Clear();
        _manager = null;
        _alive = null;
    }
}
#endif

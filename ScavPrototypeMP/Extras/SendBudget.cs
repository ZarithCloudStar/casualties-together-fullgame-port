using LiteEntitySystem;
using LiteEntitySystem.Internal;
using UnityEngine;

namespace Together;

// bodies and anything on a body stay every tick.
// a ground item or building that is not near a player waits three ticks out of four.
// les only asks this for an active player. a joiner still on a baseline gets everything.
internal static class SendBudget
{
	internal static bool Allow(InternalEntity entity, NetPlayer player)
	{
		if (player == null || entity == null || Keep(entity))
			return true;
		ushort tick = entity.EntityManager != null ? entity.EntityManager.Tick : (ushort)0;
		return (entity.Id & 3) == (tick & 3);
	}

	static bool Keep(InternalEntity entity)
	{
		if (entity is not SyncInfo info)
			return true;
		// LES acknowledges whole snapshots. If this entity is skipped on the
		// expiry tick, a peer can acknowledge past its false/0 change without
		// receiving it. Keep the entity eligible after it stops floating too.
		if (info.HasPublishedFreshDrop || info.HasRecentLooseTransition)
			return true;
		if (info.tracker != null && (info.tracker.isNearby || info.tracker.IsCrystal()))
			return true;
		// Only trust the tracker cache when it still describes this entity. The
		// direct query stays as the fallback for registration changes.
		if (info.tracker != null && info.tracker.syncInfo == info && info.tracker.gameObject == info.go)
			return info.tracker.HeldByBodyCached();
		if (info.go != null && info.go.transform.parent != null && info.go.transform.parent.GetComponentInParent<Body>() != null)
			return true;
		return false;
	}
}

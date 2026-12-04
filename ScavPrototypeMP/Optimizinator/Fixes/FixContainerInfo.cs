using Together;
using UnityEngine;

namespace KrokV5Optimization;

internal static class FixContainerInfo
{
	internal static long ParentHolds;

	internal static string Evidence() => "parentHold=" + ParentHolds;

	// A known inventory parent can temporarily lose its network entity during restore or teardown.
	internal static bool ParentLinkMissing(Item item)
	{
		Transform parent = item.transform.parent;
		if (parent == null)
			return false;
		if (parent.TryGetComponent(out InventorySlot slot))
			return slot.body == null || !slot.body.TryGetNetBody(out NetBody owner) || !BodyLinkReady(owner);
		if (item.Stats != null && item.Stats.wearable && parent.TryGetComponent(out Limb limb))
			return limb.body == null || !limb.body.TryGetNetBody(out NetBody wearer) || !BodyLinkReady(wearer);
		if (!parent.TryGetComponent(out Container _))
			return false;
		NetBody carrier = parent.GetComponentInParent<NetBody>(true);
		return carrier != null && !BodyLinkReady(carrier);
	}

	private static bool BodyLinkReady(NetBody body)
	{
		SyncBody sync = body != null ? body.syncBody : null;
		return sync != null && sync.Id != 0 && !sync.IsDestroyed && !sync.IsRemoved &&
			NetBody.TryGetNetBodyFromId(sync.Id, out NetBody registered) && ReferenceEquals(registered, body);
	}
}

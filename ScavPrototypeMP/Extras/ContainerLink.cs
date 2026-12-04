namespace Together;

// A reused entity id does not identify the same body or bag.
internal static class ContainerLink {
    internal static byte VersionOf(NetBody body) {
        if (body == null || body.syncBody == null) {
            return 0;
        }
        return body.syncBody.Version;
    }

    internal static bool TryBody(SyncInfo item, out NetBody body) {
        body = null;
        if (item == null) {
            return false;
        }
        ushort id = item.container_netId.Value.id;
        if (id == 0) {
            return false;
        }
        if (!NetBody.TryGetNetBodyFromId(new knetid(id), out NetBody owner) || owner == null || owner.syncBody == null) {
            return false;
        }
        if (owner.syncBody.IsDestroyed || owner.syncBody.IsRemoved || owner.syncBody.Id != id ||
            owner.syncBody.Version != item.container_ver.Value) {
            return false;
        }
        body = owner;
        return true;
    }

    internal static bool TryBag(SyncInfo item, out SyncInfo bag) {
        bag = null;
        if (item == null) {
            return false;
        }
        ushort id = item.container_netId.Value.id;
        if (id == 0) {
            return false;
        }
        if (!NetObjectRegistry.TryGetSyncInfo(new knetid(id), out bag) || bag == null || bag.ItemUnavailable || bag.IsRemoved || bag.go == null) {
            return false;
        }
        if (bag.Version != item.container_ver.Value) {
            bag = null;
            return false;
        }
        return true;
    }
}

namespace Together;

// Bag links also check the version because the next spawn of that id can be a different bag.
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
        if (!NetBody.TryGetNetBodyFromId(new knetid(id), out body) || body == null || body.syncBody == null) {
            return false;
        }
        // The body with this id is the one in the session. A stale version hid the
        // hotbar item and prevented it from being taken out.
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
        if (!NetObjectRegistry.TryGetSyncInfo(new knetid(id), out bag) || bag == null || bag.ItemUnavailable || bag.go == null) {
            return false;
        }
        if (bag.Version != item.container_ver.Value) {
            bag = null;
            return false;
        }
        return true;
    }
}

namespace Together;

// Unity-free decision for "should this queued gear be skipped because it now sits
// on somebody else's body". PlayerCheckpoint translates the scene into the inputs;
// this type stays free of UnityEngine so a plain net8.0 test can pin every branch.
internal static class GearOwner {
    // hasOwner          : the item is parented under some Body right now.
    // ownerIsTargetBody : that body is exactly the body we are reclaiming onto.
    // ownerKey          : persistent id of the owning body's player (may be null).
    // targetKey         : persistent id of the player being restored (may be null).
    internal static bool IsForeign(bool hasOwner, bool ownerIsTargetBody, string ownerKey, string targetKey) {
        if (!hasOwner || ownerIsTargetBody)
            return false; // loose, or already on this exact body.
        if (string.IsNullOrEmpty(targetKey))
            return true; // cannot prove ownership: never move somebody's gear.
        if (string.IsNullOrEmpty(ownerKey))
            return true; // owner unknown: never move somebody's gear.
        return ownerKey != targetKey; // same player's stale body is fine; a different player is not.
    }
}

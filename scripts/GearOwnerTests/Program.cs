using System;
using Together;

internal static class Program {
    static int checks;
    static void Assert(bool value, string message) {
        if (!value)
            throw new Exception("FAIL: " + message);
        checks++;
    }

    static int Main() {
        // loose item: always reclaimable.
        Assert(!GearOwner.IsForeign(false, false, null, null), "loose item is never foreign");
        // already on the exact target body: never foreign, even when keys disagree.
        Assert(!GearOwner.IsForeign(true, true, null, null), "item on target body is not foreign");
        Assert(!GearOwner.IsForeign(true, true, "B", "A"), "same body ignores key mismatch");
        // a different body, target key unresolved: conservative skip.
        Assert(GearOwner.IsForeign(true, false, "B", null), "unresolved target key skips");
        Assert(GearOwner.IsForeign(true, false, "B", ""), "empty target key skips");
        // a different body, owner key unresolved: conservative skip.
        Assert(GearOwner.IsForeign(true, false, null, "A"), "unresolved owner key skips");
        Assert(GearOwner.IsForeign(true, false, "", "A"), "empty owner key skips");
        // a different body, owner is another player: skip (the reported theft case).
        Assert(GearOwner.IsForeign(true, false, "B", "A"), "different persistent id skips");
        // a different body, but same persistent id (the player's stale old body): reclaim.
        Assert(!GearOwner.IsForeign(true, false, "A", "A"), "same persistent id on old body is not foreign");
        Console.WriteLine("GearOwner tests OK (" + checks + " checks)");
        return 0;
    }
}

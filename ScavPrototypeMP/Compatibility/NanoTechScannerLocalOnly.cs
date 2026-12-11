using CasualtiesTogetherUtils;
using HarmonyLib;
using UnityEngine;

namespace Together;

// NanoTechScanner.Update only checks "is this item inside an InventorySlot".
// A remote player's replicated scanner is also inside their InventorySlot on
// every client, so the client shows the host's depth line as if it were local.
// Only let a scanner owned by the local body drive the alert / techScannerHeld.
[HarmonyPatch(typeof(NanoTechScanner), nameof(NanoTechScanner.Update))]
internal static class NanoTechScannerLocalOnly
{
    static bool Prefix(NanoTechScanner __instance)
    {
        if (__instance == null)
            return false;

        Item item = __instance.GetComponent<Item>();
        if (item == null)
            return true;

        Body owner = item.transform.parent != null
            ? item.transform.parent.GetComponentInParent<Body>()
            : null;
        if (owner != null && !owner.IsBodyLocal())
        {
            // Also clear a line that a replicated scanner already created
            // before this guard (or before a reload).
            Talker talker = __instance.GetComponent<Talker>();
            if (talker != null && talker.text != null)
                talker.text.text = "";
            return false;
        }
        return true;
    }
}

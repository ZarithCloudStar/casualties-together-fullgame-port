using HarmonyLib;
using UnityEngine;

namespace Together;

// MenuExperimentBlink indexes textOffset[chr] with PlayerPrefs "lastchar".
// A stale/out-of-range last character (mod or old save) throws
// IndexOutOfRangeException at main-menu Start.
[HarmonyPatch(typeof(MenuExperimentBlink), nameof(MenuExperimentBlink.Start))]
internal static class MenuExperimentBlinkGuard
{
    static void Prefix()
    {
        int chr = PlayerPrefs.GetInt("lastchar", 0);
        if (chr < 0 || chr > 2)
            PlayerPrefs.SetInt("lastchar", 0);
    }
}

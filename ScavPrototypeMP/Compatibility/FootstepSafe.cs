using HarmonyLib;
using UnityEngine;

namespace Together;

[HarmonyPatch(typeof(WorldGeneration), nameof(WorldGeneration.RandomStepSound))]
internal static class WorldGeneration_RandomStepSound_SafePatch {
    static readonly string[] Preferred = { "Concrete", "Rock", "Metal", "Dirt" };

    static bool Prefix(WorldGeneration __instance, string step, ref AudioClip __result) {
        var dict = __instance.footstepDict;
        if (dict == null || dict.Count == 0)
            return false;
        if (step != null && dict.TryGetValue(step, out var exact) && (__result = Pick(exact)) != null)
            return false;
        foreach (string key in Preferred) {
            if (key != step && dict.TryGetValue(key, out var clips) && (__result = Pick(clips)) != null)
                return false;
        }
        foreach (var entry in dict) {
            if (entry.Key != step && (__result = Pick(entry.Value)) != null)
                return false;
        }
        // Sound.Play accepts null. Returning a silent step lets Jump apply velocity.
        return false;
    }

    static AudioClip Pick(AudioClip[] clips) {
        if (clips == null || clips.Length == 0)
            return null;
        int count = 0;
        foreach (var clip in clips)
            if (clip != null) count++;
        if (count == 0)
            return null;
        int index = Random.Range(0, count);
        foreach (var clip in clips)
            if (clip != null && index-- == 0) return clip;
        return null;
    }
}

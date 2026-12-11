using System;
using System.Collections;
using System.Reflection;

namespace Together;

internal static class CuCacheWarm {
    internal static IEnumerator BeforeWorldGeneration() {
        // Give CUCoreLib and the other plugins their first Start before loading prefabs.
        yield return null;
        if (WorldGeneration.world != null && WorldGeneration.world.generatingWorld) yield break;

        var core = CuCoreRuntime.Assembly;
        if (core == null) yield break;
        var cache = core.GetType("CUCoreLib.Helpers.ResourceCache", false);
        var init = cache?.GetMethod("TryInitialize", BindingFlags.Public | BindingFlags.Static,
            null, Type.EmptyTypes, null);
        if (init == null) {
            log.warn("CUCoreLib ResourceCache.TryInitialize was not found.");
            yield break;
        }

        try {
            init.Invoke(null, null);
        } catch (Exception e) {
            log.warn($"CUCoreLib cache warmup failed: {e.GetBaseException().Message}");
        }
    }
}

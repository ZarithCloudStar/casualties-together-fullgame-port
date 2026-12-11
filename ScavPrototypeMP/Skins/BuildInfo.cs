using BepInEx.Logging;
using System;
using System.Reflection;
using Together;

// cucorelib flags are optional. a miss stays a log line.
internal static class BuildInfo {
    internal static bool IsFullGame { get; private set; }
    internal static bool Known { get; private set; }

    internal static void Log(ManualLogSource log) {
        if (log == null) {
            return;
        }

        try {
            var core = CuCoreRuntime.Assembly;
            Type build = core?.GetType("CUCoreLib.Helpers.GameBuildInfo", false);
            if (build != null) {
                PropertyInfo full = build.GetProperty("IsFullGame",
                    BindingFlags.Public | BindingFlags.Static);
                if (full != null && full.PropertyType == typeof(bool)) {
                    IsFullGame = (bool)full.GetValue(null);
                    Known = true;
                }
            }

            if (!Known) {
                Type utils = core?.GetType("CUCoreLib.Helpers.CUCoreUtils", false);
                MethodInfo isDemo = utils?.GetMethod("IsDemo", BindingFlags.Public | BindingFlags.Static,
                    null, Type.EmptyTypes, null);
                if (isDemo?.ReturnType == typeof(bool)) {
                    IsFullGame = !(bool)isDemo.Invoke(null, null);
                    Known = true;
                }
            }
        } catch (Exception ex) {
            log.LogDebug("Build detection failed: " + ex.Message);
        }

        string name = Known ? (IsFullGame ? "full game" : "demo") : "unknown";
        log.LogInfo("Game build: " + name + ".");
    }
}

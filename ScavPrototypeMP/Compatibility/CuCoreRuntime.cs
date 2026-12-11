using BepInEx.Bootstrap;
using System.Reflection;

namespace Together;

internal static class CuCoreRuntime {
    internal const string PluginGuid = "net.cucorelib";

    // Resolve the plugin the chainloader actually started after all Awake calls.
    internal static Assembly Assembly =>
        Chainloader.PluginInfos.TryGetValue(PluginGuid, out var plugin) && plugin.Instance != null
            ? plugin.Instance.GetType().Assembly
            : null;
}

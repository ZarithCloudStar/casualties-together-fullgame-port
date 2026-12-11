using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Together;

namespace KrokV5Optimization;

internal static class LiquidSanitize
{
    static string[] lastWireRegistry;
    static readonly bool[] ReportedUnmappedWireIds = new bool[256];
    static readonly HashSet<string> ReportedUnregisteredIds = new();

    internal static int Clean(WaterContainerItem container, string source = null)
    {
        if (container == null)
            return 0;
        container.stack ??= new List<LiquidStack>();
        return Clean(container.stack, source);
    }

    internal static int Clean(IList<LiquidStack> stack, string source = null)
    {
        if (stack == null)
            return 0;

        int removed = 0;
        List<string> examples = null;
        for (int i = stack.Count - 1; i >= 0; i--)
        {
            LiquidStack entry = stack[i];
            string reason = entry == null ? "null-entry" :
                string.IsNullOrEmpty(entry.liquidId) ? "empty-id" :
                !IsValidAmount(entry.amount) ? "invalid-amount" : null;
            if (reason != null)
            {
                examples ??= new List<string>(4);
                if (examples.Count < 4)
                    examples.Add(entry == null ? reason : $"{reason} id={entry.liquidId ?? "<null>"} ml={entry.amount:R}");
                stack.RemoveAt(i);
                removed++;
            }
            else if (!IsKnownId(entry.liquidId) && ReportedUnregisteredIds.Count < 64 &&
                ReportedUnregisteredIds.Add(entry.liquidId))
            {
                Plugin.log.LogWarning($"[liquid] retained unregistered id={entry.liquidId} ml={entry.amount:R} source={source ?? "-"} client={Net.IsClient}");
            }
        }

        if (removed > 0)
            Plugin.log.LogWarning($"[liquid] removed {removed} invalid stack(s) source={source ?? "-"} client={Net.IsClient} registryCount={Liquids.Registry?.Count ?? -1} samples=[{string.Join(", ", examples)}]");
        return removed;
    }

    // The wire only represents entries with a shared numeric ID. Applying those
    // entries must preserve locally saved liquids outside that map.
    internal static void ClearMapped(WaterContainerItem container)
    {
        Clean(container, nameof(ClearMapped));
        container.stack.RemoveAll(entry => IsKnownId(entry.liquidId) &&
            Item_SetupItems_Listener.LiquidIdRegistry.ContainsKey(entry.liquidId));
    }

    internal static void Clean(NonDescriptCan can)
    {
        if (can.liquidIds == null || can.liquidWeights == null)
        {
            can.liquidIds?.Clear();
            can.liquidWeights?.Clear();
            return;
        }

        int count = Math.Min(can.liquidIds.Count, can.liquidWeights.Count);
        can.liquidIds.RemoveRange(count, can.liquidIds.Count - count);
        can.liquidWeights.RemoveRange(count, can.liquidWeights.Count - count);
        for (int i = count - 1; i >= 0; i--)
        {
            if (IsKnownId(can.liquidIds[i]) && IsValidAmount(can.liquidWeights[i]))
                continue;
            can.liquidIds.RemoveAt(i);
            can.liquidWeights.RemoveAt(i);
        }
    }

    internal static bool IsKnownId(string id)
    {
        var registry = Liquids.Registry;
        return !string.IsNullOrEmpty(id) && registry != null && registry.TryGetValue(id, out var liquid) && liquid != null;
    }

    internal static bool IsValidAmount(float amount)
    {
        return amount > 0f && !float.IsNaN(amount) && !float.IsInfinity(amount);
    }

    internal static bool TryDecode(byte netId, float amount, out string id)
    {
        var names = Item_SetupItems_Listener.LiquidNetIdToId;
        id = names != null && netId < names.Length ? names[netId] : null;
        if (!IsValidAmount(amount)) return false;
        if (IsKnownId(id)) return true;
        if (!ReferenceEquals(lastWireRegistry, names)) {
            lastWireRegistry = names;
            Array.Clear(ReportedUnmappedWireIds, 0, ReportedUnmappedWireIds.Length);
        }
        if (names != null && !ReportedUnmappedWireIds[netId]) {
            ReportedUnmappedWireIds[netId] = true;
            Plugin.log.LogWarning($"[liquid] rejected wire liquid netId={netId} localId={id ?? "<unmapped>"} ml={amount:R} wireRegistrySize={names.Length} registryCount={Liquids.Registry?.Count ?? -1}");
        }
        return false;
    }
}

[HarmonyPatch(typeof(ItemInfo), nameof(ItemInfo.GetValue))]
internal static class UnregisteredLiquidValuePatch
{
    static readonly LiquidType Unregistered = new LiquidType();

    static LiquidType Lookup(Dictionary<string, LiquidType> registry, string id) =>
        id != null && registry != null && registry.TryGetValue(id, out var liquid) && liquid != null ? liquid : Unregistered;

    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var indexer = AccessTools.PropertyGetter(typeof(Dictionary<string, LiquidType>), "Item");
        var lookup = AccessTools.Method(typeof(UnregisteredLiquidValuePatch), nameof(Lookup));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(indexer)) {
                instruction.opcode = OpCodes.Call;
                instruction.operand = lookup;
            }
            yield return instruction;
        }
    }
}

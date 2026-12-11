using HarmonyLib;
using System.Collections.Generic;
using UnityEngine;

namespace KrokV5Optimization;

/// <summary>
/// liquid list foreach boxed an enumerator on every fill and pour.
/// use a counted loop.
/// </summary>
[HarmonyPatch(typeof(WaterContainerItem))]
internal static class FixLiquidWalk
{
	internal static long Hits;

	// this file's counters on the 10s report.
	internal static string Evidence() => "liquidWalk=" + Hits;

	[HarmonyPatch("Start")]
	[HarmonyPrefix]
	static void Start(WaterContainerItem __instance) => LiquidSanitize.Clean(__instance, "WaterContainerItem.Start");

	// false skips the getter. stock foreach on List<LiquidStack> boxed an enumerator.
	[HarmonyPatch("CurrentTotal", MethodType.Getter)]
	[HarmonyPrefix]
	static bool Total(WaterContainerItem __instance, ref float __result)
	{
		LiquidSanitize.Clean(__instance, "FixLiquidWalk.Total");
		float sum = 0f;
		var stack = __instance.stack;
		if (stack == null) {
			__result = 0f;
			return false;
		}
		for (int i = 0; i < stack.Count; i++)
			sum += stack[i].amount;
		__result = sum;
		Hits++;
		return false;
	}

	// false skips HasLiquid. same counted scan.
	[HarmonyPatch(nameof(WaterContainerItem.HasLiquid))]
	[HarmonyPrefix]
	static bool Has(WaterContainerItem __instance, string id, ref bool __result)
	{
		LiquidSanitize.Clean(__instance, "FixLiquidWalk.Has");
		var stack = __instance.stack;
		if (stack == null || !LiquidSanitize.IsKnownId(id)) {
			__result = false;
			return false;
		}
		for (int i = 0; i < stack.Count; i++)
		{
			if (stack[i].liquidId == id)
			{
				__result = true;
				Hits++;
				return false;
			}
		}
		__result = false;
		Hits++;
		return false;
	}

	[HarmonyPatch(nameof(WaterContainerItem.CalculateDrain))]
	[HarmonyPrefix]
	static bool Drain(WaterContainerItem __instance, float amount, ref List<float> __result)
	{
		LiquidSanitize.Clean(__instance, "FixLiquidWalk.Drain");
		var stack = __instance.stack;
		float knownTotal = 0f;
		bool hasUnknown = false;
		foreach (var entry in stack)
		{
			if (LiquidSanitize.IsKnownId(entry.liquidId)) knownTotal += entry.amount;
			else hasUnknown = true;
		}
		if (!hasUnknown) return true;
		float ratio = knownTotal > 0f && LiquidSanitize.IsValidAmount(amount) ? Mathf.Min(1f, amount / knownTotal) : 0f;
		__result = new List<float>(stack.Count);
		foreach (var entry in stack)
			__result.Add(LiquidSanitize.IsKnownId(entry.liquidId) ? entry.amount * ratio : 0f);
		return false;
	}

	// false skips AmountOf. HasLiquid above is already our prefix, so this does not re-enter stock.
	[HarmonyPatch(nameof(WaterContainerItem.AmountOf))]
	[HarmonyPrefix]
	static bool Amount(WaterContainerItem __instance, string liquid, ref float __result)
	{
		if (!__instance.HasLiquid(liquid))
		{
			__result = 0f;
			return false;
		}
		var stack = __instance.stack;
		if (stack == null)
		{
			__result = 0f;
			return false;
		}
		for (int i = 0; i < stack.Count; i++)
		{
			if (stack[i].liquidId == liquid)
			{
				__result = stack[i].amount;
				Hits++;
				return false;
			}
		}
		__result = 0f;
		Hits++;
		return false;
	}

	// false skips AddLiquid. returns how much actually fit, same as stock.
	[HarmonyPatch(nameof(WaterContainerItem.AddLiquid))]
	[HarmonyPrefix]
	static bool Add(WaterContainerItem __instance, string liquidId, float amount, ref float __result)
	{
		// AutoFill passes an empty liquid id for lava. Returning zero leaves the tile intact.
		if (__instance == null || !LiquidSanitize.IsKnownId(liquidId) ||
			!LiquidSanitize.IsValidAmount(amount))
		{
			__result = 0f;
			return false;
		}
		LiquidSanitize.Clean(__instance, "FixLiquidWalk.Add");
		float num = UnityEngine.Mathf.Min(__instance.SpaceLeft, amount);
		if (num <= 0f)
		{
			__result = 0f;
			return false;
		}
		LiquidStack found = null;
		var stack = __instance.stack;
		if (stack == null)
		{
			__result = 0f;
			return false;
		}
		for (int i = 0; i < stack.Count; i++)
		{
			if (stack[i].liquidId == liquidId)
			{
				found = stack[i];
				break;
			}
		}
		if (found != null)
			found.amount += num;
		else
			stack.Add(new LiquidStack(liquidId, num));
		__instance.UpdateCondition();
		__result = num;
		Hits++;
		return false;
	}
}

using System.Collections.Generic;
using HarmonyLib;

namespace Together;

// Display floors condition (89.99% -> "89%"), but recipes compare the exact
// float. A freshly synced item can sit a few 0.0001 below the displayed
// threshold, so the craft panel looks valid and TryMake still rejects it.
// Nudge only candidates that already satisfy every other requirement, and
// restore their real condition immediately after the match.
[HarmonyPatch(typeof(RecipeItem), nameof(RecipeItem.GetMatchingItem))]
internal static class RecipeItem_ConditionTolerance
{
    const float Epsilon = 0.001f;

    static void Prefix(RecipeItem __instance, List<Item> items, List<Item> exclusions,
        out List<(Item item, float condition)> __state)
    {
        __state = null;
        if (__instance == null || __instance.isLiquid || items == null)
            return;

        foreach (Item item in items)
        {
            if (!NeedsTolerance(__instance, item, exclusions))
                continue;
            (__state ??= new List<(Item, float)>()).Add((item, item.condition));
            item.condition = __instance.minimumCondition;
        }
    }

    static void Postfix(List<(Item item, float condition)> __state)
    {
        if (__state == null)
            return;
        foreach (var entry in __state)
        {
            if (entry.item != null)
                entry.item.condition = entry.condition;
        }
    }

    static bool NeedsTolerance(RecipeItem requirement, Item item, List<Item> exclusions)
    {
        if (item == null || item.Stats == null || item.favourited)
            return false;
        if (exclusions != null && exclusions.Contains(item))
            return false;
        if (item.condition >= requirement.minimumCondition ||
            item.condition + Epsilon < requirement.minimumCondition)
            return false;
        if (requirement.noMaxCondition && item.condition >= 0.991f)
            return false;
        if (item.Stats.destroyAtZeroCondition && item.condition <= 0f)
            return false;
        if (item.TryGetComponent<Container>(out var container) && container.itemCount > 0)
            return false;

        if (requirement.specific)
            return item.id == requirement.specificId;
        return Item.GetQualityThatMeetsCriteria(requirement.quality, item.Stats.qualities) != null;
    }
}

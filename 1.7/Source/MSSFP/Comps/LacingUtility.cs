using System.Collections.Generic;
using Verse;

namespace MSSFP.Comps;

/// <summary>
/// Single source of truth for which defs can be laced. Adds CompProperties_Laced
/// to every laceable meal def at startup, including meals from other mods.
/// </summary>
[StaticConstructorOnStartup]
public static class LacingUtility
{
    private static readonly HashSet<ThingDef> LaceableMeals = new();

    static LacingUtility()
    {
        ThingCategoryDef foodMeals = DefDatabase<ThingCategoryDef>.GetNamedSilentFail("FoodMeals");
        if (foodMeals == null)
        {
            Log.Error("[MSSFP] FoodMeals category not found; meal lacing disabled.");
            return;
        }

        foreach (ThingDef def in foodMeals.DescendantThingDefs)
        {
            if (def.IsDrug || !typeof(ThingWithComps).IsAssignableFrom(def.thingClass))
                continue;

            LaceableMeals.Add(def);
            def.comps ??= new List<CompProperties>();
            if (!def.comps.Exists(c => c is CompProperties_Laced))
                def.comps.Add(new CompProperties_Laced());
        }
    }

    public static bool IsLaceableMeal(ThingDef def) => def != null && LaceableMeals.Contains(def);

    /// <summary>Order-insensitive comparison; duplicates count (each is a dose).</summary>
    public static bool SameDrugs(List<ThingDef> a, List<ThingDef> b)
    {
        if (a.Count != b.Count)
            return false;
        if (a.Count == 0)
            return true;

        List<ThingDef> sortedA = SortedCopy(a);
        List<ThingDef> sortedB = SortedCopy(b);
        for (int i = 0; i < sortedA.Count; i++)
        {
            if (sortedA[i] != sortedB[i])
                return false;
        }
        return true;
    }

    private static List<ThingDef> SortedCopy(List<ThingDef> source)
    {
        List<ThingDef> copy = new(source);
        copy.Sort((x, y) => string.CompareOrdinal(x.defName, y.defName));
        return copy;
    }
}

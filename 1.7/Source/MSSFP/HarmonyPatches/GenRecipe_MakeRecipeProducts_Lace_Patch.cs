using System.Collections.Generic;
using HarmonyLib;
using MSSFP.Comps;
using MSSFP.ModExtensions;
using Verse;

namespace MSSFP.HarmonyPatches;

/// <summary>
/// Builds the product of a lace-meal recipe: a copy of the meal ingredient that
/// keeps all of its per-item state (rot, ingredients, food poison, metalhorror,
/// earlier drugs) and gains the drug ingredient. Runs before ConsumeIngredients,
/// so the source meal is still intact. Notify_RecipeProduced is deliberately not
/// called, so lacing adds no second food-poison roll.
/// </summary>
[HarmonyPatch(typeof(GenRecipe), nameof(GenRecipe.MakeRecipeProducts))]
public static class GenRecipe_MakeRecipeProducts_Lace_Patch
{
    [HarmonyPostfix]
    public static void Postfix(ref IEnumerable<Thing> __result, RecipeDef recipeDef, List<Thing> ingredients)
    {
        if (recipeDef == null || !recipeDef.HasModExtension<LaceRecipeExtension>())
            return;
        __result = AppendLacedMeal(__result, recipeDef, ingredients);
    }

    private static IEnumerable<Thing> AppendLacedMeal(IEnumerable<Thing> original, RecipeDef recipeDef, List<Thing> ingredients)
    {
        foreach (Thing thing in original)
            yield return thing;

        Thing meal = ingredients?.Find(t => LacingUtility.IsLaceableMeal(t.def));
        Thing drug = ingredients?.Find(t => t.def.IsDrug);
        if (meal == null || drug == null)
        {
            Log.ErrorOnce(
                $"[MSSFP] {recipeDef.defName}: could not find a laceable meal and a drug among the ingredients; no product made.",
                recipeDef.shortHash ^ 0x1ACE
            );
            yield break;
        }

        Thing product = CopyMeal(meal);
        product.TryGetComp<CompLaced>()?.AddDrug(drug.def);
        yield return product;
    }

    private static Thing CopyMeal(Thing meal)
    {
        Thing product = ThingMaker.MakeThing(meal.def, meal.Stuff);
        product.stackCount = 1;
        if (meal.def.useHitPoints)
            product.HitPoints = meal.HitPoints;

        // Each comp's PostSplitOff copies its own state onto the new piece, exactly
        // as when a stack is split (rot, ingredients, poison, metalhorror, drugs...).
        if (meal is ThingWithComps mealWithComps)
        {
            foreach (ThingComp comp in mealWithComps.AllComps)
                comp.PostSplitOff(product);
        }
        return product;
    }
}

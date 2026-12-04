using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace MSSFP.Comps;

public class CompProperties_Laced : CompProperties
{
    public CompProperties_Laced()
    {
        compClass = typeof(CompLaced);
    }
}

/// <summary>
/// Drugs mixed into a meal. When the meal is eaten, each drug is applied to the
/// eater in the same order vanilla Thing.Ingested uses for a drug taken directly.
/// </summary>
public class CompLaced : ThingComp
{
    private List<ThingDef> drugs = new();

    public IReadOnlyList<ThingDef> Drugs => drugs;

    public bool IsLaced => drugs.Count > 0;

    public void AddDrug(ThingDef drug)
    {
        if (drug != null)
            drugs.Add(drug);
    }

    public override void PostExposeData()
    {
        base.PostExposeData();
        Scribe_Collections.Look(ref drugs, "drugs", LookMode.Def);
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            drugs ??= new List<ThingDef>();
            drugs.RemoveAll(d => d == null);
        }
    }

    public override bool AllowStackWith(Thing other)
    {
        CompLaced otherComp = other.TryGetComp<CompLaced>();
        return otherComp != null && LacingUtility.SameDrugs(drugs, otherComp.drugs);
    }

    public override void PostSplitOff(Thing piece)
    {
        base.PostSplitOff(piece);
        CompLaced pieceComp = piece.TryGetComp<CompLaced>();
        if (pieceComp == null || pieceComp == this)
            return;
        pieceComp.drugs = new List<ThingDef>(drugs);
    }

    public override string TransformLabel(string label)
    {
        return IsLaced ? "MSSFP_LacedLabel".Translate(label, DrugList()) : label;
    }

    public override string CompInspectStringExtra()
    {
        return IsLaced ? "MSSFP_LacedInspect".Translate(DrugList()).Resolve() : null;
    }

    public override void PostIngested(Pawn ingester)
    {
        base.PostIngested(ingester);
        foreach (ThingDef drug in drugs.ToList())
        {
            if (ingester == null || ingester.Dead)
                return;
            ApplyDrug(ingester, drug);
        }
    }

    private string DrugList() => drugs.Select(d => d.label).ToCommaList();

    /// <summary>
    /// Mirrors vanilla Thing.Ingested for a single drug item: comps PrePostIngested
    /// (CompDrug: addiction roll, chemical need), drug desire, hediff and gene
    /// notifications, outcome doers, then comps PostIngested (overdose, history events).
    /// Skips the food-poison roll and carry/destroy handling, which belong to the meal.
    /// </summary>
    private static void ApplyDrug(Pawn ingester, ThingDef drugDef)
    {
        Thing drug = ThingMaker.MakeThing(drugDef);
        ThingWithComps drugWithComps = drug as ThingWithComps;

        if (drugWithComps != null)
        {
            foreach (ThingComp comp in drugWithComps.AllComps)
                comp.PrePostIngested(ingester);
        }

        ingester.needs?.drugsDesire?.Notify_IngestedDrug(drug);

        List<Hediff> hediffs = ingester.health.hediffSet.hediffs.ToList();
        foreach (Hediff hediff in hediffs)
            hediff.Notify_IngestedThing(drug, 1);
        ingester.genes?.Notify_IngestedThing(drug, 1);

        List<IngestionOutcomeDoer> doers = drugDef.ingestible?.outcomeDoers;
        if (doers != null)
        {
            foreach (IngestionOutcomeDoer doer in doers)
                doer.DoIngestionOutcome(ingester, drug, 1);
        }

        if (drugWithComps != null)
        {
            foreach (ThingComp comp in drugWithComps.AllComps)
                comp.PostIngested(ingester);
        }
    }
}

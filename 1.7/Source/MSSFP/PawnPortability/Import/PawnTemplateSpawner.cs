using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MSSFP.PawnPortability.Defs;
using MSSFP.PawnPortability.Settings;
using RimWorld;
using Verse;

namespace MSSFP.PawnPortability.Import
{
    /// <summary>
    /// Creates live Pawns from PawnTemplateDef instances.
    /// Template mode: minimal PawnGenerationRequest + conditional overlay.
    /// </summary>
    internal static class PawnTemplateSpawner
    {
        private static readonly FieldInfo ChildhoodField = typeof(Pawn_StoryTracker).GetField(
            "childhood",
            BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly FieldInfo AdulthoodField = typeof(Pawn_StoryTracker).GetField(
            "adulthood",
            BindingFlags.NonPublic | BindingFlags.Instance);

        private static readonly FieldInfo BirthLastNameField = typeof(Pawn_StoryTracker).GetField(
            "birthLastName",
            BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>
        /// Create a pawn from a PawnTemplateDef without placing on a map.
        /// </summary>
        public static Pawn Create(PawnTemplateDef def, Faction faction = null,
            PawnKindDef kindOverride = null)
        {
            if (def == null)
            {
                ModLog.Error("[PawnPortability] Cannot create pawn: def is null");
                return null;
            }

            try
            {
                bool logging = PawnPortabilitySettings.LoggingEnabled;
                if (logging)
                    ModLog.Log($"[PawnPortability] Creating pawn from def: {def.defName} (mode: {def.mode})");

                // Step 1: Build MINIMAL PawnGenerationRequest
                PawnKindDef kind = kindOverride ?? def.kindDef ?? PawnKindDefOf.Colonist;
                Faction resolvedFaction = faction ?? Faction.OfPlayer;

                float? bioAge = def.age?.biologicalAgeTicks > 0
                    ? (float)(def.age.biologicalAgeTicks / (double)GenDate.TicksPerYear)
                    : null;
                float? chronoAge = def.age?.chronologicalAgeTicks > 0
                    ? (float)(def.age.chronologicalAgeTicks / (double)GenDate.TicksPerYear)
                    : null;

                bool forceNoBackstory = def.story?.childhood != null || def.story?.adulthood != null;

                PawnGenerationRequest request = new PawnGenerationRequest(
                    kind: kind,
                    faction: resolvedFaction,
                    // Never redress an existing world pawn: the overlay below would rewrite
                    // that pawn's identity while its relations and records still point at it.
                    forceGenerateNewPawn: true,
                    fixedGender: def.gender,
                    fixedBiologicalAge: bioAge,
                    fixedChronologicalAge: chronoAge,
                    canGeneratePawnRelations: false,
                    allowFood: false,
                    allowAddictions: false,
                    forceNoBackstory: forceNoBackstory
                );
                // Set body type via property — not available as constructor param
                if (def.story?.bodyType != null)
                    request.ForceBodyType = def.story.bodyType;
                // CRITICAL: Do NOT set ForcedTraits, ForcedXenotype, ForcedEndogenes, ForcedXenogenes

                // Step 2: Generate base pawn
                Pawn pawn = PawnGenerator.GeneratePawn(request);

                if (logging)
                    ModLog.Log($"[PawnPortability] Base pawn generated, applying overlay for {def.defName}");

                // Step 3: Conditional overlay — only for non-null fields
                OverlayName(pawn, def, logging);
                OverlayBackstories(pawn, def, logging);
                OverlayTraits(pawn, def, logging);
                OverlayGenes(pawn, def, logging);
                // After genes: removing the base pawn's xenotype genes (e.g. a raid kind's
                // Yttakin set) re-rolls or clears body and head type.
                OverlayAppearance(pawn, def, logging);
                EnsureBodyType(pawn);
                OverlaySkills(pawn, def, logging);
                OverlayHediffs(pawn, def, logging);
                OverlayEquipment(pawn, def, logging);
                OverlayApparel(pawn, def, logging);
                OverlayInventory(pawn, def, logging);
                OverlayAbilities(pawn, def, logging);
                OverlayStyle(pawn, def, logging);
                OverlayMemories(pawn, def, logging);

                // Step 4: Post-overlay recache
                pawn.Notify_DisabledWorkTypesChanged();
                pawn.skills?.Notify_SkillDisablesChanged();
                pawn.Drawer?.renderer?.SetAllGraphicsDirty();

                // Step 5: Mark as template-derived (name colour, label icon). The name
                // was set before the marker existed, so rebuild its decoration now.
                Hediff_TemplateOrigin.Apply(pawn, def.defName);
                HarmonyPatches.Pawn_Patch.Redecorate(pawn);

                if (logging)
                    ModLog.Log($"[PawnPortability] Pawn {def.defName} created successfully");

                return pawn;
            }
            catch (Exception ex)
            {
                ModLog.Error($"[PawnPortability] Failed to create pawn from def {def.defName}", ex);
                return null;
            }
        }

        /// <summary>
        /// Create and place a pawn on the map.
        /// </summary>
        public static Pawn Spawn(PawnTemplateDef def, IntVec3 position, Map map,
            Faction faction = null, PawnKindDef kindOverride = null)
        {
            Pawn pawn = Create(def, faction, kindOverride);
            if (pawn == null) return null;

            try
            {
                GenSpawn.Spawn(pawn, position, map);
                return pawn;
            }
            catch (Exception ex)
            {
                ModLog.Error($"[PawnPortability] Failed to spawn pawn {def.defName} at {position}", ex);
                return null;
            }
        }

        /// <summary>
        /// Overlay a template onto a pawn that already exists, in place. Used to carry a
        /// pawn's later state back into an earlier save of the same game. Keeps the pawn's
        /// identity and everything that points at it: ThingID, name, faction, relations,
        /// ideoligion, bed and throne ownership. Does not add the template-origin marker.
        /// </summary>
        public static bool ApplyTo(Pawn pawn, PawnTemplateDef def)
        {
            if (pawn == null || def == null)
            {
                ModLog.Error("[PawnPortability] Cannot apply template: pawn or def is null");
                return false;
            }

            try
            {
                bool logging = PawnPortabilitySettings.LoggingEnabled;
                if (logging)
                    ModLog.Log($"[PawnPortability] Applying {def.defName} onto existing pawn {pawn.LabelShort}");

                OverlayAge(pawn, def, logging);
                OverlayBackstories(pawn, def, logging);
                // Genes before traits: gene-forced traits return with their genes, and
                // removing one of those traits would also remove its gene.
                OverlayGenes(pawn, def, logging);
                ReplaceNonGeneTraits(pawn, def, logging);
                OverlayAppearance(pawn, def, logging);
                EnsureBodyType(pawn);
                OverlaySkills(pawn, def, logging);
                OverlayHediffs(pawn, def, logging);
                OverlayEquipment(pawn, def, logging);
                OverlayApparel(pawn, def, logging);
                OverlayInventory(pawn, def, logging);
                OverlayAbilities(pawn, def, logging);
                OverlayStyle(pawn, def, logging);
                OverlayMemories(pawn, def, logging);

                pawn.Notify_DisabledWorkTypesChanged();
                pawn.skills?.Notify_SkillDisablesChanged();
                pawn.Drawer?.renderer?.SetAllGraphicsDirty();

                if (logging)
                    ModLog.Log($"[PawnPortability] Applied {def.defName} onto {pawn.LabelShort}");

                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error($"[PawnPortability] Failed to apply template {def.defName} onto {pawn.LabelShort}", ex);
                return false;
            }
        }

        // ── Overlay Steps ──────────────────────────────────────────────────

        // Age, for an existing pawn. The exporter omits chronological age when it
        // equals biological age, so a missing value means "same as biological".
        private static void OverlayAge(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.age == null || pawn.ageTracker == null || def.age.biologicalAgeTicks <= 0) return;

            pawn.ageTracker.AgeBiologicalTicks = def.age.biologicalAgeTicks;
            pawn.ageTracker.AgeChronologicalTicks = def.age.chronologicalAgeTicks > 0
                ? def.age.chronologicalAgeTicks
                : def.age.biologicalAgeTicks;

            if (logging)
                ModLog.Log($"[PawnPortability] Set age: {pawn.ageTracker.AgeBiologicalYears} biological");
        }

        // Traits, for an existing pawn. RemoveTrait (not a raw list Clear) so trait-granted
        // abilities are removed. Gene-sourced traits are left to OverlayGenes, and a
        // template trait the pawn already has (from a gene) is not added twice.
        private static void ReplaceNonGeneTraits(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.story?.traits == null || pawn.story?.traits == null) return;

            foreach (Trait trait in pawn.story.traits.allTraits.Where(t => t.sourceGene == null).ToList())
                pawn.story.traits.RemoveTrait(trait);

            foreach (PawnTraitEntry entry in def.story.traits)
            {
                if (entry.def == null || pawn.story.traits.HasTrait(entry.def, entry.degree)) continue;
                pawn.story.traits.GainTrait(new Trait(entry.def, entry.degree));
                if (logging)
                    ModLog.Log($"[PawnPortability] Added trait: {entry.def.defName} (degree {entry.degree})");
            }
        }

        // a. Name
        private static void OverlayName(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.name == null) return;

            pawn.Name = new NameTriple(
                def.name.first ?? "",
                def.name.nick ?? def.name.first ?? "",
                def.name.last ?? "");

            if (logging)
                ModLog.Log($"[PawnPortability] Set name: {pawn.Name}");
        }

        // b. Backstories
        private static void OverlayBackstories(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.story == null) return;

            if (def.story.childhood != null && ChildhoodField != null)
            {
                ChildhoodField.SetValue(pawn.story, def.story.childhood);
                if (logging)
                    ModLog.Log($"[PawnPortability] Set childhood: {def.story.childhood.defName}");
            }

            if (def.story.adulthood != null && AdulthoodField != null)
            {
                AdulthoodField.SetValue(pawn.story, def.story.adulthood);
                if (logging)
                    ModLog.Log($"[PawnPortability] Set adulthood: {def.story.adulthood.defName}");
            }

            if (!string.IsNullOrEmpty(def.story.birthLastName) && BirthLastNameField != null)
            {
                BirthLastNameField.SetValue(pawn.story, def.story.birthLastName);
                if (logging)
                    ModLog.Log($"[PawnPortability] Set birthLastName: {def.story.birthLastName}");
            }
        }

        // A null body type makes PawnRenderer throw every frame. Gene swaps can leave
        // it null when the template doesn't specify one.
        private static void EnsureBodyType(Pawn pawn)
        {
            if (pawn.story == null || pawn.story.bodyType != null) return;

            pawn.story.bodyType = pawn.gender == Gender.Female ? BodyTypeDefOf.Female : BodyTypeDefOf.Male;
            ModLog.Warn($"[PawnPortability] {pawn.LabelShort}: body type was null after overlay, defaulted to {pawn.story.bodyType.defName}");
        }

        // c. Appearance
        private static void OverlayAppearance(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.story == null) return;

            if (def.story.bodyType != null)
                pawn.story.bodyType = def.story.bodyType;

            if (def.story.headType != null)
                pawn.story.headType = def.story.headType;

            if (def.story.hairDef != null)
                pawn.story.hairDef = def.story.hairDef;

            if (def.story.hairColor != default)
                pawn.story.HairColor = def.story.hairColor;

            if (def.story.skinColorOverride.HasValue)
                pawn.story.skinColorOverride = def.story.skinColorOverride;

            if (def.story.furDef != null)
                pawn.story.furDef = def.story.furDef;

            if (def.story.favoriteColor != null)
                pawn.story.favoriteColor = def.story.favoriteColor;

            if (logging)
                ModLog.Log("[PawnPortability] Applied appearance overlay");
        }

        // d. Traits — clear ALL then set
        private static void OverlayTraits(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.story?.traits == null) return;

            pawn.story.traits.allTraits.Clear();
            foreach (PawnTraitEntry entry in def.story.traits)
            {
                if (entry.def == null) continue;
                pawn.story.traits.GainTrait(new Trait(entry.def, entry.degree));
                if (logging)
                    ModLog.Log($"[PawnPortability] Added trait: {entry.def.defName} (degree {entry.degree})");
            }
        }

        // e. Genes — clear ALL then set
        private static void OverlayGenes(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.genes == null || pawn.genes == null) return;

            // Use RemoveGene (not a raw list Clear) so PostRemove runs for each gene,
            // cleaning up any hediffs/abilities/stat effects it granted.
            foreach (Gene gene in pawn.genes.Endogenes.ToList())
                pawn.genes.RemoveGene(gene);
            foreach (Gene gene in pawn.genes.Xenogenes.ToList())
                pawn.genes.RemoveGene(gene);

            if (def.genes.xenotype != null)
            {
                pawn.genes.SetXenotype(def.genes.xenotype);
                if (logging)
                    ModLog.Log($"[PawnPortability] Set xenotype: {def.genes.xenotype.defName}");
            }

            if (def.genes.endogenes != null)
            {
                foreach (GeneDef gene in def.genes.endogenes)
                {
                    if (gene == null) continue;
                    pawn.genes.AddGene(gene, xenogene: false);
                    if (logging)
                        ModLog.Log($"[PawnPortability] Added endogene: {gene.defName}");
                }
            }

            if (def.genes.xenogenes != null)
            {
                foreach (GeneDef gene in def.genes.xenogenes)
                {
                    if (gene == null) continue;
                    pawn.genes.AddGene(gene, xenogene: true);
                    if (logging)
                        ModLog.Log($"[PawnPortability] Added xenogene: {gene.defName}");
                }
            }

            // Last: SetXenotype above resets the custom name and icon.
            if (!def.genes.xenotypeName.NullOrEmpty())
                pawn.genes.xenotypeName = def.genes.xenotypeName;
            if (def.genes.iconDef != null)
                pawn.genes.iconDef = def.genes.iconDef;
            pawn.genes.hybrid = def.genes.hybrid;
        }

        // f. Skills — set only specified skills
        private static void OverlaySkills(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.skills == null || pawn.skills == null) return;

            foreach (PawnSkillEntry entry in def.skills)
            {
                if (entry.def == null) continue;
                SkillRecord rec = pawn.skills.GetSkill(entry.def);
                if (rec == null) continue;

                rec.levelInt = Math.Max(0, entry.level);
                rec.passion = entry.passion;
                if (logging)
                    ModLog.Log($"[PawnPortability] Set skill {entry.def.defName}: level {entry.level}, passion {entry.passion}");
            }
        }

        // g. Hediffs — clear non-gene hediffs, then add from template
        private static void OverlayHediffs(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.hediffs == null) return;

            // Clear ALL hediffs (removes PawnGenerator's random age injuries, scars, etc.)
            // Gene-sourced hediffs will be re-established by the gene tracker as needed.
            List<Hediff> toRemove = pawn.health.hediffSet.hediffs.ToList();
            foreach (Hediff hediff in toRemove)
            {
                pawn.health.RemoveHediff(hediff);
            }

            foreach (PawnHediffEntry entry in def.hediffs)
            {
                if (entry.def == null) continue;
                try
                {
                    BodyPartRecord bodyPart = FindBodyPart(pawn, entry);
                    Hediff hediff = HediffMaker.MakeHediff(entry.def, pawn, bodyPart);
                    if (entry.severity >= 0)
                        hediff.Severity = entry.severity;
                    // Levelled hediffs (psylink) keep their level in a field and overwrite
                    // severity from it every tick, so set the level before adding.
                    if (hediff is Hediff_Level leveled && entry.severity >= 1f)
                        leveled.level = (int)Math.Round(entry.severity);
                    if (hediff is Hediff_Psylink psylink)
                        psylink.suppressPostAddLetter = true;

                    pawn.health.AddHediff(hediff, bodyPart);
                    if (logging)
                        ModLog.Log(
                            $"[PawnPortability] Added hediff: {entry.def.defName}" +
                            (bodyPart != null ? $" on {bodyPart.Label}" : " (whole body)"));
                }
                catch (Exception ex)
                {
                    ModLog.Warn(
                        $"[PawnPortability] Failed to add hediff {entry.def.defName}: {ex.Message}");
                }
            }
        }

        // h. Equipment — destroy all then set
        private static void OverlayEquipment(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.equipment == null || pawn.equipment == null) return;

            pawn.equipment.DestroyAllEquipment();
            foreach (PawnItemEntry entry in def.equipment)
            {
                Thing thing = CreateThing(entry, logging);
                if (thing is ThingWithComps twc)
                    pawn.equipment.AddEquipment(twc);
            }
        }

        // i. Apparel — destroy all then set
        private static void OverlayApparel(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.apparel == null || pawn.apparel == null) return;

            pawn.apparel.DestroyAll();
            foreach (PawnItemEntry entry in def.apparel)
            {
                Thing thing = CreateThing(entry, logging);
                if (thing is Apparel apparelItem)
                    pawn.apparel.Wear(apparelItem, dropReplacedApparel: false);
            }
        }

        // i2. Inventory — destroy all then set. Files without an inventory list leave it alone.
        private static void OverlayInventory(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.inventory == null || pawn.inventory == null) return;

            pawn.inventory.innerContainer.ClearAndDestroyContents();
            foreach (PawnItemEntry entry in def.inventory)
            {
                Thing thing = CreateThing(entry, logging);
                if (thing != null && !pawn.inventory.innerContainer.TryAdd(thing))
                {
                    ModLog.Warn($"[PawnPortability] Could not add {thing.LabelShort} to {pawn.LabelShort}'s inventory");
                    thing.Destroy();
                }
            }
        }

        // j. Abilities — add on top (keep gene-sourced)
        private static void OverlayAbilities(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.abilities == null || pawn.abilities == null) return;

            foreach (AbilityDef abilityDef in def.abilities)
            {
                if (abilityDef == null) continue;
                pawn.abilities.GainAbility(abilityDef);
                if (logging)
                    ModLog.Log($"[PawnPortability] Added ability: {abilityDef.defName}");
            }

            // A snapshot's psycasts are exact: drop the random one a psylink grants on add,
            // and any the pawn had that the snapshot does not.
            if (def.mode != PawnTemplateMode.Snapshot) return;
            HashSet<AbilityDef> wanted = new HashSet<AbilityDef>(def.abilities.Where(a => a != null));
            foreach (Ability extra in pawn.abilities.abilities.Where(a => a.def.IsPsycast && !wanted.Contains(a.def)).ToList())
            {
                pawn.abilities.RemoveAbility(extra.def);
                if (logging)
                    ModLog.Log($"[PawnPortability] Removed psycast not in snapshot: {extra.def.defName}");
            }
        }

        // l. Memories (Snapshot) — clear, then restore each stored memory as it was. Added
        // straight to the list: TryGainMemory would merge stacks and fire follow-on thoughts.
        private static void OverlayMemories(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.mode != PawnTemplateMode.Snapshot || def.permanentMemories == null) return;
            MemoryThoughtHandler handler = pawn.needs?.mood?.thoughts?.memories;
            if (handler == null) return;

            handler.Memories.Clear();
            Dictionary<string, Pawn> pawnsById = null;
            foreach (PawnMemoryEntry entry in def.permanentMemories)
            {
                if (entry.def == null) continue;

                Pawn other = null;
                if (!entry.otherPawnId.NullOrEmpty())
                {
                    pawnsById ??= PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead
                        .GroupBy(p => p.ThingID)
                        .ToDictionary(g => g.Key, g => g.First());
                    if (!pawnsById.TryGetValue(entry.otherPawnId, out other))
                    {
                        if (logging)
                            ModLog.Log($"[PawnPortability] Skipped memory {entry.def.defName}: pawn {entry.otherPawnId} not found");
                        continue;
                    }
                }

                Thought_Memory memory = ThoughtMaker.MakeThought(entry.def, entry.stage);
                memory.pawn = pawn;
                memory.otherPawn = other;
                memory.age = entry.age;
                memory.moodPowerFactor = entry.moodPowerFactor;
                if (memory is Thought_MemorySocial social)
                    social.opinionOffset = entry.opinionOffset;
                handler.Memories.Add(memory);
            }

            if (logging)
                ModLog.Log($"[PawnPortability] Restored {handler.Memories.Count} memories for {pawn.LabelShort}");
        }

        // k. Style
        private static void OverlayStyle(Pawn pawn, PawnTemplateDef def, bool logging)
        {
            if (def.style == null || pawn.style == null) return;

            if (def.style.beardDef != null)
                pawn.style.beardDef = def.style.beardDef;

            if (def.style.faceTattoo != null)
                pawn.style.FaceTattoo = def.style.faceTattoo;

            if (def.style.bodyTattoo != null)
                pawn.style.BodyTattoo = def.style.bodyTattoo;

            if (logging)
                ModLog.Log("[PawnPortability] Applied style overlay");
        }

        // ── Helpers ────────────────────────────────────────────────────────

        private static BodyPartRecord FindBodyPart(Pawn pawn, PawnHediffEntry entry)
        {
            if (entry.bodyPart == null) return null;

            List<BodyPartRecord> parts = pawn.RaceProps.body.AllParts
                .Where(p => p.def == entry.bodyPart)
                .ToList();

            if (parts.Count == 0) return null;
            if (parts.Count == 1) return parts[0];

            // Disambiguate by label
            if (!string.IsNullOrEmpty(entry.bodyPartLabel))
            {
                BodyPartRecord labeled = parts.FirstOrDefault(
                    p => p.Label.EqualsIgnoreCase(entry.bodyPartLabel));
                if (labeled != null) return labeled;

                if (PawnPortabilitySettings.LoggingEnabled)
                    ModLog.Warn(
                        $"[PawnPortability] Body part label '{entry.bodyPartLabel}' not found for " +
                        $"{entry.bodyPart.defName}, using first match");
            }

            return parts[0];
        }

        private static Thing CreateThing(PawnItemEntry entry, bool logging)
        {
            if (entry.def == null) return null;

            try
            {
                Thing thing = ThingMaker.MakeThing(entry.def, entry.stuff);

                if (thing.TryGetComp<CompQuality>() is CompQuality qualityComp)
                    qualityComp.SetQuality(entry.quality, ArtGenerationContext.Outsider);

                if (entry.hitPoints > 0)
                    thing.HitPoints = entry.hitPoints;
                else
                    thing.HitPoints = thing.MaxHitPoints;

                if (entry.stackCount > 1)
                    thing.stackCount = entry.stackCount;

                ApplyAppearance(thing, entry);

                if (logging)
                    ModLog.Log(
                        $"[PawnPortability] Created thing: {entry.def.defName}" +
                        (entry.stuff != null ? $" ({entry.stuff.defName})" : "") +
                        $" quality={entry.quality}");

                return thing;
            }
            catch (Exception ex)
            {
                ModLog.Warn($"[PawnPortability] Failed to create thing {entry.def.defName}: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// Restores the Ideology style and dye colour. Setting the precept can pick its own
        /// style, so the stored style is set after it. Older files have none of these fields.
        /// </summary>
        private static void ApplyAppearance(Thing thing, PawnItemEntry entry)
        {
            if (thing.TryGetComp<CompStyleable>() != null)
            {
                Precept_ThingStyle precept = FindStylePrecept(entry.stylePreceptId, entry.stylePreceptLabel);
                if (precept != null)
                    thing.StyleSourcePrecept = precept;
                if (entry.styleDef != null)
                    thing.StyleDef = entry.styleDef;
            }

            if (entry.drawColor.HasValue && thing.TryGetComp<CompColorable>() != null)
                thing.SetColor(entry.drawColor.Value);
        }

        /// <summary>Null when the precept is not in this game: the style alone still applies.</summary>
        private static Precept_ThingStyle FindStylePrecept(int id, string label)
        {
            if (id < 0 || label.NullOrEmpty() || Find.IdeoManager == null) return null;

            foreach (Ideo ideo in Find.IdeoManager.IdeosListForReading)
            foreach (Precept precept in ideo.PreceptsListForReading)
                if (precept.Id == id && precept is Precept_ThingStyle style && style.Label == label)
                    return style;
            return null;
        }
    }
}

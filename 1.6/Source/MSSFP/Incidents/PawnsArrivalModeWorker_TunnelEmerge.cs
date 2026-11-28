using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace MSSFP.Incidents;

/// <summary>
/// Raiders dig up out of the ground near the colony, like an infestation.
/// Each pawn waits in a vanilla PawnGroundSpawner, which gives the player a
/// warning delay before they emerge. Spawn cells never hold a building, so
/// walls and furniture are not destroyed. Raiders only dig up under overhead
/// mountain (thick rock roof); with no such cell the mode cannot be used, so
/// the storyteller picks another raid strategy.
/// </summary>
public class PawnsArrivalModeWorker_TunnelEmerge : PawnsArrivalModeWorker
{
    private const float SpawnRadius = 6f;

    private const int MinSpawnCells = 4;

    private const int MaxCenterTries = 30;

    private const int NoHomeAreaRadius = 20;

    private static readonly IntRange EmergeDelayTicks = new(600, 1200);

    public override bool CanUseWith(IncidentParms parms) =>
        base.CanUseWith(parms) && parms.target is Map map && TryFindSpawnCenter(map, out _);

    public override void Arrive(List<Pawn> pawns, IncidentParms parms)
    {
        if (pawns.NullOrEmpty())
            return;

        Map map = (Map)parms.target;
        List<IntVec3> cells = SpawnCellsAround(parms.spawnCenter, map);
        if (cells.Empty())
            cells.Add(parms.spawnCenter);

        cells.Shuffle();
        for (int i = 0; i < pawns.Count; i++)
        {
            PawnGroundSpawner spawner = (PawnGroundSpawner)
                ThingMaker.MakeThing(ThingDefOf.PawnGroundSpawner);
            spawner.Init(pawns[i], EmergeDelayTicks);
            GenSpawn.Spawn(spawner, cells[i % cells.Count], map);
        }
    }

    public override bool TryResolveRaidSpawnCenter(IncidentParms parms)
    {
        Map map = (Map)parms.target;
        if (parms.spawnCenter.IsValid && IsValidSpawnCell(parms.spawnCenter, map))
            return true;

        if (!TryFindSpawnCenter(map, out IntVec3 center))
            return false;

        parms.spawnCenter = center;
        return true;
    }

    private static bool TryFindSpawnCenter(Map map, out IntVec3 center)
    {
        center = IntVec3.Invalid;
        List<IntVec3> homeCells = map
            .areaManager.Home.ActiveCells.Where(c => IsValidCenter(c, map))
            .ToList();

        for (int i = 0; i < MaxCenterTries; i++)
        {
            IntVec3 candidate;
            if (homeCells.Any())
                candidate = homeCells.RandomElement();
            else if (!TryFindCellNearColonist(map, out candidate))
                return false;

            if (SpawnCellsAround(candidate, map).Count >= MinSpawnCells)
            {
                center = candidate;
                return true;
            }
        }

        return false;
    }

    // No Home area yet: dig up near a colonist instead of a random map cell.
    private static bool TryFindCellNearColonist(Map map, out IntVec3 cell)
    {
        cell = IntVec3.Invalid;
        if (!map.mapPawns.FreeColonistsSpawned.TryRandomElement(out Pawn colonist))
            return CellFinder.TryFindRandomCell(map, c => IsValidCenter(c, map), out cell);

        return CellFinder.TryFindRandomCellNear(
            colonist.Position,
            map,
            NoHomeAreaRadius,
            c => IsValidCenter(c, map),
            out cell
        );
    }

    private static bool IsValidCenter(IntVec3 cell, Map map) =>
        IsValidSpawnCell(cell, map) && map.reachability.CanReachColony(cell);

    private static bool IsValidSpawnCell(IntVec3 cell, Map map) =>
        cell.InBounds(map)
        && cell.Standable(map)
        && !cell.Fogged(map)
        && cell.GetFirstBuilding(map) == null
        && !cell.GetTerrain(map).IsWater
        && IsUnderMountain(cell, map);

    private static bool IsUnderMountain(IntVec3 cell, Map map) =>
        cell.GetRoof(map) is { isThickRoof: true };

    private static List<IntVec3> SpawnCellsAround(IntVec3 center, Map map)
    {
        List<IntVec3> cells = new();
        if (!center.IsValid || !center.InBounds(map))
            return cells;

        map.floodFiller.FloodFill(
            center,
            c => c.InHorDistOf(center, SpawnRadius) && c.Walkable(map),
            c =>
            {
                if (IsValidSpawnCell(c, map))
                    cells.Add(c);
            }
        );
        return cells;
    }
}

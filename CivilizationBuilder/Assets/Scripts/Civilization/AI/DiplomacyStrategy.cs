using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Scoring logic for war decisions. Called by CivAI (and GodPowerSystem for Incite War) — no
// state, purely functional.
public static class DiplomacyStrategy
{
    private static readonly Vector2Int[] Cardinals =
    {
        Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
    };

    // Returns the weakest neighbour worth attacking, or null if conditions aren't met.
    // Land neighbours always count. A kingdom with a working harbour also considers its sea
    // neighbours (FindSeaNeighbourIds). warSystem vetoes any it won't allow a war with (truce,
    // no route, …). boatSystem may be null (no naval system): land neighbours only.
    public static Civilization EvaluateWarDeclaration(
        Civilization aggressor,
        IReadOnlyList<Civilization> allCivs,
        WorldMap worldMap,
        float warRatio,
        WarSystem warSystem,
        BoatSystem boatSystem = null) // `= null` keeps calls without it compiling
    {
        // Don't open a second front — fight one war at a time
        if (aggressor.AtWarWith.Count > 0) return null;

        var candidateIds = FindNeighboringCivIds(aggressor, worldMap);
        // CivAI passes a real null when there is no BoatSystem, so this check is unambiguous
        if (boatSystem != null && boatSystem.HasUsableHarbour(aggressor.Id))
            AddSeaNeighbourIds(aggressor, allCivs, boatSystem, candidateIds);

        Civilization best      = null;
        float         bestRatio = warRatio; // must exceed this threshold to declare

        foreach (var id in candidateIds)
        {
            var neighbor = allCivs.FirstOrDefault(c => c.Id == id);
            if (neighbor == null || neighbor.IsCollapsed) continue;
            if (!warSystem.CanDeclareWar(aggressor, neighbor)) continue;

            float ratio = aggressor.MilitaryStrength / Mathf.Max(1f, neighbor.MilitaryStrength);
            if (ratio > bestRatio)
            {
                bestRatio = ratio;
                best      = neighbor;
            }
        }
        return best;
    }

    // Returns all civ IDs whose territory directly borders the given civ's territory.
    public static HashSet<int> FindNeighboringCivIds(Civilization civ, WorldMap worldMap)
    {
        var ids = new HashSet<int>();
        foreach (var pos in civ.Territory)
        foreach (var dir in Cardinals)
        {
            int owner = worldMap.GetTile(pos + dir)?.OwnerCivId ?? -1;
            if (owner >= 0 && owner != civ.Id) ids.Add(owner);
        }
        return ids;
    }

    // Kingdoms that civ's working harbours can reach by sea (a living city on a landmass their
    // sea touches), other than its land neighbours.
    public static HashSet<int> FindSeaNeighbourIds(Civilization civ, IReadOnlyList<Civilization> allCivs,
                                                   WorldMap worldMap, BoatSystem boatSystem)
    {
        var land   = FindNeighboringCivIds(civ, worldMap);
        var result = new HashSet<int>();
        for (int i = 0; i < allCivs.Count; i++)
        {
            var other = allCivs[i];
            if (other.IsCollapsed || other.Id == civ.Id || land.Contains(other.Id)) continue;
            if (boatSystem.CanReachBySea(civ.Id, other.Id)) result.Add(other.Id);
        }
        return result;
    }

    // Adds civ's sea neighbours to `ids`, skipping any already in it (its land neighbours)
    private static void AddSeaNeighbourIds(Civilization civ, IReadOnlyList<Civilization> allCivs,
                                           BoatSystem boatSystem, HashSet<int> ids)
    {
        for (int i = 0; i < allCivs.Count; i++)
        {
            var other = allCivs[i];
            if (other.IsCollapsed || other.Id == civ.Id || ids.Contains(other.Id)) continue;
            if (boatSystem.CanReachBySea(civ.Id, other.Id)) ids.Add(other.Id);
        }
    }

    // For Incite War: kingdoms with a living city on a landmass that shares a sea with a
    // landmass holding one of civ's cities (PathSystem.CanSail), whether or not either kingdom
    // has a harbour yet (the war is forced; the AI then builds one). Skips ids in `exclude`.
    // Allocates, but only runs when the player uses the power.
    public static List<int> FindSeaReachableCivIds(Civilization civ, IReadOnlyList<Civilization> allCivs,
                                                   CitySystem citySystem, PathSystem pathSystem,
                                                   HashSet<int> exclude)
    {
        var result = new List<int>();
        var cities = citySystem.Cities;

        // The landmasses civ has a city on
        var ownLands = new HashSet<int>();
        for (int i = 0; i < cities.Count; i++)
            if (!cities[i].IsDestroyed && cities[i].CivId == civ.Id)
                ownLands.Add(pathSystem.GetLandmass(cities[i].Tile));

        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId == civ.Id || result.Contains(city.CivId)) continue;
            if (exclude != null && exclude.Contains(city.CivId)) continue;
            var other = city.CivId >= 0 && city.CivId < allCivs.Count ? allCivs[city.CivId] : null; // civ ids are list indices
            if (other == null || other.IsCollapsed) continue;

            int theirLand = pathSystem.GetLandmass(city.Tile);
            foreach (int land in ownLands)
            {
                if (!pathSystem.CanSail(land, theirLand)) continue;
                result.Add(city.CivId);
                break;
            }
        }
        return result;
    }
}

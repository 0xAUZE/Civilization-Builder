using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Scoring logic for war decisions. Called by CivAI — no state, purely functional.
public static class DiplomacyStrategy
{
    private static readonly Vector2Int[] Cardinals =
    {
        Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
    };

    // Returns the weakest bordering civ worth attacking, or null if conditions aren't met.
    // Only considers land-bordering civs — island separation makes war pointless anyway.
    // warSystem vetoes any neighbour it won't allow a war with (truce, no land route, …).
    public static Civilization EvaluateWarDeclaration(
        Civilization aggressor,
        IReadOnlyList<Civilization> allCivs,
        WorldMap worldMap,
        float warRatio,
        WarSystem warSystem)
    {
        // Don't open a second front — fight one war at a time
        if (aggressor.AtWarWith.Count > 0) return null;

        var neighborIds = FindNeighboringCivIds(aggressor, worldMap);

        Civilization best      = null;
        float         bestRatio = warRatio; // must exceed this threshold to declare

        foreach (var id in neighborIds)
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
}

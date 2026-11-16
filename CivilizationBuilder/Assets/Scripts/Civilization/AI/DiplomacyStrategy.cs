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
    public static Civilization EvaluateWarDeclaration(
        Civilization aggressor,
        IReadOnlyList<Civilization> allCivs,
        WorldMap worldMap,
        float warRatio)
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

            float ratio = aggressor.MilitaryStrength / Mathf.Max(1f, neighbor.MilitaryStrength);
            if (ratio > bestRatio)
            {
                bestRatio = ratio;
                best      = neighbor;
            }
        }
        return best;
    }

    // Returns a random enemy tile adjacent to the attacker's territory.
    // Random selection means attacks probe different parts of the border each tick.
    public static Vector2Int? PickAttackTarget(Civilization attacker, Civilization defender,
                                               WorldMap worldMap)
    {
        var targets = new List<Vector2Int>();

        foreach (var pos in attacker.Territory)
        foreach (var dir in Cardinals)
        {
            var n = pos + dir;
            if (worldMap.GetTile(n)?.OwnerCivId == defender.Id)
                targets.Add(n);
        }

        if (targets.Count == 0) return null;
        return targets[Random.Range(0, targets.Count)];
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

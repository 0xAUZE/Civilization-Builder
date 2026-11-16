using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Scores unclaimed border tiles and picks the best expansion candidate for a civ.
// Called by CivAI each tick — no state, purely a scoring function.
public static class ExpansionStrategy
{
    // Returns the highest-scoring unclaimed passable tile adjacent to civ territory,
    // or null if the civ is fully surrounded or on a maxed-out island.
    public static Vector2Int? BestTarget(Civilization civ, WorldMap worldMap)
    {
        var candidates = new HashSet<Vector2Int>();

        foreach (var pos in civ.Territory)
        {
            foreach (var candidate in worldMap.GetExpansionCandidates(pos))
                candidates.Add(candidate);
        }

        if (candidates.Count == 0) return null;

        return candidates
            .OrderByDescending(p => Score(p, worldMap))
            .First();
    }

    private static float Score(Vector2Int pos, WorldMap worldMap)
    {
        var data = worldMap.GetTile(pos)?.Data;
        if (data == null) return 0f;

        // Food weighted 2× — it drives population growth and prevents famine collapse
        return data.FoodYield * 2f
             + data.GoldYield
             + data.ProductionYield
             + data.ScienceYield;
    }
}

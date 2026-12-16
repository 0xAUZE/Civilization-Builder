using System.Collections.Generic;
using UnityEngine;

// Scores unclaimed border tiles and picks the best expansion candidate for a civ.
// Called by CivAI each tick — no state, purely a scoring function.
public static class ExpansionStrategy
{
    // Returns the highest-scoring unclaimed passable tile adjacent to civ territory,
    // or null if the civ is fully surrounded or on a maxed-out island.
    // `out _` throws the score away: this overload keeps older callers compiling.
    public static Vector2Int? BestTarget(Civilization civ, WorldMap worldMap) =>
        BestTarget(civ, worldMap, out _);

    // Same, and also reports the winning tile's score (0 when there is no candidate), which
    // NavalStrategy.IsCrowded uses to tell "only poor land left" from "good land left".
    public static Vector2Int? BestTarget(Civilization civ, WorldMap worldMap, out float bestScore)
    {
        bestScore = 0f;
        var candidates = new HashSet<Vector2Int>();

        foreach (var pos in civ.Territory)
        {
            foreach (var candidate in worldMap.GetExpansionCandidates(pos))
                candidates.Add(candidate);
        }

        if (candidates.Count == 0) return null;

        // A plain loop instead of LINQ's OrderByDescending().First(): same pick (the first
        // candidate with the top score, thanks to the strict `>`), and the score comes out too
        Vector2Int best  = default;
        bool       found = false;
        foreach (var p in candidates)
        {
            float score = Score(p, worldMap);
            if (found && score <= bestScore) continue;
            bestScore = score;
            best      = p;
            found     = true;
        }
        return best;
    }

    // How much a kingdom wants a tile of this terrain. Public so NavalStrategy scores colony
    // sites the same way. Food weighted 2× — it drives population growth and prevents famine collapse.
    public static float TileScore(TerrainData data)
    {
        if (data == null) return 0f;
        return data.FoodYield * 2f
             + data.GoldYield
             + data.ProductionYield
             + data.ScienceYield;
    }

    // `?.` is safe here: TileInfo is a plain C# class, not a UnityEngine.Object
    private static float Score(Vector2Int pos, WorldMap worldMap) =>
        TileScore(worldMap.GetTile(pos)?.Data);
}

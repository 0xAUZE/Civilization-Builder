using System.Collections.Generic;
using UnityEngine;

// Finds lower ground for a kingdom stranded on a foodless mountain.
// Called by CivAI — no state, purely a search function (same style as ExpansionStrategy).
public static class RelocationStrategy
{
    // Cardinal (4-way) steps — matches how civs expand
    private static readonly Vector2Int[] Dirs =
    {
        Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
    };

    // True when the capital sits on impassable terrain (a mountain) and no owned tile grows
    // any food. Reads the tiles directly rather than civ.FoodIncome, which is still 0 for a
    // brand-new civ until its first resource tick.
    public static bool IsStranded(Civilization civ, WorldMap worldMap)
    {
        var capitalData = worldMap.GetTile(civ.Capital)?.Data; // `?.` is safe: TileInfo is a plain C# class
        if (capitalData == null || capitalData.IsPassable) return false;

        foreach (var pos in civ.Territory)
        {
            var data = worldMap.GetTile(pos)?.Data;
            if (data != null && data.FoodYield > 0f) return false;
        }
        return true;
    }

    // Breadth-first search outward from the capital over land tiles on the same island
    // (walking over mountains too). Returns the nearest tile, by walking steps, that is
    // passable, unclaimed and grows food — or null if none lies within maxSteps.
    public static Vector2Int? FindSite(Civilization civ, WorldMap worldMap, int maxSteps)
    {
        var start     = civ.Capital;
        var startTile = worldMap.GetTile(start);
        if (startTile == null || startTile.Data == null) return null;
        int islandId = startTile.IslandId;

        // Queue = first-in first-out, which is what makes this breadth-first: every tile
        // 1 step away is checked before any tile 2 steps away, so the first hit is nearest.
        var queue   = new Queue<Vector2Int>();
        var steps   = new Dictionary<Vector2Int, int>(); // also serves as the "visited" set
        queue.Enqueue(start);
        steps[start] = 0;

        while (queue.Count > 0)
        {
            var pos  = queue.Dequeue();
            var tile = worldMap.GetTile(pos);

            // The start tile is the mountain capital itself, so it never qualifies
            if (pos != start && IsGoodSite(tile)) return pos;

            int dist = steps[pos];
            if (dist >= maxSteps) continue; // search radius reached — don't expand further

            foreach (var dir in Dirs)
            {
                var next = pos + dir;
                if (!worldMap.IsInBounds(next) || steps.ContainsKey(next)) continue;

                var nextTile = worldMap.GetTile(next);
                // Walk over any land (mountains included) but never off this island
                if (nextTile.Data == null || !nextTile.Data.IsLand) continue;
                if (nextTile.IslandId != islandId) continue;

                steps[next] = dist + 1;
                queue.Enqueue(next);
            }
        }

        return null;
    }

    private static bool IsGoodSite(TileInfo tile) =>
        tile != null && tile.Data != null &&
        tile.Data.IsLand && tile.Data.IsPassable &&
        tile.OwnerCivId == -1 &&
        tile.Data.FoodYield > 0f;
}

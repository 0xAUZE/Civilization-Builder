using System.Collections.Generic;
using UnityEngine;

// Holds the full grid of TileInfo and provides spatial queries used by all systems.
// WorldGenerator writes into it once at startup; everything else reads from it.
public class WorldMap : MonoBehaviour
{
    private TileInfo[,] _grid;

    public int Width  { get; private set; }
    public int Height { get; private set; }

    // Cardinal (4-way) directions — used for expansion and coast detection
    private static readonly Vector2Int[] _cardinalDirs =
    {
        Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left
    };

    // All 8 directions — used for neighbor queries that include diagonals
    private static readonly Vector2Int[] _allDirs =
    {
        new(-1,  1), new(0,  1), new(1,  1),
        new(-1,  0),             new(1,  0),
        new(-1, -1), new(0, -1), new(1, -1)
    };

    public void Initialize(int width, int height)
    {
        Width  = width;
        Height = height;
        _grid  = new TileInfo[width, height];

        // Pre-allocate every cell so callers never get a null from GetTile
        for (int x = 0; x < width; x++)
        for (int y = 0; y < height; y++)
            _grid[x, y] = new TileInfo();
    }

    public bool IsInBounds(Vector2Int pos) =>
        pos.x >= 0 && pos.x < Width && pos.y >= 0 && pos.y < Height;

    // Returns null if pos is out of bounds
    public TileInfo GetTile(Vector2Int pos) =>
        IsInBounds(pos) ? _grid[pos.x, pos.y] : null;

    public void SetOwner(Vector2Int pos, int civId)
    {
        if (IsInBounds(pos)) _grid[pos.x, pos.y].OwnerCivId = civId;
    }

    // All 8-directional neighbors within bounds
    public List<Vector2Int> GetNeighbors(Vector2Int pos)
    {
        var result = new List<Vector2Int>(8);
        foreach (var dir in _allDirs)
        {
            var n = pos + dir;
            if (IsInBounds(n)) result.Add(n);
        }
        return result;
    }

    // 4-directional land neighbors — used for civ expansion (civs can't cross mountains or ocean)
    public List<Vector2Int> GetPassableNeighbors(Vector2Int pos)
    {
        var result = new List<Vector2Int>(4);
        foreach (var dir in _cardinalDirs)
        {
            var n = pos + dir;
            if (IsInBounds(n) && _grid[n.x, n.y].Data != null && _grid[n.x, n.y].Data.IsPassable)
                result.Add(n);
        }
        return result;
    }

    // All tiles that belong to a specific island (used when spawning civs)
    public List<Vector2Int> GetIslandTiles(int islandId)
    {
        var result = new List<Vector2Int>();
        for (int x = 0; x < Width; x++)
        for (int y = 0; y < Height; y++)
            if (_grid[x, y].IslandId == islandId) result.Add(new Vector2Int(x, y));
        return result;
    }

    // All tiles currently owned by a given civ (used by ResourceSystem and CollapseSystem)
    public List<Vector2Int> GetCivTiles(int civId)
    {
        var result = new List<Vector2Int>();
        for (int x = 0; x < Width; x++)
        for (int y = 0; y < Height; y++)
            if (_grid[x, y].OwnerCivId == civId) result.Add(new Vector2Int(x, y));
        return result;
    }

    // Unclaimed passable land tiles adjacent to a given tile — candidates for expansion
    public List<Vector2Int> GetExpansionCandidates(Vector2Int pos)
    {
        var result = new List<Vector2Int>(4);
        foreach (var dir in _cardinalDirs)
        {
            var n = pos + dir;
            if (!IsInBounds(n)) continue;
            var tile = _grid[n.x, n.y];
            if (tile.Data != null && tile.Data.IsPassable && tile.Data.IsLand && tile.OwnerCivId == -1)
                result.Add(n);
        }
        return result;
    }
}

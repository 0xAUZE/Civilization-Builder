using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Procedurally generates the archipelago world and populates WorldMap.
// Algorithm: Gaussian island masks + multi-octave Perlin noise → flood-fill island detection
// → terrain classification by a second independent noise pass.
public class WorldGenerator : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private GameSettings settings;
    [SerializeField] private WorldMap worldMap;
    [SerializeField] private WorldRenderer worldRenderer;

    [Header("Terrain Data Assets")]
    [SerializeField] private TerrainData oceanData;
    [SerializeField] private TerrainData coastData;
    [SerializeField] private TerrainData plainsData;
    [SerializeField] private TerrainData forestData;
    [SerializeField] private TerrainData mountainData;
    [SerializeField] private TerrainData desertData;

    [Header("Generation Tuning")]
    [Tooltip("Scale of the base Perlin noise — smaller = larger, smoother islands")]
    [SerializeField] private float noiseScale = 0.055f;

    [Tooltip("Height value above which a cell is considered land (0–1 range)")]
    [SerializeField] private float landThreshold = 0.38f;

    [Tooltip("Radius of each island's Gaussian influence mask in tiles")]
    [SerializeField] private float islandRadius = 13f;

    [Tooltip("Minimum tile distance between island center points")]
    [SerializeField] private float minCenterSeparation = 22f;

    private int _width;
    private int _height;

    public void Generate()
    {
        _width  = settings.MapWidth;
        _height = settings.MapHeight;
        worldMap.Initialize(_width, _height);

        float[,] heightMap = null;
        List<List<Vector2Int>> islands = null;

        // Retry until we get enough viable islands (usually succeeds in 1-2 attempts)
        for (int attempt = 0; attempt < 50; attempt++)
        {
            float offsetX = Random.Range(0f, 10000f);
            float offsetY = Random.Range(0f, 10000f);

            // Place one extra center for variety — extra small islands are discarded later
            var centers = PlaceIslandCenters(settings.MinIslandCount + 1);
            heightMap = BuildHeightMap(offsetX, offsetY, centers);
            islands   = FloodFillIslands(heightMap);

            // Discard islands too small for a civ to meaningfully settle
            islands = islands.Where(i => i.Count >= settings.MinIslandTileCount).ToList();

            if (islands.Count >= settings.MinIslandCount) break;
        }

        PopulateMap(heightMap, islands);
        worldRenderer.Render(worldMap);
    }

    // ── Island center placement ───────────────────────────────────────────────

    private List<Vector2Int> PlaceIslandCenters(int count)
    {
        var centers = new List<Vector2Int>();
        int margin  = Mathf.CeilToInt(islandRadius);

        for (int attempt = 0; attempt < 500 && centers.Count < count; attempt++)
        {
            int x         = Random.Range(margin, _width  - margin);
            int y         = Random.Range(margin, _height - margin);
            var candidate = new Vector2Int(x, y);

            // Reject candidates that are too close to an existing center
            bool tooClose = centers.Any(c =>
                Vector2Int.Distance(c, candidate) < minCenterSeparation);

            if (!tooClose) centers.Add(candidate);
        }
        return centers;
    }

    // ── Height map generation ─────────────────────────────────────────────────

    private float[,] BuildHeightMap(float offsetX, float offsetY, List<Vector2Int> centers)
    {
        var map = new float[_width, _height];

        for (int x = 0; x < _width; x++)
        for (int y = 0; y < _height; y++)
        {
            float nx = (x + offsetX) * noiseScale;
            float ny = (y + offsetY) * noiseScale;

            // Three octaves of Perlin noise give varied coastlines and interior relief
            float noise = Mathf.PerlinNoise(nx,        ny)        * 0.5f
                        + Mathf.PerlinNoise(nx * 2f,   ny * 2f)   * 0.3f
                        + Mathf.PerlinNoise(nx * 4f,   ny * 4f)   * 0.2f;

            // Each island center creates a Gaussian falloff — tiles far from all centers stay ocean
            float maxInfluence = 0f;
            foreach (var center in centers)
            {
                float dx   = x - center.x;
                float dy   = y - center.y;
                float distSq = dx * dx + dy * dy;
                float influence = Mathf.Exp(-distSq / (2f * islandRadius * islandRadius));
                if (influence > maxInfluence) maxInfluence = influence;
            }

            map[x, y] = noise * maxInfluence;
        }
        return map;
    }

    // ── Island detection (BFS flood fill) ────────────────────────────────────

    private List<List<Vector2Int>> FloodFillIslands(float[,] heightMap)
    {
        var visited = new bool[_width, _height];
        var islands = new List<List<Vector2Int>>();
        var cardinals = new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

        for (int x = 0; x < _width; x++)
        for (int y = 0; y < _height; y++)
        {
            if (visited[x, y] || heightMap[x, y] < landThreshold) continue;

            var island = new List<Vector2Int>();
            var queue  = new Queue<Vector2Int>();
            queue.Enqueue(new Vector2Int(x, y));
            visited[x, y] = true;

            while (queue.Count > 0)
            {
                var cell = queue.Dequeue();
                island.Add(cell);

                foreach (var dir in cardinals)
                {
                    var next = cell + dir;
                    if (next.x < 0 || next.x >= _width || next.y < 0 || next.y >= _height) continue;
                    if (visited[next.x, next.y] || heightMap[next.x, next.y] < landThreshold) continue;
                    visited[next.x, next.y] = true;
                    queue.Enqueue(next);
                }
            }
            islands.Add(island);
        }
        return islands;
    }

    // ── Terrain classification ────────────────────────────────────────────────

    private void PopulateMap(float[,] heightMap, List<List<Vector2Int>> islands)
    {
        // Default everything to ocean
        for (int x = 0; x < _width; x++)
        for (int y = 0; y < _height; y++)
        {
            var tile    = worldMap.GetTile(new Vector2Int(x, y));
            tile.Terrain = TerrainType.Ocean;
            tile.Data    = oceanData;
        }

        for (int islandIdx = 0; islandIdx < islands.Count; islandIdx++)
        {
            var island    = islands[islandIdx];
            var islandSet = new HashSet<Vector2Int>(island);

            foreach (var pos in island)
            {
                var tile     = worldMap.GetTile(pos);
                tile.IslandId = islandIdx;

                // A tile is coast if any of its 4 cardinal neighbors is not in this island
                bool isCoast = false;
                foreach (var dir in new[] { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left })
                {
                    if (!islandSet.Contains(pos + dir)) { isCoast = true; break; }
                }

                if (isCoast)
                {
                    tile.Terrain = TerrainType.Coast;
                    tile.Data    = coastData;
                    continue;
                }

                // Interior terrain uses a separate noise pass, independent of island shape,
                // so terrain variety doesn't correlate with island center proximity
                float t = Mathf.PerlinNoise(pos.x * 0.09f + 300f, pos.y * 0.09f + 300f);

                if (t > 0.68f)
                {
                    tile.Terrain = TerrainType.Mountain;
                    tile.Data    = mountainData;
                }
                else if (t > 0.52f)
                {
                    tile.Terrain = TerrainType.Forest;
                    tile.Data    = forestData;
                }
                else if (t > 0.28f)
                {
                    tile.Terrain = TerrainType.Plains;
                    tile.Data    = plainsData;
                }
                else
                {
                    tile.Terrain = TerrainType.Desert;
                    tile.Data    = desertData;
                }
            }
        }
    }
}

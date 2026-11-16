using UnityEngine;
using UnityEngine.Tilemaps;

// Reads WorldMap data and paints it onto Unity Tilemaps.
// terrainTilemap: permanent terrain colors, painted once after generation.
// territoryTilemap: semi-transparent civ color overlay, updated via CivExpandedEvent.
public class WorldRenderer : MonoBehaviour
{
    [SerializeField] private Tilemap terrainTilemap;
    [SerializeField] private Tilemap territoryTilemap;
    [SerializeField] private CivilizationManager civManager;

    // Shared 1x1 white sprite used as the base for all colored tiles
    private static Sprite _squareSprite;

    // One Tile instance per civ — reused for every territory cell that civ owns
    private readonly System.Collections.Generic.Dictionary<int, Tile> _territoryTileCache = new();

    private void Awake()
    {
        EventBus.Subscribe<CivExpandedEvent>(OnCivExpanded);
        EventBus.Subscribe<CivTileLostEvent>(OnCivTileLost);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<CivExpandedEvent>(OnCivExpanded);
        EventBus.Unsubscribe<CivTileLostEvent>(OnCivTileLost);
    }

    // Paints the entire terrain layer from WorldMap data.
    // Called once by GameManager after generation completes.
    public void Render(WorldMap map)
    {
        terrainTilemap.ClearAllTiles();

        // One Tile instance per TerrainType — avoids thousands of identical ScriptableObjects
        var tileCache = new System.Collections.Generic.Dictionary<TerrainType, Tile>();

        for (int x = 0; x < map.Width; x++)
        for (int y = 0; y < map.Height; y++)
        {
            var info = map.GetTile(new Vector2Int(x, y));
            if (info?.Data == null) continue;

            if (!tileCache.TryGetValue(info.Terrain, out var tile))
            {
                tile        = ScriptableObject.CreateInstance<Tile>();
                tile.sprite = GetSquareSprite();
                tile.color  = info.Data.MapColor;
                // LockColor prevents the Tilemap from overriding the color we set
                tile.flags  = TileFlags.LockColor;
                tileCache[info.Terrain] = tile;
            }

            terrainTilemap.SetTile(new Vector3Int(x, y, 0), tile);
        }

        CenterCamera(map.Width, map.Height);
    }

    // Refreshes a single terrain tile — used when terrain changes at runtime
    public void RefreshTile(Vector2Int pos, WorldMap map)
    {
        terrainTilemap.RefreshTile(new Vector3Int(pos.x, pos.y, 0));
    }

    // Removes a territory overlay tile — called by CollapseSystem when a civ's land reverts
    public void ClearTerritoryTile(Vector2Int pos)
    {
        territoryTilemap.SetTile(new Vector3Int(pos.x, pos.y, 0), null);
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private void OnCivExpanded(CivExpandedEvent e)
    {
        var civ = civManager?.GetCiv(e.CivId);
        if (civ == null) return;
        PaintTerritoryTile(e.Tile, e.CivId, civ.Color);
    }

    // A civ abandoned the tile and nobody took it — remove its colour
    private void OnCivTileLost(CivTileLostEvent e) => ClearTerritoryTile(e.Tile);

    private void PaintTerritoryTile(Vector2Int pos, int civId, Color civColor)
    {
        if (!_territoryTileCache.TryGetValue(civId, out var tile))
        {
            tile        = ScriptableObject.CreateInstance<Tile>();
            tile.sprite = GetSquareSprite();
            tile.color  = new Color(civColor.r, civColor.g, civColor.b, 0.5f);
            tile.flags  = TileFlags.LockColor;
            _territoryTileCache[civId] = tile;
        }
        territoryTilemap.SetTile(new Vector3Int(pos.x, pos.y, 0), tile);
    }

    private static Sprite GetSquareSprite()
    {
        if (_squareSprite != null) return _squareSprite;

        // A 1x1 white texture serves as the base; tile.color provides the actual tint
        var tex = new Texture2D(1, 1) { filterMode = FilterMode.Point };
        tex.SetPixel(0, 0, Color.white);
        tex.Apply();

        // pixelsPerUnit = 1 means 1 pixel = 1 Unity unit = 1 tile cell
        _squareSprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);
        return _squareSprite;
    }

    private static void CenterCamera(int mapWidth, int mapHeight)
    {
        var cam = Camera.main;
        if (cam == null) return;

        cam.transform.position = new Vector3(mapWidth * 0.5f, mapHeight * 0.5f, -10f);
        cam.orthographicSize   = mapHeight * 0.5f + 2f;
    }
}

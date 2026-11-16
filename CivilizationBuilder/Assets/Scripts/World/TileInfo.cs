// Runtime state for a single cell in the world grid.
// WorldMap holds a 2D array of these; systems read and write them directly.
public class TileInfo
{
    public TerrainType Terrain;
    public TerrainData Data;        // reference to the matching ScriptableObject asset
    public int IslandId = -1;       // which island this tile belongs to; -1 = ocean
    public int OwnerCivId = -1;     // which civ owns this tile; -1 = unclaimed
    public int CityId = -1;         // city administering this tile (CitySystem.Cities index); -1 = none.
                                    // Can be stale after ownership changes — use CitySystem.GetCityAt, which validates it.
    public bool HasRuins;           // true after a civ collapses here; new civs can spawn from ruins
}

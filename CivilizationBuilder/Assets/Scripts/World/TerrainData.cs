using UnityEngine;

// ScriptableObject asset that defines properties for one terrain type.
// Create assets via: Assets > Create > CivilizationBuilder > TerrainData
// You need one asset per terrain type (Ocean, Coast, Plains, Forest, Mountain, Desert).
[CreateAssetMenu(fileName = "TerrainData", menuName = "CivilizationBuilder/TerrainData")]
public class TerrainData : ScriptableObject
{
    public string DisplayName;
    public TerrainType Type;

    [Tooltip("Color shown on the world map for this terrain type")]
    public Color MapColor = Color.white;

    [Header("Base Resource Yields (per tile, per tick)")]
    public float FoodYield;
    public float ProductionYield;
    public float GoldYield;
    public float ScienceYield;

    [Header("Movement")]
    public bool IsLand = true;
    public bool IsPassable = true;  // false for Ocean and Mountain — civs cannot cross these
}

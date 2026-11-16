using UnityEngine;

// Global simulation constants. Create one asset via:
// Assets > Create > CivilizationBuilder > GameSettings
// then assign it wherever systems need it.
[CreateAssetMenu(fileName = "GameSettings", menuName = "CivilizationBuilder/GameSettings")]
public class GameSettings : ScriptableObject
{
    [Header("World Generation")]
    public int MapWidth = 80;
    public int MapHeight = 60;
    public int MinIslandCount = 3;
    public int MinIslandTileCount = 25;   // islands smaller than this are discarded and regenerated

    [Header("Resources")]
    [Tooltip("Population gained per unit of food income per tick")]
    public float PopulationGrowthRate = 0.05f;

    [Header("Civilization")]
    public int StartingCivCount = 3;
    public int StartingPopulation = 100;
    [Tooltip("Placement clicks within this many tiles of a kingdom's capital add a citizen to it; farther clicks found a new kingdom")]
    public float PlacementRadius = 5f;

    [Header("Corruption / Civil War")]
    public int   FamineTolerance      = 10;   // ticks with negative food before starvation deaths begin
    public int   CorruptionTolerance  = 15;   // ticks above CorruptionThreshold before civil war fires
    public float CorruptionThreshold  = 75f;
    public float CorruptionGrowthRate = 0.1f; // corruption gained per (territory − goldIncome) per tick

    [Header("Disasters")]
    public float DisasterChancePerTick  = 0.005f; // probability per active civ per tick
    public int   DisasterFamineDuration = 20;     // ticks until famine disaster FoodModifier is restored
    public float DisasterFoodModifier   = 0.3f;   // food yield multiplier during a Famine disaster

    [Header("War")]
    [Tooltip("Military strength ratio required to declare war on a bordering civ")]
    public float WarDeclarationRatio = 1.5f;

    [Header("Citizens")]
    [Tooltip("Hard cap on total living citizens across all civs")]
    public int MaxCitizens = 10000;
    [Tooltip("Divide citizen array into this many buckets; one bucket updates per tick")]
    public int CitizenBatchDivisor = 10;
    [Tooltip("Chance per tick that a citizen steps to an adjacent tile of their own territory (working citizens move half as often)")]
    [Range(0f, 1f)] public float CitizenMoveChance = 0.35f;
    [Tooltip("Width of a citizen's dot on the map, in tiles")]
    public float CitizenDotSize = 0.25f;
}

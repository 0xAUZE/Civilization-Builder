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
    [Tooltip("Food each citizen eats per tick; a kingdom's net food income is its harvest minus this × population")]
    public float FoodPerCitizen = 0.1f;
    [Tooltip("Once FamineTolerance is exceeded, this share of the citizens the land cannot feed dies each tick (minimum one)")]
    [Range(0f, 1f)] public float StarvationDeathShare = 0.1f;
    public int FamineTolerance = 10; // consecutive ticks of negative net food before starvation deaths begin

    [Header("Civilization")]
    public int StartingCivCount = 3;
    public int StartingPopulation = 100;
    [Tooltip("Placement clicks within this many tiles of a kingdom's capital add a citizen to it; farther clicks found a new kingdom")]
    public float PlacementRadius = 5f;

    [Header("Relocation")]
    [Tooltip("How far (in 4-directional steps over land on the same island) a kingdom stranded on a foodless mountain searches for lower ground to move to")]
    public int RelocationSearchRadius = 25;

    [Header("Rulers")]
    [Tooltip("Fewest ticks a king or prince lives after taking office (each person's lifespan is rolled between Min and Max)")]
    public int   RulerLifespanMin = 400;
    [Tooltip("Most ticks a king or prince lives after taking office (each person's lifespan is rolled between Min and Max)")]
    public int   RulerLifespanMax = 1200;
    [Tooltip("Points per tick a kingdom's corruption moves toward the level set by its ruler's greed")]
    public float CorruptionDriftPerTick = 0.2f;
    [Tooltip("Share of corruption that survives when a king dies and a successor is crowned")]
    [Range(0f, 1f)] public float SuccessionCorruptionKeep = 0.5f;

    [Header("Cities / Loyalty / Secession")]
    [Tooltip("A newly claimed tile at least this many tiles from every city of the kingdom becomes a new city")]
    public float CityFoundingDistance = 6f;
    [Tooltip("Population a kingdom needs per existing city before it can found another")]
    public int   CityMinPopulation = 40;
    [Tooltip("Baseline loyalty target (0–100) before corruption, famine, war, distance and the prince are applied")]
    public float LoyaltyBase = 70f;
    [Tooltip("Max loyalty points a citizen moves toward their city's target per sweep (one sweep = CitizenBatchDivisor ticks)")]
    public float LoyaltyDriftPerSweep = 5f;
    [Tooltip("A city whose average loyalty is below this is in unrest")]
    public float SecessionLoyaltyThreshold = 30f;
    [Tooltip("Consecutive sweeps of unrest before an ambitious prince secedes")]
    public int   SecessionUnrestSweeps = 5;

    [Header("Jobs")]
    [Tooltip("Workers one point of tile yield can usefully employ (sets each city's job capacity)")]
    public float WorkersPerYieldPoint = 6f;
    [Tooltip("Share of a tile's yield earned with nobody working it; the rest scales with staffing")]
    [Range(0f, 1f)] public float UnstaffedYieldShare = 0.5f;
    [Tooltip("Share of each city's residents called up as soldiers in peacetime")]
    [Range(0f, 1f)] public float SoldierSharePeace = 0.05f;
    [Tooltip("Share of each city's residents called up as soldiers while the kingdom is at war")]
    [Range(0f, 1f)] public float SoldierShareWar = 0.25f;
    [Tooltip("Military strength each soldier adds (on top of 1 per owned tile)")]
    public float StrengthPerSoldier = 0.1f;
    [Tooltip("Loyalty points an unemployed citizen's target is lowered by")]
    public float UnemployedLoyaltyPenalty = 8f;

    [Header("Disasters")]
    public float DisasterChancePerTick  = 0.005f; // probability per active civ per tick
    public int   DisasterFamineDuration = 20;     // ticks until famine disaster FoodModifier is restored
    public float DisasterFoodModifier   = 0.3f;   // food yield multiplier during a Famine disaster
    [Tooltip("Relative weight of Famine when a disaster strikes (weights need not sum to 100)")]
    public float DisasterFamineWeight   = 40f;
    [Tooltip("Relative weight of Plague when a disaster strikes (weights need not sum to 100)")]
    public float DisasterPlagueWeight   = 35f;
    [Tooltip("Relative weight of Flood when a disaster strikes (weights need not sum to 100)")]
    public float DisasterFloodWeight    = 25f;
    [Tooltip("Share of the kingdom's citizens a plague kills (always leaves at least one alive)")]
    [Range(0f, 1f)] public float PlagueDeathShare      = 0.15f;
    [Tooltip("Chance that a plague also kills the ruler, which triggers succession")]
    [Range(0f, 1f)] public float PlagueKingDeathChance = 0.25f;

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

    [Header("Pathfinding")]
    [Tooltip("Most new route maps (one per destination tile) built in a single tick; further requests get PathStep.Pending and retry on a later tick")]
    public int PathFieldsPerTick = 8;
    [Tooltip("Route maps kept in memory (about 5 KB each); beyond this the least recently used one is dropped and rebuilt if needed again")]
    public int PathFieldCacheSize = 1024;
}

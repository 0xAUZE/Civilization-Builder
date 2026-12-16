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
    [Tooltip("A city needs at least this many soldiers before its army marches")]
    public int   ArmyMinSize = 5;
    [Tooltip("...and at least this share of its soldier quota filled")]
    [Range(0f, 1f)] public float ArmyReadyShare = 0.7f;
    [Tooltip("Military strength each living city adds to its kingdom (each soldier adds 1)")]
    public float StrengthPerCity = 5f;
    [Tooltip("A war with no progress for this many ticks ends in a white peace")]
    public int   WarStalemateTicks = 600;
    [Tooltip("After peace, the two kingdoms cannot declare war on each other for this many ticks")]
    public int   TruceTicks = 1000;
    [Tooltip("A side may sue for peace once its military strength falls below this share of its enemy's (a side that has lost a city to that enemy in the war may always sue)")]
    [Range(0f, 1f)] public float PeaceOfferStrengthRatio = 0.5f;
    [Tooltip("After a peace offer, accepted or refused, the same war sees no new offer for this many ticks")]
    public int   PeaceOfferCooldownTicks = 200;
    [Tooltip("Chance a ruler with no aggression accepts an offer at the start of a war (a fully aggressive ruler starts at 0)")]
    [Range(0f, 1f)] public float PeaceAcceptChance = 0.5f;
    [Tooltip("A war this old is accepted by any ruler; acceptance chance rises linearly toward it (0 = no war weariness)")]
    public int   PeaceWearinessTicks = 1500;
    [Tooltip("Chance per tick that a soldier dies in an even fight (as many enemies as friends within 3×3 tiles, himself included), before the odds exponent and the defender's advantage")]
    [Range(0f, 1f)] public float BattleLethality = 0.08f;
    [Tooltip("How much numbers count in a fight. 0.5 = both sides lose the same number of soldiers however lopsided the fight; 1 = losses fall in proportion to how badly a side is outnumbered; in between, numbers help but less sharply")]
    [Range(0.5f, 1f)] public float BattleOddsExponent = 0.75f;
    [Tooltip("Multiplies a soldier's death chance while he fights on a tile his own kingdom owns")]
    [Range(0f, 1f)] public float DefenderAdvantage = 0.7f;
    [Tooltip("Marching enemy soldiers within this many tiles of a city (a square around it) lay siege to it")]
    public int   SiegeRadius = 2;
    [Tooltip("Capture progress (out of 100) gained per tick while a city has besiegers and no defenders")]
    public float CaptureRatePerTick = 2f;
    [Tooltip("Capture progress lost per tick while no enemy soldiers are near the city")]
    public float CaptureDecayPerTick = 1f;
    [Tooltip("Loyalty (0–100) of the residents who go over to a conqueror")]
    public int   ConqueredLoyalty = 45;
    [Tooltip("Share of a city's soldiers who stay home as a garrison when its army marches")]
    [Range(0f, 1f)] public float ArmyGarrisonShare = 0.3f;

    [Header("Naval")]
    [Tooltip("Production a city pays, once, to build a harbour (rebuilding a dormant one costs the same)")]
    public float HarbourProductionCost = 400f;
    [Tooltip("Furthest a harbour's coast tile may be from its city, in tiles (a square around the city); it must also be in the city's own district")]
    public int   HarbourMaxDistance = 3;
    [Tooltip("Production one boat costs")]
    public float BoatProductionCost = 120f;
    [Tooltip("Ticks a new boat spends being built before it can sail")]
    public int   BoatBuildTicks = 40;
    [Tooltip("Most passengers one boat carries")]
    public int   BoatCapacity = 20;
    [Tooltip("Ticks a boat takes to sail one tile (1 = a tile per tick)")]
    public int   BoatTicksPerTile = 1;
    [Tooltip("Boats the AI keeps at each harbour in peacetime (used from Stage 3B)")]
    public int   FleetSizePerHarbour = 2;
    [Tooltip("Most boats, built or being built, one harbour may have")]
    public int   MaxBoatsPerHarbour = 6;
    [Tooltip("Ticks a boat waits for its passengers to reach the harbour; then it sails if enough are aboard, or gives up")]
    public int   BoardingTimeoutTicks = 40;
    [Tooltip("Share of the port city's population that sails to found a colony (clamped to ColonistMin … BoatCapacity)")]
    [Range(0f, 1f)] public float ColonistShare = 0.1f;
    [Tooltip("Fewest settlers a colony party may have; a port without this many free residents can't send one")]
    public int   ColonistMin = 10;
    [Tooltip("A kingdom counts as crowded when its best expansion tile scores below this (3 = only desert left)")]
    public float ColonyPoorLandScore = 3f;
    [Tooltip("Free land around a colony site is counted within this many tiles of the landing tile (a square)")]
    public int   ColonySiteRadius = 2;
    [Tooltip("Fewest unowned walkable land tiles within ColonySiteRadius for a colony site")]
    public int   ColonySiteMinFreeTiles = 6;
    [Tooltip("A colony site must be at least this far (straight line, in tiles) from every city of every kingdom")]
    public float ColonySiteMinCityDistance = 4f;
    [Tooltip("Loyalty-target bonus a new colony starts with; it fades by 1 each loyalty sweep")]
    public float ColonyFoundingLoyaltyBonus = 20f;
    [Tooltip("Most settler boats one kingdom may have loading or at sea at once")]
    public int   MaxColonyVoyages = 1;
    [Tooltip("Ticks an army's boats wait off the enemy coast for its soldiers to re-embark once they head home; stragglers are then left to the rescue")]
    public int   ReembarkTimeoutTicks = 80;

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

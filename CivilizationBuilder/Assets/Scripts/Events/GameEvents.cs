using UnityEngine;

// All game event types used with EventBus. Defined as readonly structs so
// publishing them allocates nothing on the heap.

// ── Core simulation ──────────────────────────────────────────────────────────

public readonly struct TickEvent
{
    public readonly int TickCount;
    public TickEvent(int tickCount) => TickCount = tickCount;
}

// ── Civilization lifecycle ───────────────────────────────────────────────────

public readonly struct CivExpandedEvent
{
    public readonly int CivId;
    public readonly Vector2Int Tile;
    public CivExpandedEvent(int civId, Vector2Int tile) { CivId = civId; Tile = tile; }
}

// Published when a civ gives up a tile without another civ taking it (e.g. abandoning
// land to relocate). WorldRenderer clears the territory overlay for that tile.
public readonly struct CivTileLostEvent
{
    public readonly int        CivId;
    public readonly Vector2Int Tile;
    public CivTileLostEvent(int civId, Vector2Int tile) { CivId = civId; Tile = tile; }
}

// Published by CivilizationManager.RelocateCiv after a kingdom stranded on a foodless
// mountain abandons its land, and before it claims the new site. CitySystem moves the
// capital city to To.
public readonly struct CivRelocatedEvent
{
    public readonly int        CivId;
    public readonly Vector2Int From;
    public readonly Vector2Int To;
    public CivRelocatedEvent(int civId, Vector2Int from, Vector2Int to) { CivId = civId; From = from; To = to; }
}

// Published once by CivAI when a kingdom on a foodless mountain finds no lower ground to move to.
public readonly struct CivTrappedEvent
{
    public readonly int CivId;
    public CivTrappedEvent(int civId) => CivId = civId;
}

public readonly struct WarDeclaredEvent
{
    public readonly int AttackerCivId;
    public readonly int DefenderCivId;
    public WarDeclaredEvent(int attacker, int defender) { AttackerCivId = attacker; DefenderCivId = defender; }
}

public readonly struct WarEndedEvent
{
    public readonly int WinnerCivId;
    public readonly int LoserCivId;
    public WarEndedEvent(int winner, int loser) { WinnerCivId = winner; LoserCivId = loser; }
}

// Published by WarSystem.MakePeace when a war ends without a winner: a stalemate, Broker
// Peace, or an accepted peace offer. WarEndedEvent is kept for a war that is won.
public readonly struct PeaceMadeEvent
{
    public readonly int CivAId;
    public readonly int CivBId;
    public readonly int SuitorCivId; // the side that sued for peace; -1 = nobody sued (stalemate or Broker Peace)
    // `suitorCivId = -1` is an optional parameter: existing two-argument calls still compile unchanged
    public PeaceMadeEvent(int civAId, int civBId, int suitorCivId = -1)
    {
        CivAId = civAId; CivBId = civBId; SuitorCivId = suitorCivId;
    }
}

// Published by WarSystem when the losing side of a war sues for peace and the other side
// refuses. The war goes on; it gets no new offer for PeaceOfferCooldownTicks.
public readonly struct PeaceRefusedEvent
{
    public readonly int SuitorCivId;
    public readonly int RefuserCivId;
    public PeaceRefusedEvent(int suitorCivId, int refuserCivId)
    {
        SuitorCivId = suitorCivId; RefuserCivId = refuserCivId;
    }
}

public readonly struct CivCollapsedEvent
{
    public readonly int CivId;
    public readonly string Reason; // "famine" | "corruption" | "conquest" | "disaster"
    public CivCollapsedEvent(int civId, string reason) { CivId = civId; Reason = reason; }
}

public readonly struct EraAdvancedEvent
{
    public readonly int CivId;
    public readonly string NewEraName;
    public EraAdvancedEvent(int civId, string eraName) { CivId = civId; NewEraName = eraName; }
}

// ── World events ─────────────────────────────────────────────────────────────

public readonly struct DisasterEvent
{
    public readonly int CivId;
    public readonly string DisasterName;
    public readonly Vector2Int Tile;
    public readonly string Detail; // optional extra text for the log (e.g. death toll); "" when none
    // `detail = ""` is an optional parameter: existing three-argument calls still compile unchanged
    public DisasterEvent(int civId, string name, Vector2Int tile, string detail = "")
    { CivId = civId; DisasterName = name; Tile = tile; Detail = detail; }
}

public readonly struct RebellionEvent
{
    public readonly int OriginalCivId;
    public readonly int NewCivId; // the civ that spawns from the rebel territory
    public RebellionEvent(int original, int newCiv) { OriginalCivId = original; NewCivId = newCiv; }
}

// ── Cities ───────────────────────────────────────────────────────────────────

// Published when a kingdom founds a new (non-capital) city. The founder becomes its prince.
public readonly struct CityFoundedEvent
{
    public readonly int        CivId;
    public readonly string     CityName;
    public readonly string     FounderName;
    public readonly Vector2Int Tile;
    public readonly bool       IsColony; // founded by settlers who came by sea
    // `= false` makes the parameter optional, so the existing four-argument calls compile unchanged
    public CityFoundedEvent(int civId, string cityName, string founderName, Vector2Int tile, bool isColony = false)
    {
        CivId = civId; CityName = cityName; FounderName = founderName; Tile = tile; IsColony = isColony;
    }
}

// Published when a city breaks away under its prince and becomes the capital of a new civ.
// RebellionEvent is published alongside it for systems that only care that a split happened.
// Any other cities that rebel with it publish CityJoinedRebellionEvent instead.
public readonly struct CitySecededEvent
{
    public readonly int    ParentCivId;
    public readonly int    NewCivId;
    public readonly string CityName;
    public readonly string PrinceName;
    public CitySecededEvent(int parentCivId, int newCivId, string cityName, string princeName)
    {
        ParentCivId = parentCivId; NewCivId = newCivId; CityName = cityName; PrinceName = princeName;
    }
}

// Published once for each further city that leaves in the same rebellion as a CitySecededEvent.
// It keeps its prince and becomes an ordinary (non-capital) city of the new civ.
public readonly struct CityJoinedRebellionEvent
{
    public readonly int    ParentCivId;
    public readonly int    NewCivId;
    public readonly string CityName;
    public CityJoinedRebellionEvent(int parentCivId, int newCivId, string cityName)
    {
        ParentCivId = parentCivId; NewCivId = newCivId; CityName = cityName;
    }
}

// Published when a city is destroyed because its own tile was lost (a flood). Captures publish
// CityCapturedEvent instead.
public readonly struct CityLostEvent
{
    public readonly int    CivId; // the kingdom that LOST the city
    public readonly string CityName;
    public CityLostEvent(int civId, string cityName) { CivId = civId; CityName = cityName; }
}

// Published by CitySystem.CaptureCity when an army takes a city. If it was the loser's last
// city, WarSystem then publishes WarEndedEvent and collapses the loser ("conquest").
public readonly struct CityCapturedEvent
{
    public readonly int    LoserCivId;
    public readonly int    ConquerorCivId;
    public readonly string CityName;
    public readonly bool   WasCapital;
    public CityCapturedEvent(int loserCivId, int conquerorCivId, string cityName, bool wasCapital)
    {
        LoserCivId = loserCivId; ConquerorCivId = conquerorCivId; CityName = cityName; WasCapital = wasCapital;
    }
}

// Published by WarSystem when enemy soldiers first close in on a city (rate-limited per city).
public readonly struct SiegeBegunEvent
{
    public readonly int    CivId;         // owner of the besieged city
    public readonly int    BesiegerCivId;
    public readonly string CityName;
    public SiegeBegunEvent(int civId, int besiegerCivId, string cityName)
    {
        CivId = civId; BesiegerCivId = besiegerCivId; CityName = cityName;
    }
}

// Published by CitySystem when a captured capital's throne moves to another city.
public readonly struct CapitalMovedEvent
{
    public readonly int    CivId;
    public readonly string CityName; // the new capital
    public CapitalMovedEvent(int civId, string cityName) { CivId = civId; CityName = cityName; }
}

// ── Naval ────────────────────────────────────────────────────────────────────

// Published by BoatSystem.TryBuildHarbour when a city's harbour is founded.
public readonly struct HarbourBuiltEvent
{
    public readonly int    CivId;
    public readonly string CityName;
    public HarbourBuiltEvent(int civId, string cityName) { CivId = civId; CityName = cityName; }
}

// Published by BoatSystem when a Colony boat sails with its settlers.
public readonly struct ColonyShipSailedEvent
{
    public readonly int    CivId;
    public readonly string PortName;
    public readonly int    Settlers;
    public ColonyShipSailedEvent(int civId, string portName, int settlers)
    { CivId = civId; PortName = portName; Settlers = settlers; }
}

// Published by BoatSystem when the first boat of an army convoy sails.
public readonly struct ArmySailedEvent
{
    public readonly int    CivId;
    public readonly string HomeCityName;
    public readonly int    TargetCivId;
    public readonly string TargetCityName;
    public readonly int    Soldiers;
    public ArmySailedEvent(int civId, string homeCityName, int targetCivId, string targetCityName, int soldiers)
    {
        CivId = civId; HomeCityName = homeCityName; TargetCivId = targetCivId;
        TargetCityName = targetCityName; Soldiers = soldiers;
    }
}

// Published by BoatSystem when a transport boat lands its soldiers.
public readonly struct ArmyLandedEvent
{
    public readonly int    CivId;
    public readonly int    TargetCivId;
    public readonly string TargetCityName;
    public readonly int    Soldiers;
    public ArmyLandedEvent(int civId, int targetCivId, string targetCityName, int soldiers)
    {
        CivId = civId; TargetCivId = targetCivId; TargetCityName = targetCityName; Soldiers = soldiers;
    }
}

// Published by BoatSystem when a boat is sunk. SunkByCivId is -1 if unknown.
public readonly struct BoatSunkEvent
{
    public readonly int  CivId;
    public readonly int  SunkByCivId;
    public readonly int  PassengersLost;
    public readonly bool WasArmed;
    public BoatSunkEvent(int civId, int sunkByCivId, int passengersLost, bool wasArmed)
    {
        CivId = civId; SunkByCivId = sunkByCivId; PassengersLost = passengersLost; WasArmed = wasArmed;
    }
}

// ── Resource simulation ──────────────────────────────────────────────────────

// Published by ResourceSystem after all civs are processed each tick.
// UI subscribes to this instead of TickEvent to guarantee it reads post-tick values.
public readonly struct ResourcesTickedEvent { }

// ── Agent / notable events ───────────────────────────────────────────────────

// Published when an ephemeral citizen is promoted to a persistent named Notable.
public readonly struct CitizenPromotedEvent
{
    public readonly int    CivId;
    public readonly string NotableName;
    public readonly string Role;
    public CitizenPromotedEvent(int civId, string name, string role)
    {
        CivId = civId; NotableName = name; Role = role;
    }
}

// Published when a Leader Notable dies and succession resolves.
public readonly struct LeaderDiedEvent
{
    public readonly int    CivId;
    public readonly string LeaderName;
    public readonly string SuccessorName; // empty string if the civ had no living citizens left
    public LeaderDiedEvent(int civId, string leaderName, string successorName)
    {
        CivId = civId; LeaderName = leaderName; SuccessorName = successorName;
    }
}

// Published by CitizenManager when a Prince dies of old age (only then — a prince killed
// with their city or by a god power does not publish it). CitySystem appoints the
// replacement on its next loyalty sweep.
public readonly struct PrinceDiedEvent
{
    public readonly int    CivId;
    public readonly string PrinceName;
    public PrinceDiedEvent(int civId, string princeName) { CivId = civId; PrinceName = princeName; }
}

// ── Citizen emergent events ──────────────────────────────────────────────────

// Published when a high-aggression citizen escalates into a notable feud.
public readonly struct CitizenFeudEvent
{
    public readonly int        CivId;
    public readonly Vector2Int Tile;
    public CitizenFeudEvent(int civId, Vector2Int tile) { CivId = civId; Tile = tile; }
}

// Published when a high-faith citizen converts; PriestName is empty if the civ already has a Priest.
public readonly struct CitizenConvertedEvent
{
    public readonly int    CivId;
    public readonly string PriestName;
    public CitizenConvertedEvent(int civId, string priestName) { CivId = civId; PriestName = priestName; }
}

// Published when a citizen relocates within their civ's territory.
public readonly struct CitizenMigratedEvent
{
    public readonly int        CivId;
    public readonly Vector2Int From;
    public readonly Vector2Int To;
    public CitizenMigratedEvent(int civId, Vector2Int from, Vector2Int to) { CivId = civId; From = from; To = to; }
}

// ── Player input ─────────────────────────────────────────────────────────────

// Published by CivPlacementUI when the player toggles citizen placement mode on or off.
public readonly struct PlacementModeChangedEvent
{
    public readonly bool Active;
    public PlacementModeChangedEvent(bool active) => Active = active;
}

// Published by MapInputHandler when the player clicks a civ's territory tile.
public readonly struct CivSelectedEvent
{
    public readonly int CivId;
    public CivSelectedEvent(int civId) => CivId = civId;
}

// ── Civilization spawning ─────────────────────────────────────────────────

// Published by CivilizationManager when a brand-new civ is added mid-game
// (e.g. from a rebellion). Subscribers use this to seed era and citizens.
public readonly struct NewCivSpawnedEvent
{
    public readonly int CivId;
    public NewCivSpawnedEvent(int civId) => CivId = civId;
}

// ── God powers ───────────────────────────────────────────────────────────────

public readonly struct GodPowerUsedEvent
{
    public readonly string PowerName;
    public readonly int TargetCivId;     // -1 if the power targets a tile directly
    public readonly Vector2Int TargetTile;
    public GodPowerUsedEvent(string name, int targetCiv, Vector2Int tile)
    {
        PowerName = name;
        TargetCivId = targetCiv;
        TargetTile = tile;
    }
}

using System.Collections.Generic;
using UnityEngine;

// Owns every boat. Harbours are built, boats are queued, dispatched and sailed here: the only
// class that creates or changes a Boat. Passengers stay ordinary citizen slots in CitizenManager.
// This class only remembers which slot rides which boat (_boatOfSlot) and asks CitizenManager to
// change their state (SetBoarding / Embark / MovePassengers / Disembark / ReleasePassenger).
//
// A trip, start to finish:
//   1. Dispatch  — a Docked boat gets a mission, a destination dock, a shore tile and its
//                  passengers. They switch to Boarding and walk to the home harbour tile.
//   2. Boarding  — everyone standing on the harbour tile is taken aboard. The boat sails when
//                  everyone is aboard, or at the deadline if enough are; otherwise it gives up.
//   3. Sailing   — one sea tile at a time (PathSystem.GetSeaStep); passengers ride along.
//   4. Arrival   — everyone steps ashore on the shore tile (missions hook in: HandleArrival).
//   5. Returning — back to the home dock, then Docked and free for the next mission.
// Anything a boat can't resolve (no route, home harbour lost, a passenger who died or changed
// sides) releases the passenger to Idle. CitizenManager's ordinary movement then walks them home,
// or places them on their kingdom's nearest tile if they are at sea or on another island.
//
// GameManager initializes this right after WarSystem, so each tick this handler runs after the
// battle pass: a boat whose soldiers are fighting holds position, and that tick's deaths are known.
public class BoatSystem : MonoBehaviour
{
    [SerializeField] private GameSettings        settings;
    [SerializeField] private WorldMap            worldMap;
    [SerializeField] private PathSystem          pathSystem;
    [SerializeField] private CitySystem          citySystem;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private CitizenManager      citizenManager;
    [SerializeField] private WarSystem           warSystem; // optional: boats hold where their soldiers fight

    private const int NoBoat = -1;

    // Every boat ever made; Boat.Id is its index. Sunk boats stay (flagged IsRemoved).
    private readonly List<Boat> _boats = new();
    public IReadOnlyList<Boat> Boats => _boats;

    // The authoritative slot → boat map, one entry per citizen slot; NoBoat = not on a boat.
    // Dispatch sets an entry, and every way off a boat clears it. A boat's own Passengers list
    // can hold a stale slot for up to a tick; this map decides who really belongs where.
    private int[] _boatOfSlot = System.Array.Empty<int>();

    // Per sea body: how many different landmasses have a coast on it. A harbour on a sea body
    // with 2 or more can reach another landmass. Built once: terrain never changes after generation.
    private int[] _seaBodyLandmasses = System.Array.Empty<int>();

    private int  _currentTick;
    // Cached once in Initialize: comparing a Unity component to null asks the engine, which
    // isn't something to repeat for every boat every tick (same idea as CitizenManager)
    private bool _hasWarSystem;
    private bool _initialized;

    // Scratch for TryLaunchColony's party, a field so launching doesn't allocate
    private readonly List<int> _partyScratch = new();
    // Scratch for LaunchConvoy: the docked boats at the embark harbour
    private readonly List<Boat> _convoyBoats = new();

    // Every (sea body, landmass) pair where some coast of the landmass borders the sea body,
    // packed into one long (sea body high, landmass low). Built once with the table above.
    private readonly HashSet<long> _seaLandPairs = new();

    // A re-embarking boat sails home once nobody is walking to it and no pickup has been
    // requested for this many ticks. Every Return soldier on the landmass asks within a tick or
    // two of turning home (his land route home fails at once), so a quiet spell means everyone
    // who could come has come, and nothing has to count the army.
    private const int ReembarkQuietTicks = 10;

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    // Called by GameManager right after WarSystem.Initialize().
    public void Initialize()
    {
        // Every simulation system sits on the WorldSystem GameObject, so an empty slot is filled
        // from this GameObject first, then from GameManager. GetComponent returns null if absent.
        if (worldMap == null)       worldMap       = GetComponent<WorldMap>();
        if (citySystem == null)     citySystem     = GetComponent<CitySystem>();
        if (civManager == null)     civManager     = GetComponent<CivilizationManager>();
        if (citizenManager == null) citizenManager = GetComponent<CitizenManager>();
        if (pathSystem == null)     pathSystem     = GetComponent<PathSystem>();
        if (pathSystem == null && GameManager.Instance != null)
            pathSystem = GameManager.Instance.PathSystem;
        if (warSystem == null)      warSystem      = GetComponent<WarSystem>();
        if (warSystem == null && GameManager.Instance != null)
            warSystem = GameManager.Instance.WarSystem;

        // A ScriptableObject can't be found with GetComponent, so settings must be assigned
        if (settings == null || worldMap == null || pathSystem == null || citySystem == null ||
            civManager == null || citizenManager == null)
        {
            Debug.LogError("BoatSystem: settings, worldMap, pathSystem, citySystem, civManager or citizenManager is unassigned; boats are disabled.");
            return;
        }

        _hasWarSystem = warSystem != null;
        if (!_hasWarSystem)
            Debug.LogWarning("BoatSystem: no WarSystem; boats with soldiers aboard never hold position in a battle.");

        _boatOfSlot = new int[settings.MaxCitizens];
        System.Array.Fill(_boatOfSlot, NoBoat);
        _boats.Clear();
        BuildSeaBodyTable(); // PathSystem initialized before this, so CoastSpots is ready

        // Unsubscribe first so a second Initialize doesn't register the handlers twice
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);

        _initialized = true;
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    // Counts, for each sea body, the distinct landmasses with a coast on it. Runs once, so the
    // HashSet allocated here costs nothing during play.
    private void BuildSeaBodyTable()
    {
        var spots  = pathSystem.CoastSpots;
        int bodies = 0;
        for (int i = 0; i < spots.Count; i++)
            bodies = Mathf.Max(bodies, spots[i].SeaBody + 1);
        _seaBodyLandmasses = new int[bodies];

        // One long per (sea body, landmass) pair: sea body in the high 32 bits, landmass in the low
        // Kept as a field: SeaTouchesLandmass answers "does this sea reach that landmass?" from it
        _seaLandPairs.Clear();
        var seen = _seaLandPairs;
        for (int i = 0; i < spots.Count; i++)
        {
            var spot = spots[i];
            if (spot.SeaBody < 0 || spot.Landmass < 0) continue; // defensive: both are always labelled
            long key = ((long)spot.SeaBody << 32) | (uint)spot.Landmass;
            if (seen.Add(key)) _seaBodyLandmasses[spot.SeaBody]++; // Add is false for a pair already counted
        }
    }

    // ── Public API: harbours ──────────────────────────────────────────────────

    // A city's harbour works while the city stands and its kingdom owns the harbour tile.
    // A flood that strips the tile leaves the harbour dormant; a captured city's harbour works
    // for the conqueror (it's a City field, so it changes hands with the city).
    public bool IsHarbourUsable(City city)
    {
        if (!_initialized || city == null || city.IsDestroyed || !city.HasHarbour) return false;
        // GetTile returns null off-map; `?.` then yields null, which never equals a civ id
        return worldMap.GetTile(city.HarbourTile)?.OwnerCivId == city.CivId;
    }

    // The best place for this city's harbour: a coast tile in the city's own district, at most
    // HarbourMaxDistance tiles from the city (a square around it). Preference order:
    //   1. a spot on a sea that also touches another landmass, since that's where boats are useful;
    //   2. nearest to the city (square distance, then straight-line distance for ties).
    // Scans every coast spot, which is fine because this only runs when a harbour is planned.
    public bool FindHarbourSite(City city, out CoastSpot spot)
    {
        spot = default;
        if (!_initialized || city == null || city.IsDestroyed) return false;

        var spots     = pathSystem.CoastSpots;
        int range     = settings.HarbourMaxDistance;
        int bestScore = int.MaxValue;
        bool found    = false;

        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            var d = s.Coast - city.Tile;
            int square = Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y)); // Chebyshev distance
            if (square > range) continue; // cheap test first: most spots are far away

            // GetCityAt checks both "owned by the city's kingdom" and "administered by this city"
            if (citySystem.GetCityAt(s.Coast, city.CivId) != city) continue;

            // One number orders all three preferences: the sea test dominates (1,000,000 apart),
            // then square distance (1,000 apart), then squared distance (always far below 1,000).
            int seaRank = TouchesOtherLandmass(s.SeaBody) ? 0 : 1;
            int score   = seaRank * 1_000_000 + square * 1_000 + d.sqrMagnitude;
            if (score >= bestScore) continue; // strict: a tie keeps the spot found first
            bestScore = score;
            spot      = s;
            found     = true;
        }
        return found;
    }

    // Builds a harbour at the best site, paying HarbourProductionCost. A city whose harbour works
    // already can't build another. A dormant one can be rebuilt, at full price and possibly on
    // a new site; its boats then sail to the new dock.
    public bool TryBuildHarbour(City city)
    {
        if (!_initialized || city == null || city.IsDestroyed) return false;
        if (IsHarbourUsable(city)) return false;

        var civ = civManager.GetCiv(city.CivId);
        if (civ == null || civ.IsCollapsed) return false;

        // Site first, so a city with no coast in reach is never charged
        if (!FindHarbourSite(city, out var spot)) return false;
        if (!civ.TrySpend(ResourceType.Production, settings.HarbourProductionCost)) return false;

        citySystem.SetHarbour(city, spot.Coast, spot.Dock);
        EventBus.Publish(new HarbourBuiltEvent(city.CivId, city.Name));
        return true;
    }

    // ── Public API: boats ─────────────────────────────────────────────────────

    // Lays down a boat at a working harbour with room for one more, paying BoatProductionCost.
    // It appears at the dock in Building state and becomes Docked after BoatBuildTicks.
    // Returns the new boat, or null if not allowed or not affordable.
    public Boat TryQueueBoat(City city)
    {
        if (!IsHarbourUsable(city)) return null; // also covers "not initialized" and a null city
        if (CountBoats(city) >= settings.MaxBoatsPerHarbour) return null;

        var civ = civManager.GetCiv(city.CivId);
        if (civ == null || civ.IsCollapsed) return null;
        if (!civ.TrySpend(ResourceType.Production, settings.BoatProductionCost)) return null;

        var boat = new Boat(_boats.Count, city.CivId, city.Id, city.DockTile);
        boat.BuildTicksLeft = Mathf.Max(0, settings.BoatBuildTicks);
        // A build time of 0 in the asset means boats are ready at once
        boat.State = boat.BuildTicksLeft > 0 ? BoatState.Building : BoatState.Docked;
        _boats.Add(boat);
        return boat;
    }

    // Boats of a kingdom that haven't sunk (built, building, or at sea)
    public int CountBoats(int civId)
    {
        int count = 0;
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (!boat.IsRemoved && boat.CivId == civId) count++;
        }
        return count;
    }

    // Boats based at this harbour that haven't sunk. The CivId test skips a captured city's old
    // fleet during the one tick before it is rehomed or scrapped.
    public int CountBoats(City city)
    {
        if (city == null) return 0;
        int count = 0;
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (!boat.IsRemoved && boat.HomeCityId == city.Id && boat.CivId == city.CivId) count++;
        }
        return count;
    }

    // A boat moored at this harbour and free for a mission, or null
    public Boat FindDockedBoat(City city)
    {
        if (city == null) return null;
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.State == BoatState.Docked && boat.HomeCityId == city.Id && boat.CivId == city.CivId)
                return boat;
        }
        return null;
    }

    // ── Public API: sea reach (wars) ──────────────────────────────────────────

    // Does some coast of `landmass` border `seaBody`? A HashSet lookup, so no allocation.
    public bool SeaTouchesLandmass(int seaBody, int landmass) =>
        seaBody >= 0 && landmass >= 0 && _seaLandPairs.Contains(((long)seaBody << 32) | (uint)landmass);

    // Can boats from this working harbour land on `landmass`?
    public bool HarbourReachesLandmass(City harbour, int landmass) =>
        IsHarbourUsable(harbour) && SeaTouchesLandmass(pathSystem.GetSeaBody(harbour.DockTile), landmass);

    // Can boats from this working harbour reach a landmass holding a living city of civId?
    public bool HarbourReachesCiv(City harbour, int civId)
    {
        if (!IsHarbourUsable(harbour)) return false;
        int sea    = pathSystem.GetSeaBody(harbour.DockTile);
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != civId) continue;
            if (SeaTouchesLandmass(sea, pathSystem.GetLandmass(city.Tile))) return true;
        }
        return false;
    }

    // Some working harbour of fromCivId can reach a landmass holding a living city of toCivId.
    // O(cities²) at worst; asked when a war is considered and at the AI's wartime naval step.
    public bool CanReachBySea(int fromCivId, int toCivId)
    {
        if (!_initialized || fromCivId == toCivId) return false;
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var harbour = cities[i];
            if (harbour.CivId != fromCivId) continue;
            if (HarbourReachesCiv(harbour, toCivId)) return true;
        }
        return false;
    }

    public bool HasUsableHarbour(int civId)
    {
        if (!_initialized) return false;
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
            if (cities[i].CivId == civId && IsHarbourUsable(cities[i])) return true;
        return false;
    }

    // Boats moored at this harbour and free for a mission
    public int CountDockedBoats(City city)
    {
        if (city == null) return 0;
        int count = 0;
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.State == BoatState.Docked && boat.HomeCityId == city.Id && boat.CivId == city.CivId) count++;
        }
        return count;
    }

    // ── Public API: convoys ───────────────────────────────────────────────────

    // Ships an army overseas: `slots` (soldiers of home city armyCityId, already on March) are
    // shared as evenly as possible across the boats docked at `embark` and sail to the coast spot
    // on the target's landmass, on embark's sea, nearest the target city. Each boat sails when
    // all its share is aboard, or at the boarding deadline with its share of ArmyMinSize.
    // Soldiers beyond the boats' capacity are left out (WarSystem never deploys that many).
    // Returns true if at least one boat was dispatched.
    public bool LaunchConvoy(int armyCityId, City embark, IReadOnlyList<int> slots, City target)
    {
        if (!IsHarbourUsable(embark) || target == null || slots == null || slots.Count == 0) return false;
        if (!FindLandingSpot(embark, target, out var spot)) return false;

        _convoyBoats.Clear();
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.State == BoatState.Docked && boat.HomeCityId == embark.Id && boat.CivId == embark.CivId)
                _convoyBoats.Add(boat);
        }
        if (_convoyBoats.Count == 0) return false;

        int cap        = Mathf.Max(1, settings.BoatCapacity);
        int boatsUsed  = Mathf.Min(_convoyBoats.Count, (slots.Count + cap - 1) / cap); // ceil(slots / cap)
        int total      = Mathf.Min(slots.Count, boatsUsed * cap);
        int baseShare  = total / boatsUsed;
        int extra      = total % boatsUsed; // the first `extra` boats take one more soldier

        bool any  = false;
        int  next = 0;
        int  sent = 0; // soldiers given a place on a boat that was dispatched, for the event
        for (int b = 0; b < boatsUsed; b++)
        {
            int share = baseShare + (b < extra ? 1 : 0);
            _partyScratch.Clear();
            for (int k = 0; k < share; k++) _partyScratch.Add(slots[next++]);

            // This boat's share of the army minimum, rounded up, so the convoy as a whole needs
            // about ArmyMinSize aboard to sail at the deadline. (float) avoids integer division.
            int minAboard = Mathf.CeilToInt((float)settings.ArmyMinSize * share / total);

            var boat = _convoyBoats[b];
            if (!Dispatch(boat, BoatMission.Transport, _partyScratch, spot.Dock, spot.Coast, minAboard)) continue;
            boat.ArmyCityId  = armyCityId;
            boat.Reembarking = false;
            any   = true;
            sent += share;
        }
        if (any)
        {
            var home = citySystem.GetCity(armyCityId);
            EventBus.Publish(new ArmySailedEvent(embark.CivId, home != null ? home.Name : embark.Name,
                                                 target.CivId, target.Name, sent));
        }
        return any;
    }

    // A Return soldier with no land route home asks for a boat (CitizenManager.FollowOrder).
    // Gives him a place on a boat of his own army waiting off this landmass, which starts
    // re-embarking if it hadn't. He becomes Boarding and walks to its shore tile. False if
    // there is no such boat with room; the soldier then stands down as before.
    public bool RequestPickup(int slot)
    {
        if (!_initialized || (uint)slot >= (uint)_boatOfSlot.Length) return false;

        ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
        if (!c.Alive || c.Job != CitizenJob.Soldier || c.ArmyCity == 0 || IsPassengerState(c.State)) return false;

        int army = c.ArmyCity - 1; // ArmyCity holds City.Id + 1
        int land = pathSystem.GetLandmass(new Vector2Int(c.TileX, c.TileY));
        if (land < 0) return false;

        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.State != BoatState.WaitingOffshore || boat.CivId != c.CivId || boat.ArmyCityId != army) continue;
            if (boat.Passengers.Count >= settings.BoatCapacity) continue;
            if (pathSystem.GetLandmass(boat.ShoreTile) != land) continue;

            if (!boat.Reembarking) StartReembark(boat);
            boat.LastPickupTick = _currentTick;

            citizenManager.SetBoarding(slot);
            _boatOfSlot[slot] = boat.Id;
            boat.Passengers.Add(slot);
            return true;
        }
        return false;
    }

    // Where a convoy lands: the coast spot on the target's landmass, on the embark harbour's
    // sea, nearest the target city. Scans every coast spot; only runs when a convoy launches.
    private bool FindLandingSpot(City embark, City target, out CoastSpot spot)
    {
        spot = default;
        int sea  = pathSystem.GetSeaBody(embark.DockTile);
        int land = pathSystem.GetLandmass(target.Tile);
        if (sea < 0 || land < 0) return false;

        bool found   = false;
        int  bestSqr = int.MaxValue;
        var  spots   = pathSystem.CoastSpots;
        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            if (s.SeaBody != sea || s.Landmass != land) continue;
            int sqr = (s.Coast - target.Tile).sqrMagnitude;
            if (sqr >= bestSqr) continue; // strict: a tie keeps the spot found first
            bestSqr = sqr;
            spot    = s;
            found   = true;
        }
        return found;
    }

    // Settler boats of a kingdom that are loading or at sea (CivAI caps these at
    // MaxColonyVoyages). One that has landed and is sailing home no longer counts.
    public int CountColonyVoyages(int civId)
    {
        int count = 0;
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.CivId != civId || boat.Mission != BoatMission.Colony) continue;
            if (boat.State == BoatState.Boarding || boat.State == BoatState.Sailing) count++;
        }
        return count;
    }

    // Sends a Docked boat of `port` to found a colony at `site`. The party is ColonistShare of
    // the port's population, clamped to ColonistMin … BoatCapacity: residents of the port's
    // district who are free to go (no soldiers, nobody under orders or already on a boat),
    // nearest the harbour first. The boat sails once everyone is aboard, or at the deadline
    // with at least half of them. False (nothing changes) if there is no docked boat or too
    // few people are free.
    public bool TryLaunchColony(City port, CoastSpot site)
    {
        if (!IsHarbourUsable(port)) return false; // also covers "not initialized" and a null port
        var boat = FindDockedBoat(port);
        if (boat == null) return false;

        int party = Mathf.Clamp(Mathf.RoundToInt(settings.ColonistShare * port.Population),
                                settings.ColonistMin, settings.BoatCapacity);
        citizenManager.FindColonists(port, port.HarbourTile, party, _partyScratch);
        if (_partyScratch.Count < settings.ColonistMin) return false;

        // Half the party, rounded up: (n + 1) / 2 in integer division
        int minAboard = (_partyScratch.Count + 1) / 2;
        if (!Dispatch(boat, BoatMission.Colony, _partyScratch, site.Dock, site.Coast, minAboard)) return false;

        boat.ColonySite     = site;
        boat.ColonyRepicked = false;
        EventBus.Publish(new ColonyShipSailedEvent(port.CivId, port.Name, _partyScratch.Count));
        return true;
    }

    // Sends a Docked boat on a mission. Its passengers start walking to the home harbour tile;
    // the boat sails once they are aboard (see UpdateBoarding). Checks everything first and
    // returns false, changing nothing, if any of it is invalid:
    //   • the boat is Docked at a working harbour of its own kingdom;
    //   • destDock is open water on the same sea as the boat;
    //   • shoreTile is walkable land straight beside destDock (not diagonal);
    //   • 1 to BoatCapacity distinct slots, each a living citizen of the boat's kingdom who is
    //     not already boarding or aboard a boat.
    // minAboard is clamped to 1 … the party size.
    public bool Dispatch(Boat boat, BoatMission mission, IReadOnlyList<int> slots,
                         Vector2Int destDock, Vector2Int shoreTile, int minAboard)
    {
        if (!_initialized || boat == null || boat.State != BoatState.Docked) return false;
        // (uint) turns a negative id into a huge one, so one compare checks both ends
        if ((uint)boat.Id >= (uint)_boats.Count || _boats[boat.Id] != boat) return false; // not one of ours

        var home = UsableHome(boat);
        if (home == null) return false;

        if (!pathSystem.IsSailable(destDock) || !pathSystem.SameSeaBody(boat.Tile, destDock)) return false;
        var gap = shoreTile - destDock;
        if (Mathf.Abs(gap.x) + Mathf.Abs(gap.y) != 1 || !pathSystem.IsWalkable(shoreTile)) return false;

        if (slots == null || slots.Count == 0 || slots.Count > settings.BoatCapacity) return false;
        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            if ((uint)slot >= (uint)_boatOfSlot.Length) return false;

            // `ref readonly` reads the citizen in place, without copying the 60-byte struct
            ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
            if (!c.Alive || c.CivId != boat.CivId || IsPassengerState(c.State)) return false;

            // The same slot twice would be counted twice; at most BoatCapacity entries, so O(n²) is fine
            for (int j = 0; j < i; j++)
                if (slots[j] == slot) return false;
        }

        // ── All valid: commit ──
        boat.Mission          = mission;
        boat.DestDock         = destDock;
        boat.ShoreTile        = shoreTile;
        boat.PickupTile       = home.HarbourTile;
        boat.MinAboard        = Mathf.Clamp(minAboard, 1, slots.Count);
        boat.BoardingDeadline = _currentTick + Mathf.Max(0, settings.BoardingTimeoutTicks);
        boat.Passengers.Clear(); // a Docked boat's list is already empty; defensive
        boat.AboardCount  = 0;
        boat.SoldierCount = 0;

        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            citizenManager.SetBoarding(slot);
            // Overwrites any stale entry. That boat drops the slot at its next check, because
            // the map no longer names it.
            _boatOfSlot[slot] = boat.Id;
            boat.Passengers.Add(slot);
        }
        boat.State = BoatState.Boarding;
        return true;
    }

    // Where a Boarding citizen should walk to: their boat's pickup tile. False when they no
    // longer belong to a boat that is boarding (it sailed, gave up, sank, or they changed
    // sides); CitizenManager then sets them back to Idle. Called once per boarding citizen per tick.
    public bool TryGetPickupTile(int slot, out Vector2Int tile)
    {
        tile = default;
        if ((uint)slot >= (uint)_boatOfSlot.Length) return false; // also covers "not initialized"

        int id = _boatOfSlot[slot];
        if ((uint)id >= (uint)_boats.Count) return false; // NoBoat (-1) becomes huge as a uint

        var boat = _boats[id];
        // Loading at its harbour, or taking an army back aboard off an enemy shore
        bool loading = boat.State == BoatState.Boarding ||
                       (boat.State == BoatState.WaitingOffshore && boat.Reembarking);
        if (!loading) return false;
        if (citizenManager.GetCitizen(slot).CivId != boat.CivId) return false;

        tile = boat.PickupTile;
        return true;
    }

    // ── Tick ──────────────────────────────────────────────────────────────────

    // Every pass below loops over the boats and their passenger lists only, never the whole
    // citizen array, so the cost grows with the fleet, not the population. Index loops over
    // Lists throughout, and nothing here allocates.
    private void OnTick(TickEvent e)
    {
        _currentTick = e.TickCount;
        if (_boats.Count == 0) return;

        ValidatePassengers();  // (a) drop the dead, the reassigned and those who changed sides
        ResolveSeaBattles();   // (b) boats whose soldiers all died fighting, or unarmed boats caught by an armed enemy, sink
        UpdateMooredBoats();   // (c) build timers; Docked or Building boats whose harbour was lost
        UpdateBoarding();      // (d) take arrivals aboard; sail, wait or give up
        UpdateOffshore();      // (d2) convoy boats off an enemy coast: wait, re-embark, sail home
        MoveBoats();           // (e) one step along the sea route; arrivals
        CarryPassengers();     // (f) passengers aboard follow their boat
    }

    // (a) Keeps a slot only if the map still assigns it to this boat and the citizen is alive,
    // of the boat's kingdom, and Boarding or Aboard. Anyone else is dropped; someone still
    // Boarding/Aboard for this boat is released. Recounts the aboard and soldier tallies.
    private void ValidatePassengers()
    {
        for (int b = 0; b < _boats.Count; b++)
        {
            var boat = _boats[b];
            // Last tick's armed strength, saved before this tick's deaths are counted:
            // ResolveSeaBattles compares the two
            boat.PrevSoldierCount = boat.SoldierCount;
            var list = boat.Passengers;
            if (list.Count == 0) continue; // removed, building and docked boats have none

            int aboard   = 0;
            int soldiers = 0;
            int marching = 0;
            // Backwards, so the swap-remove in DropPassenger only moves an entry already checked
            for (int i = list.Count - 1; i >= 0; i--)
            {
                int slot = list[i];
                ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
                bool keep = _boatOfSlot[slot] == boat.Id && c.Alive && c.CivId == boat.CivId &&
                            IsPassengerState(c.State);
                if (!keep)
                {
                    DropPassenger(boat, i);
                    continue;
                }
                if (c.State != (byte)AgentState.Aboard) continue;
                aboard++;
                if (c.Job == CitizenJob.Soldier) soldiers++;
                if (c.Order == (byte)ArmyOrder.March) marching++;
            }
            boat.AboardCount    = aboard;
            boat.SoldierCount   = soldiers;
            boat.MarchingAboard = marching;
        }
    }

    // (c) Building boats count down; Docked boats check their home harbour still works.
    private void UpdateMooredBoats()
    {
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.State == BoatState.Building)
            {
                // The yard went with the harbour: an unfinished hull is scrapped, not moved
                if (UsableHome(boat) == null)
                {
                    Scrap(boat);
                    continue;
                }
                boat.BuildTicksLeft--;
                if (boat.BuildTicksLeft <= 0) boat.State = BoatState.Docked;
            }
            else if (boat.State == BoatState.Docked)
            {
                var home = EnsureHome(boat);
                if (home == null) continue; // no working harbour of its kingdom on this sea: scrapped

                // Rehomed, or its harbour was rebuilt on a new site: sail to the new dock
                if (boat.Tile != home.DockTile) boat.State = BoatState.Returning;
            }
        }
    }

    // (d) Boats waiting at the dock: take aboard each passenger standing on the pickup tile,
    // then decide whether to sail.
    private void UpdateBoarding()
    {
        for (int b = 0; b < _boats.Count; b++)
        {
            var boat = _boats[b];
            if (boat.State != BoatState.Boarding) continue;

            // Harbour captured, seceded or flooded mid-boarding: the trip is off. The boat is
            // rehomed or scrapped by UpdateMooredBoats next tick.
            if (UsableHome(boat) == null)
            {
                ReleaseAll(boat);
                SetDocked(boat);
                continue;
            }

            // A convoy whose campaign was called off while it was loading (peace, recall):
            // everyone stays home. The released soldiers are on Return and stand down at home.
            if (boat.Mission == BoatMission.Transport && ArmyOrderGone(boat))
            {
                ReleaseAll(boat);
                SetDocked(boat);
                continue;
            }

            int stillBoarding = EmbarkArrivals(boat);

            if (stillBoarding == 0)
            {
                // Nobody left to wait for. Usually that's a full boat. If deaths have shrunk the
                // party below the minimum, waiting can't help, so give up now.
                if (boat.AboardCount >= boat.MinAboard) boat.State = BoatState.Sailing;
                else GiveUpBoarding(boat);
                continue;
            }

            if (_currentTick < boat.BoardingDeadline) continue; // keep waiting

            // Deadline: sail with whoever made it if that's enough, otherwise everyone goes home
            if (boat.AboardCount >= boat.MinAboard)
            {
                ReleaseBoarders(boat);
                boat.State = BoatState.Sailing;
            }
            else
            {
                GiveUpBoarding(boat);
            }
        }
    }

    // Takes aboard every Boarding passenger standing on the boat's pickup tile and done
    // stepping (StepTicks == 0 makes sure the dot has arrived, not just started its last step).
    // Returns how many are still on their way. Shared by harbour boarding and re-embarking.
    private int EmbarkArrivals(Boat boat)
    {
        int stillBoarding = 0;
        var list = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            int slot = list[i];
            ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
            if (c.State != (byte)AgentState.Boarding) continue; // already aboard

            if (c.TileX == boat.PickupTile.x && c.TileY == boat.PickupTile.y && c.StepTicks == 0 &&
                citizenManager.Embark(slot, boat.Tile, boat.Pos))
            {
                // c is a live view of the slot, so it already shows the citizen aboard
                boat.AboardCount++;
                if (c.Job == CitizenJob.Soldier) boat.SoldierCount++;
                if (c.Order == (byte)ArmyOrder.March) boat.MarchingAboard++;
                continue;
            }
            stillBoarding++;
        }
        return stillBoarding;
    }

    // Boarding failed: everyone off, back to Docked. If this was the last boat of a convoy still
    // in play, the campaign is called off too, so the soldiers are recalled cleanly instead of
    // trying to march overseas on foot.
    private void GiveUpBoarding(Boat boat)
    {
        bool transport = boat.Mission == BoatMission.Transport;
        int  army      = boat.ArmyCityId;
        int  civId     = boat.CivId;
        ReleaseAll(boat);
        SetDocked(boat); // clears ArmyCityId, so ConvoyActive below no longer counts this boat
        if (transport && _hasWarSystem && !ConvoyActive(army, civId)) warSystem.CancelArmyOrder(army);
    }

    // Is any boat of this army still loading, at sea or waiting offshore?
    private bool ConvoyActive(int armyCityId, int civId)
    {
        for (int i = 0; i < _boats.Count; i++)
        {
            var b = _boats[i];
            if (b.Mission != BoatMission.Transport || b.ArmyCityId != armyCityId || b.CivId != civId) continue;
            if (b.State == BoatState.Boarding || b.State == BoatState.Sailing || b.State == BoatState.WaitingOffshore)
                return true;
        }
        return false;
    }

    // Has WarSystem dropped this boat's army order (peace, recall, lost target, or an army
    // nobody marches in any more)? Without a WarSystem there are no orders at all.
    private bool ArmyOrderGone(Boat boat) =>
        !_hasWarSystem || warSystem.GetArmyTarget(boat.ArmyCityId) < 0;

    // (d2) Convoy boats waiting off an enemy coast. Re-embarking starts when the army's order
    // is gone (ArmyOrderGone; an army wiped out counts, because WarSystem clears an order
    // nobody marches under) or when a soldier asks for a pickup (RequestPickup). The boat then
    // takes aboard every soldier who reaches the shore tile and sails home when:
    //   • it is full;
    //   • nobody is walking to it and no pickup has been asked for in ReembarkQuietTicks;
    //   • or ReembarkTimeoutTicks have passed. Stragglers are released; if no other boat takes
    //     them, the ordinary rescue moves them home.
    private void UpdateOffshore()
    {
        for (int b = 0; b < _boats.Count; b++)
        {
            var boat = _boats[b];
            if (boat.State != BoatState.WaitingOffshore) continue;

            if (!boat.Reembarking && ArmyOrderGone(boat)) StartReembark(boat);
            if (!boat.Reembarking) continue; // the army is still on campaign: keep waiting

            int  stillBoarding = EmbarkArrivals(boat);
            bool full  = stillBoarding == 0 && boat.Passengers.Count >= settings.BoatCapacity;
            bool quiet = stillBoarding == 0 && _currentTick - boat.LastPickupTick >= ReembarkQuietTicks;
            if (!full && !quiet && _currentTick < boat.ReembarkDeadline) continue;

            ReleaseBoarders(boat); // only does something at the deadline
            boat.Reembarking = false;
            boat.State       = BoatState.Returning; // lands everyone aboard at the home harbour
        }
    }

    private void StartReembark(Boat boat)
    {
        boat.Reembarking      = true;
        boat.ReembarkDeadline = _currentTick + Mathf.Max(0, settings.ReembarkTimeoutTicks);
        boat.LastPickupTick   = _currentTick;
        boat.PickupTile       = boat.ShoreTile; // soldiers walk to the beach, not to a harbour
    }

    // (e) Sailing and returning boats take one tile per BoatTicksPerTile ticks.
    private void MoveBoats()
    {
        for (int b = 0; b < _boats.Count; b++)
        {
            var boat = _boats[b];
            if (boat.IsRemoved) continue;

            // Last tick's position becomes the interpolation start, even for a boat standing still
            boat.PrevPos = boat.Pos;

            // Recall at sea: a convoy none of whose soldiers aboard is still on campaign (peace,
            // recall, lost target) turns round; they land at the home harbour
            if (boat.State == BoatState.Sailing && boat.Mission == BoatMission.Transport && boat.MarchingAboard == 0)
                boat.State = BoatState.Returning;

            if (boat.State == BoatState.Sailing || boat.State == BoatState.Returning)
                MoveBoat(boat);
        }
    }

    private void MoveBoat(Boat boat)
    {
        // Where this leg ends. Home is looked up live: it may have been captured, lost to a
        // flood or rebuilt elsewhere since the boat left, in which case EnsureHome rehomes it.
        Vector2Int target;
        if (boat.State == BoatState.Returning)
        {
            var home = EnsureHome(boat);
            if (home == null) return; // scrapped: no working harbour of its kingdom on this sea
            target = home.DockTile;
        }
        else
        {
            target = boat.DestDock;
        }

        if (boat.StepTicksLeft > 0)
        {
            // Mid-step: finish it. As with walkers, a step once begun is never abandoned.
            AdvanceStep(boat);
        }
        else if (!(boat.SoldierCount > 0 && _hasWarSystem && warSystem.IsBattleTile(boat.Tile, boat.CivId)))
        {
            // (The test above: a boat whose soldiers are fighting on this tile holds position.)
            var result = pathSystem.GetSeaStep(boat.Tile, target, out var next);
            if (result == PathStep.Step)
            {
                BeginStep(boat, next);
            }
            else if (result == PathStep.Unreachable)
            {
                // Can't happen while the sea is fixed and Dispatch checked the sea body;
                // defensive. Outbound: turn back with everyone still aboard; they land at home.
                // Homebound with nowhere to go: scrap it, which releases anyone aboard.
                if (boat.State == BoatState.Sailing) boat.State = BoatState.Returning;
                else Scrap(boat);
                return;
            }
            // Pending: the route map is queued for a later tick; just wait.
            // Arrived: handled below.
        }

        if (boat.StepTicksLeft == 0 && boat.Tile == target) OnReachedTarget(boat);
    }

    // Starts a step onto an adjacent sea tile. As with walkers, Tile changes now (logic always
    // uses Tile) and Pos slides to the new tile's centre over BoatTicksPerTile ticks.
    private void BeginStep(Boat boat, Vector2Int next)
    {
        boat.Tile          = next;
        boat.StepGoal      = new Vector2(next.x + 0.5f, next.y + 0.5f);
        boat.StepTicksLeft = Mathf.Max(1, settings.BoatTicksPerTile); // 0 in the asset would never move
        AdvanceStep(boat); // first slice now, so the move shows this tick (1 tick/tile lands at once)
    }

    // One tick's worth of a step: equal slices, and the last always lands exactly on the goal
    private static void AdvanceStep(Boat boat)
    {
        boat.Pos += (boat.StepGoal - boat.Pos) / boat.StepTicksLeft;
        boat.StepTicksLeft--;
    }

    private void OnReachedTarget(Boat boat)
    {
        if (boat.State == BoatState.Sailing)
        {
            // False = HandleArrival chose the boat's next state itself (sailing on to a re-picked
            // colony site, or waiting offshore for an army)
            if (HandleArrival(boat)) boat.State = BoatState.Returning; // next tick it heads for its home dock
            return;
        }

        // Returning, and at its home dock. A boat that turned back still has its passengers:
        // they step ashore on the harbour tile, which lies right beside this dock.
        var home = UsableHome(boat); // MoveBoat just checked this; never null here
        if (boat.Passengers.Count > 0 && home != null) DisembarkAll(boat, home.HarbourTile);
        else ReleaseAll(boat);
        SetDocked(boat);
    }

    // ── Mission hook ──────────────────────────────────────────────────────────
    // What happens when a Sailing boat reaches its destination dock. Returns true when the voyage
    // is over (OnReachedTarget then sends the boat home), false when this method has already
    // chosen what the boat does next. Each mission has its own case:
    //   • Colony: the settlers land and found a city (ArriveColony).
    //   • Transport: the soldiers land as an army, and the boat waits offshore (ArriveTransport).
    private bool HandleArrival(Boat boat)
    {
        switch (boat.Mission)
        {
            case BoatMission.Colony:
                return ArriveColony(boat);
            case BoatMission.Transport:
                return ArriveTransport(boat);
            default:
                DisembarkAll(boat, boat.ShoreTile);
                return true;
        }
    }

    // A settler boat at its destination. The site is checked again, because it may have been
    // claimed (or a city founded near it) while the boat was at sea:
    //   • still good: everyone steps ashore with no job, and one of them founds the colony
    //     city on the landing tile and becomes its prince;
    //   • taken, first time: re-pick the best site on this sea from here and sail on;
    //   • taken again, or nowhere else: turn back. The settlers stay aboard and land at the
    //     home harbour (OnReachedTarget's turned-back path).
    private bool ArriveColony(Boat boat)
    {
        var civ = civManager.GetCiv(boat.CivId);
        if (civ == null || civ.IsCollapsed)
        {
            // Can't happen (a collapse scraps the kingdom's boats); defensive
            DisembarkAll(boat, boat.ShoreTile);
            return true;
        }

        if (!NavalStrategy.IsColonySiteValid(boat.ColonySite, worldMap, pathSystem, citySystem, settings))
        {
            // The home landmass is excluded as at launch: PickupTile is the port's harbour tile
            if (!boat.ColonyRepicked &&
                NavalStrategy.PickColonySite(pathSystem.GetLandmass(boat.PickupTile), pathSystem.GetSeaBody(boat.Tile),
                                             boat.Tile, worldMap, pathSystem, citySystem, settings, out var newSite))
            {
                boat.ColonyRepicked = true;
                boat.ColonySite     = newSite;
                boat.DestDock       = newSite.Dock;
                boat.ShoreTile      = newSite.Coast;
                return false; // still Sailing: MoveBoat heads for the new dock next tick
            }

            boat.State = BoatState.Returning; // passengers stay aboard
            return true;
        }

        // The founder: the first passenger still aboard. Chosen before disembarking, which
        // empties the passenger list.
        int founder = -1;
        var list    = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            int slot = list[i];
            if (_boatOfSlot[slot] != boat.Id) continue;
            if (citizenManager.GetCitizen(slot).State != (byte)AgentState.Aboard) continue;
            founder = slot;
            break;
        }

        // Everyone ashore first, jobs cleared (their old workplaces are across the sea), so the
        // founder is standing on the landing tile when the city is founded on it
        var shore = boat.ShoreTile;
        DisembarkAll(boat, shore, resetJobs: true);
        if (founder >= 0) citySystem.FoundColony(civ, shore, founder);
        return true;
    }

    // A convoy boat at the landing dock. Soldiers still on campaign (Order March) step ashore
    // with their jobs and orders intact, so FollowOrder marches them on the target. Anyone whose
    // order changed during the voyage (Return, or demobilised) stays aboard. Then:
    //   • nobody left aboard: wait offshore at this dock to carry the army home later (false);
    //   • someone still aboard: sail home with them (true); they land at the home harbour and
    //     finish their Return on foot.
    private bool ArriveTransport(Boat boat)
    {
        var list   = boat.Passengers;
        int landed = 0;
        for (int i = list.Count - 1; i >= 0; i--) // backwards for the swap-removes
        {
            int slot = list[i];
            if (_boatOfSlot[slot] != boat.Id) { DropPassenger(boat, i); continue; } // stale entry

            ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
            if (c.State != (byte)AgentState.Aboard || c.Order != (byte)ArmyOrder.March) continue; // stays aboard

            _boatOfSlot[slot] = NoBoat;
            citizenManager.Disembark(slot, boat.ShoreTile, boat.Pos); // jobs kept: they're an army
            landed++;
            int last = list.Count - 1;
            list[i] = list[last];
            list.RemoveAt(last);
        }
        RecountAboard(boat);

        if (landed > 0 && _hasWarSystem)
        {
            int targetId = warSystem.GetArmyTarget(boat.ArmyCityId);
            var target   = targetId >= 0 ? citySystem.GetCity(targetId) : null;
            if (target != null)
                EventBus.Publish(new ArmyLandedEvent(boat.CivId, target.CivId, target.Name, landed));
        }

        if (boat.AboardCount > 0) return true;

        ReleaseAll(boat); // nobody should be left; clears the list and counts
        boat.State       = BoatState.WaitingOffshore;
        boat.Reembarking = false;
        boat.PickupTile  = boat.ShoreTile;
        return false;
    }

    // Recounts a boat's aboard, soldier and marching tallies from its list
    private void RecountAboard(Boat boat)
    {
        int aboard = 0, soldiers = 0, marching = 0;
        var list = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            ref readonly Citizen c = ref citizenManager.GetCitizen(list[i]);
            if (!c.Alive || c.State != (byte)AgentState.Aboard) continue;
            aboard++;
            if (c.Job == CitizenJob.Soldier) soldiers++;
            if (c.Order == (byte)ArmyOrder.March) marching++;
        }
        boat.AboardCount    = aboard;
        boat.SoldierCount   = soldiers;
        boat.MarchingAboard = marching;
    }

    // ── Sea battles ───────────────────────────────────────────────────────────
    // Fighting itself is WarSystem's ordinary battle pass: passengers aboard stand on the boat's
    // tile, so armed boats that meet fight soldier against soldier, and ocean tiles have no owner,
    // so nobody gets the defender's advantage at sea. This pass only decides which boats sink:
    //   1. A boat that had soldiers aboard, whose kingdom fought on its tile this tick, and that
    //      now has none: it is taken, and everyone still aboard dies.
    //   2. An unarmed boat (empty, or carrying settlers) within one tile of an armed boat of a
    //      kingdom at war with its own: it is run down, and everyone aboard dies.
    // Rule 2 checks every armed boat against every boat: O(armed × boats), and armed boats are few.
    private void ResolveSeaBattles()
    {
        if (!_hasWarSystem) return;

        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (boat.IsRemoved || boat.PrevSoldierCount == 0 || boat.SoldierCount > 0) continue;
            if (warSystem.IsBattleTile(boat.Tile, boat.CivId)) Sink(boat, -1); // who won the fight isn't tracked
        }

        for (int a = 0; a < _boats.Count; a++)
        {
            var armed = _boats[a];
            if (armed.IsRemoved || armed.SoldierCount == 0) continue;
            for (int b = 0; b < _boats.Count; b++)
            {
                var prey = _boats[b];
                if (prey.IsRemoved || prey.SoldierCount > 0 || prey.CivId == armed.CivId) continue;
                var d = prey.Tile - armed.Tile;
                if (Mathf.Abs(d.x) > 1 || Mathf.Abs(d.y) > 1) continue; // outside the 3×3 block
                if (warSystem.AreAtWar(armed.CivId, prey.CivId)) Sink(prey, armed.CivId);
            }
        }
    }

    // Sends a boat to the bottom: everyone aboard dies (KillCitizen does the population
    // bookkeeping); anyone still walking to it is released.
    // sunkByCivId is only for the event log (-1 = unknown).
    private void Sink(Boat boat, int sunkByCivId)
    {
        bool wasArmed = boat.SoldierCount > 0 || boat.PrevSoldierCount > 0; // read before the counts are zeroed
        int  drowned  = 0;
        var  list     = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            int slot = list[i];
            if (_boatOfSlot[slot] != boat.Id) continue;
            _boatOfSlot[slot] = NoBoat;

            ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
            if (c.Alive && c.State == (byte)AgentState.Aboard) { citizenManager.KillCitizen(slot); drowned++; }
            else                                                citizenManager.ReleasePassenger(slot);
        }
        list.Clear();
        boat.AboardCount    = 0;
        boat.SoldierCount   = 0;
        boat.MarchingAboard = 0;
        boat.State          = BoatState.Sunk;
        boat.Mission        = BoatMission.None;
        boat.StepTicksLeft  = 0;
        EventBus.Publish(new BoatSunkEvent(boat.CivId, sunkByCivId, drowned, wasArmed));
    }

    // (f) Passengers aboard take the boat's tile and position, so the battle pass finds soldiers
    // at sea and the citizen data never drifts away from the boat.
    private void CarryPassengers()
    {
        for (int b = 0; b < _boats.Count; b++)
        {
            var boat = _boats[b];
            if (boat.IsRemoved || boat.AboardCount == 0) continue;
            citizenManager.MovePassengers(boat.Passengers, boat.Tile, boat.Pos);
        }
    }

    // ── Collapse ──────────────────────────────────────────────────────────────

    // A fallen kingdom's boats go with it. CitizenManager has already freed its citizens (it
    // subscribed earlier, so its handler ran first); Scrap only clears their map entries.
    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        for (int i = 0; i < _boats.Count; i++)
        {
            var boat = _boats[i];
            if (!boat.IsRemoved && boat.CivId == e.CivId) Scrap(boat);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static bool IsPassengerState(byte state) =>
        state == (byte)AgentState.Boarding || state == (byte)AgentState.Aboard;

    private bool TouchesOtherLandmass(int seaBody) =>
        (uint)seaBody < (uint)_seaBodyLandmasses.Length && _seaBodyLandmasses[seaBody] >= 2;

    // The boat's home city if it is still its kingdom's and its harbour works; otherwise null
    private City UsableHome(Boat boat)
    {
        var home = citySystem.GetCity(boat.HomeCityId); // null for a destroyed city
        return home != null && home.CivId == boat.CivId && IsHarbourUsable(home) ? home : null;
    }

    // The boat's home, or a new one if it was lost (captured, seceded, destroyed or flooded):
    // the nearest working harbour of the boat's kingdom on the same sea. With none, the boat is
    // scrapped and this returns null. O(cities), but only when a home is actually lost.
    private City EnsureHome(Boat boat)
    {
        var home = UsableHome(boat);
        if (home != null) return home;

        City best    = null;
        int  bestSqr = int.MaxValue;
        var  cities  = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.CivId != boat.CivId || !IsHarbourUsable(city)) continue;
            if (!pathSystem.SameSeaBody(boat.Tile, city.DockTile)) continue;
            int sqr = (city.DockTile - boat.Tile).sqrMagnitude;
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            best    = city;
        }

        if (best == null)
        {
            Scrap(boat);
            return null;
        }
        boat.HomeCityId = best.Id;
        return best;
    }

    private static void SetDocked(Boat boat)
    {
        boat.State       = BoatState.Docked;
        boat.Mission     = BoatMission.None;
        boat.ArmyCityId  = -1;    // no longer part of any convoy
        boat.Reembarking = false;
    }

    // Removes a boat for good, releasing anyone still on it (at sea, CitizenManager's rescue
    // then puts them on their kingdom's nearest tile).
    private void Scrap(Boat boat)
    {
        ReleaseAll(boat);
        boat.State         = BoatState.Sunk;
        boat.Mission       = BoatMission.None;
        boat.StepTicksLeft = 0;
    }

    // Takes passenger i off the list. Only a slot the map still assigns to this boat is
    // cleared and released; a slot since given to another boat is just forgotten here.
    private void DropPassenger(Boat boat, int index)
    {
        var list = boat.Passengers;
        int slot = list[index];
        if (_boatOfSlot[slot] == boat.Id)
        {
            _boatOfSlot[slot] = NoBoat;
            ReleaseOne(boat, slot);
        }
        // Swap-remove: the last entry fills the gap, so nothing shifts
        int last = list.Count - 1;
        list[index] = list[last];
        list.RemoveAt(last);
    }

    // Everyone off: those still walking to the boat stop where they are; those aboard step
    // ashore if the boat lies beside land (ReleaseOne)
    private void ReleaseAll(Boat boat)
    {
        var list = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            int slot = list[i];
            if (_boatOfSlot[slot] != boat.Id) continue; // since given to another boat
            _boatOfSlot[slot] = NoBoat;
            ReleaseOne(boat, slot);
        }
        list.Clear();
        boat.AboardCount  = 0;
        boat.SoldierCount = 0;
    }

    // Frees one passenger (the caller has already cleared _boatOfSlot). Someone aboard stands on
    // the boat's water tile, so plain ReleasePassenger would leave them in the sea for the rescue
    // to teleport. Instead they step ashore: onto the home harbour tile when the boat is moored
    // beside it, or onto the landing beach when it lies off one. Only a boat lost mid-ocean
    // (scrapped at sea) leaves its passengers to the rescue.
    private void ReleaseOne(Boat boat, int slot)
    {
        ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
        if (c.Alive && c.State == (byte)AgentState.Aboard)
        {
            var home = citySystem.GetCity(boat.HomeCityId);
            if (home != null && home.HasHarbour && IsBeside(boat.Tile, home.HarbourTile) &&
                pathSystem.IsWalkable(home.HarbourTile))
            { citizenManager.Disembark(slot, home.HarbourTile, boat.Pos); return; }
            if (boat.Mission != BoatMission.None && IsBeside(boat.Tile, boat.ShoreTile) &&
                pathSystem.IsWalkable(boat.ShoreTile))
            { citizenManager.Disembark(slot, boat.ShoreTile, boat.Pos); return; }
        }
        citizenManager.ReleasePassenger(slot); // does nothing for the dead or anyone not Boarding/Aboard
    }

    // Within one tile, diagonals included (the 3×3 block around a)
    private static bool IsBeside(Vector2Int a, Vector2Int b) =>
        Mathf.Abs(a.x - b.x) <= 1 && Mathf.Abs(a.y - b.y) <= 1;

    // At the boarding deadline: those who haven't reached the boat are released and stay behind
    private void ReleaseBoarders(Boat boat)
    {
        var list = boat.Passengers;
        for (int i = list.Count - 1; i >= 0; i--) // backwards for DropPassenger's swap-remove
        {
            if (citizenManager.GetCitizen(list[i]).State == (byte)AgentState.Boarding)
                DropPassenger(boat, i);
        }
    }

    // Everyone aboard steps ashore on `shore`, appearing to walk off the boat; anyone somehow
    // still Boarding is released instead. resetJobs: settlers landing in a new place lose their
    // old job, workplace and army, or they would try to commute back across the sea.
    // `= false` makes the parameter optional, so the existing two-argument calls are unchanged.
    private void DisembarkAll(Boat boat, Vector2Int shore, bool resetJobs = false)
    {
        var list = boat.Passengers;
        for (int i = 0; i < list.Count; i++)
        {
            int slot = list[i];
            if (_boatOfSlot[slot] != boat.Id) continue;
            _boatOfSlot[slot] = NoBoat;

            ref readonly Citizen c = ref citizenManager.GetCitizen(slot);
            if (c.Alive && c.State == (byte)AgentState.Aboard) citizenManager.Disembark(slot, shore, boat.Pos, resetJobs);
            else                                                citizenManager.ReleasePassenger(slot);
        }
        list.Clear();
        boat.AboardCount  = 0;
        boat.SoldierCount = 0;
    }
}

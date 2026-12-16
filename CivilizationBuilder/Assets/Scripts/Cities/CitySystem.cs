using System.Collections.Generic;
using UnityEngine;

// What CitySystem.CaptureCity did. CapturedLastCity tells the caller (WarSystem) that the
// loser now has no city, land or people left and should be collapsed.
public enum CaptureResult { Failed, Captured, CapturedLastCity }

// Owns every City: founding, district (tile → city) assignment, per-city loyalty
// aggregates, secession and capture. The only class that creates or mutates City instances.
//
// How the pieces fit:
//   • Founding   — when a kingdom claims a tile far from all its cities, the nearest
//                  citizen founds a city there and becomes its prince.
//   • Districts  — every owned tile is administered by the kingdom's nearest city.
//   • Loyalty    — CitizenManager updates each citizen's loyalty in its time-sliced sweep,
//                  pulling it toward the citizen's city's LoyaltyTarget (computed here from
//                  corruption, famine, war, distance from the capital, and the prince).
//                  It reports a sample per citizen; when the sweep completes we fold the
//                  samples into each city's average.
//   • Secession  — a non-capital city in sustained unrest whose prince is more ambitious
//                  than loyal breaks away, and every other restless city of the kingdom
//                  whose prince would also rebel goes with it: one new kingdom, not many.
//                  The least greedy rebel prince is crowned and their city becomes the
//                  capital; the other princes keep their cities. Disloyal residents join
//                  the rebels; loyal ones walk back to the old kingdom.
//   • Conquest   — WarSystem calls CaptureCity when a siege completes: the city and its
//                  district change hands, its prince is removed, disloyal residents join the
//                  conqueror. A captured capital's throne moves to the loser's most populous
//                  remaining city; a kingdom's last city takes all its land and people with it.
public class CitySystem : MonoBehaviour
{
    [SerializeField] private GameSettings        settings;
    [SerializeField] private WorldMap            worldMap;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private CitizenManager      citizenManager;

    // ── Loyalty target weights (points on the 0–100 loyalty scale) ────────────
    private const float CorruptionWeight    = 0.30f; // × corruption (0–100) → up to −30
    private const float FaminePenalty       = 20f;   // kingdom is losing food
    private const float WarPenalty          = 8f;    // kingdom is at war
    private const float CapitalBonus        = 10f;   // the seat of power is the most loyal place
    private const float DistancePenaltyRate = 0.8f;  // per tile between city and capital…
    private const float DistancePenaltyMax  = 20f;   // …capped here
    private const float PrinceInfluence     = 20f;   // × (fealty − ambition) → −20 … +20

    // Residents with loyalty below this side with a seceding prince. Tuned with
    // CitizenManager.PersonalLoyaltyBias so that a rebelling city (average ≈ 30) still has
    // a loyal minority who refuse and walk back to the old kingdom.
    private const int   DefectionThreshold       = 40;
    // Spark Rebellion: loyalty stripped from the target city's residents before it secedes
    private const int   SparkRebellionLoyaltyHit = 15;
    // Fraction of corruption the parent keeps after a secession (the schism vents pressure)
    private const float PostSecessionCorruption  = 0.5f;

    // Loyalty-target bonus every city of a new rebel kingdom starts with, fading by the decay
    // below each sweep (30 sweeps to nothing). Without it the rebels' own ambitious princes
    // would splinter the new kingdom almost at once.
    private const float NewAllegianceBonus         = 30f;
    private const float NewAllegianceDecayPerSweep = 1f;

    // ── Job board tuning ──────────────────────────────────────────────────────
    private const int   FirstYieldJob          = (int)CitizenJob.Farmer;  // yield jobs are the
    private const int   LastYieldJob           = (int)CitizenJob.Scholar; // contiguous range 1–4
    private const float GoodWorkTileYield      = 1f;   // a tile is a workplace for a job at this yield or better
    private const float FarmerWeight           = 2f;   // food is staffed ahead of everything else…
    private const float FamineFarmerBoost      = 2f;   // …and doubly so when the kingdom is hungry
    private const float LazyIndustriousness    = 0.25f;
    private const float AggressiveSoldierTrait = 0.6f;
    private const float SoldierPreference      = 0.5f;

    // Sentinel work tile meaning "no fixed workplace" (stored as WorkX = -1 on the citizen)
    public static readonly Vector2Int NoWorkTile = new(-1, -1);

    // Scratch arrays for UpdateKingdomWorkforce — fields so the sweep doesn't allocate
    private readonly int[] _workerTotals   = new int[CitizenJobs.Count];
    private readonly int[] _capacityTotals = new int[CitizenJobs.Count];

    private static readonly string[] NamePrefixes =
        { "Ash", "Bel", "Cor", "Dun", "Elm", "Fair", "Gold", "High", "Iron", "King",
          "Lake", "Mar", "North", "Oak", "Port", "Red", "Stone", "Thorn", "West", "Wolf" };
    private static readonly string[] NameSuffixes =
        { "ford", "haven", "burg", "mouth", "stead", "ton", "wick", "gate", "fell", "watch", "hold", "moor" };

    private readonly List<City> _cities = new();

    // True while Secede() or CaptureCity() is moving tiles to another civ. CivilizationManager
    // publishes a CivExpandedEvent per tile during that hand-over; this flag stops OnCivExpanded
    // from re-districting them or founding cities on them (they keep their CityId).
    private bool _secessionInProgress;

    // Scratch lists for CaptureCity, kept as fields so a capture doesn't allocate
    private readonly List<Vector2Int> _captureTiles  = new();
    private readonly List<Vector2Int> _keptCityTiles = new();

    // Every city ever created, including destroyed ones (check IsDestroyed). City.Id is
    // its index here, so ids stay valid forever.
    public IReadOnlyList<City> Cities => _cities;

    // Subscribes in Awake (not an Initialize() called by GameManager) because it only
    // reacts to events and needs no ordered start-up — same pattern as WorldRenderer.
    private void Awake()
    {
        EventBus.Subscribe<CivExpandedEvent>(OnCivExpanded);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<CivRelocatedEvent>(OnCivRelocated);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<CivExpandedEvent>(OnCivExpanded);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<CivRelocatedEvent>(OnCivRelocated);
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    // The city administering a tile, or null. Validates the cached TileInfo.CityId:
    // it can be stale after a tile changes hands or a city is destroyed.
    public City GetCityAt(Vector2Int tile, int civId)
    {
        var info = worldMap.GetTile(tile);
        if (info == null || info.OwnerCivId != civId) return null;
        if (info.CityId < 0 || info.CityId >= _cities.Count) return null;

        var city = _cities[info.CityId];
        return !city.IsDestroyed && city.CivId == civId ? city : null;
    }

    // A city by id, or null if the id is out of range or the city has been destroyed.
    // Ids are list indices and never reused, so this is a plain index lookup.
    public City GetCity(int id)
    {
        if (id < 0 || id >= _cities.Count) return null;
        var city = _cities[id];
        return city.IsDestroyed ? null : city;
    }

    public int CountCities(int civId)
    {
        int count = 0;
        foreach (var city in _cities)
            if (!city.IsDestroyed && city.CivId == civId) count++;
        return count;
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnCivExpanded(CivExpandedEvent e)
    {
        if (_secessionInProgress) return;

        var civ = civManager.GetCiv(e.CivId);
        if (civ == null || civ.IsCollapsed) return;

        // First tile a kingdom ever claims: its capital becomes its first city
        if (CountCities(civ.Id) == 0)
            CreateCity(civ, civ.Capital, isCapital: true, governor: null);

        var nearest = FindNearestCity(civ.Id, e.Tile, out float distance);
        if (nearest == null) return;

        // Far from every existing city and enough people to support another → found one here.
        // `distance` is to the nearest city on this tile's island (FindNearestCity), so a tile
        // on a colony's island is measured to the colony, not to the cities back home.
        if (distance >= settings.CityFoundingDistance &&
            civ.Population >= settings.CityMinPopulation * CountCities(civ.Id) &&
            TryFoundCity(civ, e.Tile))
            return; // founding re-districts the whole kingdom, including this tile

        var info = worldMap.GetTile(e.Tile);
        if (info != null) info.CityId = nearest.Id;
    }

    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        // The civ is gone — its cities go with it. (CitizenManager kills the notables.)
        foreach (var city in _cities)
            if (city.CivId == e.CivId) city.IsDestroyed = true;
    }

    // The kingdom moved off its mountain: the capital city moves with it. The civ owns no
    // tiles at this moment; the CivExpandedEvents that follow district the new land to it.
    // Non-capital cities are left alone — OnTick destroys them once it sees their tile is gone.
    private void OnCivRelocated(CivRelocatedEvent e)
    {
        foreach (var city in _cities)
        {
            if (city.CivId != e.CivId || !city.IsCapital || city.IsDestroyed) continue;
            city.Tile = e.To;
            return;
        }
    }

    private void OnTick(TickEvent e)
    {
        // A non-capital city whose own tile is no longer held by its kingdom has fallen
        // (usually a flood). Capitals are exempt. A captured capital stops being one
        // (CaptureCity moves the throne first), so a capital only loses its tile to a flood,
        // and it stays put.
        for (int i = 0; i < _cities.Count; i++) // index loop: DestroyCity doesn't resize the list
        {
            var city = _cities[i];
            if (city.IsDestroyed || city.IsCapital) continue;
            if (worldMap.GetTile(city.Tile)?.OwnerCivId == city.CivId) continue;
            DestroyCity(city);
        }
    }

    // ── Founding ──────────────────────────────────────────────────────────────

    private bool TryFoundCity(Civilization civ, Vector2Int tile)
    {
        // Whoever founds the city rules it: the nearest citizen walks to the site and
        // becomes its prince. No citizens to spare → no city.
        var founder = citizenManager.PromoteNearestCitizen(civ, tile, NotableRole.Prince);
        if (founder == null) return false;

        var city = CreateCity(civ, tile, isCapital: false, governor: founder);
        EventBus.Publish(new CityFoundedEvent(civ.Id, city.Name, founder.Name, tile));
        return true;
    }

    // Settlers from overseas found a city where they landed (BoatSystem, on a Colony boat's
    // arrival). founderSlot is one of the settlers, standing on `tile`; they become its prince.
    // The tile and its free neighbours are claimed first. Returns the city, or null if the tile
    // can't be settled (owned, water, impassable) or the kingdom is gone.
    public City FoundColony(Civilization civ, Vector2Int tile, int founderSlot)
    {
        if (civ == null || civ.IsCollapsed) return null;
        var info = worldMap.GetTile(tile);
        if (info == null || info.Data == null || !info.Data.IsLand || !info.Data.IsPassable ||
            info.OwnerCivId != -1) return null;

        // Same guard as Secede: OnCivExpanded skips these tiles, so it neither districts them to
        // a city back home nor founds a city here itself (TryFoundCity would teleport some other
        // citizen in as prince). CreateCity districts them below. try/finally clears the flag
        // even if something throws.
        _secessionInProgress = true;
        try
        {
            civManager.ClaimColony(civ, tile);
        }
        finally
        {
            _secessionInProgress = false;
        }

        // The founder is promoted where they stand. If they died in between (they can't: nothing
        // runs between landing and founding, but defensively) the nearest citizen takes over.
        var founder = citizenManager.PromoteCitizen(founderSlot, civ, NotableRole.Prince)
                   ?? citizenManager.PromoteNearestCitizen(civ, tile, NotableRole.Prince); // `??` = use the right side if the left is null

        var city = CreateCity(civ, tile, isCapital: false, governor: founder);

        // A colony starts out hopeful. Reuses the rebel kingdoms' bonus field, which already
        // fades by NewAllegianceDecayPerSweep each sweep.
        city.NewAllegianceBonus = settings.ColonyFoundingLoyaltyBonus;
        city.LoyaltyTarget      = ComputeLoyaltyTarget(city, civ);
        city.Loyalty            = city.LoyaltyTarget;

        EventBus.Publish(new CityFoundedEvent(civ.Id, city.Name, founder?.Name ?? "", tile, isColony: true));
        return city;
    }

    private City CreateCity(Civilization civ, Vector2Int tile, bool isCapital, Notable governor)
    {
        var city = new City(_cities.Count, GenerateCityName(), tile, civ.Id, isCapital)
        {
            Governor = governor, // object initializer: sets properties right after the constructor runs
        };
        _cities.Add(city);

        city.LoyaltyTarget = ComputeLoyaltyTarget(city, civ);
        city.Loyalty       = city.LoyaltyTarget;

        AssignDistricts(civ);
        return city;
    }

    private void DestroyCity(City city)
    {
        city.IsDestroyed = true;
        if (city.Governor != null) citizenManager.KillNotable(city.Governor);
        EventBus.Publish(new CityLostEvent(city.CivId, city.Name));

        // Its surviving tiles fall under the kingdom's remaining cities
        var civ = civManager.GetCiv(city.CivId);
        if (civ != null && !civ.IsCollapsed) AssignDistricts(civ);
    }

    // Re-districts a whole kingdom: every owned tile goes to its nearest city.
    // O(tiles × cities) — only run when the set of cities changes, never per tick.
    private void AssignDistricts(Civilization civ)
    {
        foreach (var pos in civ.Territory)
        {
            var info = worldMap.GetTile(pos);
            if (info == null) continue;
            var nearest = FindNearestCity(civ.Id, pos, out _); // `out _` discards the distance
            info.CityId = nearest != null ? nearest.Id : -1;
        }
    }

    // The kingdom's nearest living city to `tile`, preferring cities on the same island: a coast
    // tile at home must never be districted to a colony across the strait just because the
    // colony is closer. Falls back to the nearest city anywhere only when the kingdom has no
    // city on that island. TileInfo.IslandId is used rather than PathSystem's landmass because
    // it covers mountains too, and kingdoms own mountain tiles.
    private City FindNearestCity(int civId, Vector2Int tile, out float distance)
    {
        // `?.` gives a nullable int (null off-map); `?? -1` turns that into "no island"
        int island = worldMap.GetTile(tile)?.IslandId ?? -1;

        City best        = null;
        int  bestSqr     = int.MaxValue;
        City bestHere    = null; // nearest on the same island
        int  bestHereSqr = int.MaxValue;
        foreach (var city in _cities)
        {
            if (city.IsDestroyed || city.CivId != civId) continue;
            int sqr = (city.Tile - tile).sqrMagnitude;
            if (sqr < bestSqr)
            {
                bestSqr = sqr;
                best    = city;
            }
            // The island lookup only for a city that would beat the current same-island best
            if (island >= 0 && sqr < bestHereSqr && worldMap.GetTile(city.Tile)?.IslandId == island)
            {
                bestHereSqr = sqr;
                bestHere    = city;
            }
        }

        if (bestHere != null)
        {
            best    = bestHere;
            bestSqr = bestHereSqr;
        }
        distance = best != null ? Mathf.Sqrt(bestSqr) : float.MaxValue;
        return best;
    }

    private static string GenerateCityName() =>
        NamePrefixes[Random.Range(0, NamePrefixes.Length)] +
        NameSuffixes[Random.Range(0, NameSuffixes.Length)];

    // ── Loyalty ───────────────────────────────────────────────────────────────

    // Called by CitizenManager for each citizen it processes during the sweep, after it has
    // updated that citizen's loyalty and job
    public void ReportSample(City city, int loyalty, CitizenJob job)
    {
        city.SampleCount++;
        city.SampleLoyaltySum += loyalty;
        city.SampleJobs[(int)job]++;
    }

    // Called by CitizenManager when its time-sliced sweep has visited every citizen once.
    // Folds the samples into city stats, posts the next job board, refreshes loyalty
    // targets, then resolves secessions.
    public void CompleteLoyaltySweep()
    {
        List<City> seceding = null; // allocated only on the rare sweep where a city rebels

        SurveyDistricts();

        for (int i = 0; i < _cities.Count; i++)
        {
            var city = _cities[i];
            if (city.IsDestroyed) continue;

            var civ = civManager.GetCiv(city.CivId);
            if (civ == null || civ.IsCollapsed) continue;

            city.Population = city.SampleCount;
            // An empty city keeps its last average rather than snapping to 0
            if (city.SampleCount > 0)
                city.Loyalty = (float)city.SampleLoyaltySum / city.SampleCount;
            city.SampleCount      = 0;
            city.SampleLoyaltySum = 0;

            // The sweep's head-count replaces the running Occupied tally. The tally is
            // adjusted live as citizens take and leave jobs, but it can't see deaths or
            // people who moved away — the census corrects that drift every sweep.
            for (int j = 0; j < CitizenJobs.Count; j++)
            {
                city.Occupied[j]   = city.SampleJobs[j];
                city.SampleJobs[j] = 0;
            }
            PostJobBoard(city, civ);

            // A prince who died is succeeded by a citizen of the city
            bool newPrince = false;
            if (!city.IsCapital && (city.Governor == null || !city.Governor.IsAlive))
            {
                city.Governor = citizenManager.PromoteNearestCitizen(civ, city.Tile, NotableRole.Prince);
                newPrince     = city.Governor != null; // null = no citizens left to appoint
            }

            // Goodwill toward a new king fades a little each sweep (never below 0). Decayed
            // before the target is computed so this sweep already uses the lower value.
            city.NewAllegianceBonus = Mathf.Max(0f, city.NewAllegianceBonus - NewAllegianceDecayPerSweep);
            city.LoyaltyTarget      = ComputeLoyaltyTarget(city, civ);

            // The capital never secedes (a disloyal capital would be a coup — not modelled yet)
            if (city.IsCapital) { city.UnrestSweeps = 0; continue; }

            // A newly appointed prince gets a fresh start: skipping the update below keeps the
            // count at 0, so they must sit through the full SecessionUnrestSweeps before they can
            // rebel, and at 0 the city can neither trigger nor join a rebellion this sweep.
            if (newPrince) { city.UnrestSweeps = 0; continue; }

            // Unrest needs people: a freshly founded city with no residents yet can't be restless
            city.UnrestSweeps = city.Population > 0 && city.Loyalty < settings.SecessionLoyaltyThreshold
                ? city.UnrestSweeps + 1
                : 0;

            if (city.UnrestSweeps >= settings.SecessionUnrestSweeps && PrinceWouldRebel(city))
                (seceding ??= new List<City>()).Add(city); // `??=` creates the list on first use
        }

        UpdateKingdomWorkforce();

        if (seceding == null) return;

        // One rebellion per kingdom per sweep, so a kingdom can't shatter in a single tick.
        // Secede takes every willing city along, so a later entry in `seceding` may already
        // belong to the new kingdom. Adding the rebel's id to the set skips such a city,
        // rather than letting it rebel against the king it has just crowned.
        var splitThisSweep = new HashSet<int>();
        foreach (var city in seceding)
        {
            if (!splitThisSweep.Add(city.CivId)) continue; // Add returns false if the id was already present
            var rebel = Secede(city);
            if (rebel != null) splitThisSweep.Add(rebel.Id);
        }
    }

    private static bool PrinceWouldRebel(City city) =>
        city.Governor != null && city.Governor.IsAlive &&
        city.Governor.TraitAmbition > city.Governor.TraitFealty;

    private float ComputeLoyaltyTarget(City city, Civilization civ)
    {
        float target = settings.LoyaltyBase;

        target -= civ.Corruption * CorruptionWeight;
        if (civ.FoodIncome < 0f)     target -= FaminePenalty;
        if (civ.AtWarWith.Count > 0) target -= WarPenalty;

        if (city.IsCapital)
        {
            target += CapitalBonus;
        }
        else
        {
            float distance = Vector2Int.Distance(city.Tile, civ.Capital);
            target -= Mathf.Min(DistancePenaltyMax, distance * DistancePenaltyRate);

            // A loyal prince steadies his city; an ambitious one stirs it up
            if (city.Governor != null && city.Governor.IsAlive)
                target += (city.Governor.TraitFealty - city.Governor.TraitAmbition) * PrinceInfluence;
        }

        // A city that has just joined a new kingdom gives its new king the benefit of the doubt
        target += city.NewAllegianceBonus;

        return Mathf.Clamp(target, 0f, 100f);
    }

    // ── Jobs ──────────────────────────────────────────────────────────────────
    //
    // The city, not the citizen, decides how much of each kind of work is on offer:
    //   1. SurveyDistricts  — total each district's terrain yields → Capacity per job.
    //   2. PostJobBoard     — share the city's residents out across the jobs → Openings.
    //   3. ReviewJob        — each citizen, on their sweep visit, keeps their job, loses it
    //                         (job over-subscribed), or takes the opening most short of hands.
    // Citizens never score every possible task themselves, which keeps this cheap at 10,000.

    // Totals every district's yields and collects the tiles that suit each job.
    // One pass over all owned tiles, once per sweep.
    private void SurveyDistricts()
    {
        foreach (var city in _cities)
        {
            if (city.IsDestroyed) continue;
            for (int j = 0; j < CitizenJobs.Count; j++)
            {
                city.DistrictYield[j] = 0f;
                city.WorkTiles[j].Clear();
            }
        }

        foreach (var civ in civManager.ActiveCivs)
        {
            foreach (var pos in civ.Territory)
            {
                var info = worldMap.GetTile(pos);
                if (info?.Data == null) continue;
                if (info.CityId < 0 || info.CityId >= _cities.Count) continue;

                var city = _cities[info.CityId];
                if (city.IsDestroyed || city.CivId != civ.Id) continue;

                AddTileToJob(city, CitizenJob.Farmer,   info.Data.FoodYield,       pos);
                AddTileToJob(city, CitizenJob.Labourer, info.Data.ProductionYield, pos);
                AddTileToJob(city, CitizenJob.Merchant, info.Data.GoldYield,       pos);
                AddTileToJob(city, CitizenJob.Scholar,  info.Data.ScienceYield,    pos);
            }
        }
    }

    private static void AddTileToJob(City city, CitizenJob job, float yield, Vector2Int pos)
    {
        city.DistrictYield[(int)job] += yield;
        // Only tiles that are actually good at this (yield ≥ 1) become workplaces, so farmers
        // gather on plains and labourers in forests rather than everyone working everywhere.
        if (yield >= GoodWorkTileYield) city.WorkTiles[(int)job].Add(pos);
    }

    private void PostJobBoard(City city, Civilization civ)
    {
        int workforce = city.Population;

        // Soldiers are called up first: a fixed share of residents, larger in wartime
        float soldierShare = civ.AtWarWith.Count > 0 ? settings.SoldierShareWar : settings.SoldierSharePeace;
        int   soldiers     = Mathf.RoundToInt(workforce * soldierShare);

        // A city under siege can't call anyone up: the garrison it had when the enemy arrived is
        // all it gets until the siege lifts. Occupied is this sweep's census here (counting its
        // army abroad), so this only stops NEW hires. Min, not a straight replacement, so a
        // shrinking city still lays off down to its normal share.
        if (city.UnderAttack)
            soldiers = Mathf.Min(soldiers, city.Occupied[(int)CitizenJob.Soldier]);

        city.Capacity[(int)CitizenJob.Soldier] = soldiers;
        city.Openings[(int)CitizenJob.Soldier] = soldiers;

        int remaining = workforce - soldiers;

        // Capacity: how many workers each job could usefully employ here.
        // Demand:   capacity weighted by need — food comes first, doubly so in a famine.
        bool  hungry      = civ.FoodIncome <= 0f || civ.FamineTicks > 0;
        float totalDemand = 0f;
        for (int j = FirstYieldJob; j <= LastYieldJob; j++)
        {
            city.Capacity[j] = Mathf.CeilToInt(city.DistrictYield[j] * settings.WorkersPerYieldPoint);
            totalDemand     += city.Capacity[j] * JobWeight(j, hungry);
        }

        // Share the remaining workforce out in proportion to demand, never past capacity
        int assigned = 0;
        for (int j = FirstYieldJob; j <= LastYieldJob; j++)
        {
            int share = totalDemand > 0f
                ? Mathf.FloorToInt(remaining * city.Capacity[j] * JobWeight(j, hungry) / totalDemand)
                : 0;
            city.Openings[j] = Mathf.Min(city.Capacity[j], share);
            assigned        += city.Openings[j];
        }

        // Rounding (and jobs that hit capacity) leave people over — give them to whichever
        // jobs still have room, farmers first. Anyone left after that is unemployed.
        int left = remaining - assigned;
        for (int j = FirstYieldJob; j <= LastYieldJob && left > 0; j++)
        {
            int extra = Mathf.Min(left, city.Capacity[j] - city.Openings[j]);
            city.Openings[j] += extra;
            left             -= extra;
        }
    }

    private static float JobWeight(int job, bool hungry)
    {
        if (job != (int)CitizenJob.Farmer) return 1f;
        return hungry ? FarmerWeight * FamineFarmerBoost : FarmerWeight;
    }

    // Called by CitizenManager for each citizen on their sweep visit. Returns the job the
    // citizen holds afterwards; workTile is updated when they take a new one.
    // `roll` is a per-citizen random number so two citizens don't make identical choices.
    public CitizenJob ReviewJob(City city, CitizenJob current, float aggression, float industriousness,
                                uint roll, ref Vector2Int workTile)
    {
        if (current != CitizenJob.None)
        {
            // Still wanted → carry on
            if (city.Occupied[(int)current] <= city.Openings[(int)current]) return current;

            // More hands than openings (the city shrank, or its needs changed) → laid off
            city.Occupied[(int)current]--;
            city.Occupied[(int)CitizenJob.None]++;
        }

        // The idle take their time: unindustrious citizens skip half their chances to sign on
        if (industriousness < LazyIndustriousness && (roll & 1u) == 0u) return CitizenJob.None;

        // Take the job most short of hands, relative to how many it wants
        CitizenJob best      = CitizenJob.None;
        float      bestScore = 0f;
        for (int j = FirstYieldJob; j <= (int)CitizenJob.Soldier; j++)
        {
            int gap = city.Openings[j] - city.Occupied[j];
            if (gap <= 0) continue;

            float score = (float)gap / city.Openings[j];
            // The aggressive are drawn to soldiering
            if (j == (int)CitizenJob.Soldier && aggression > AggressiveSoldierTrait) score += SoldierPreference;

            if (score <= bestScore) continue;
            bestScore = score;
            best      = (CitizenJob)j;
        }
        if (best == CitizenJob.None) return CitizenJob.None;

        city.Occupied[(int)best]++;
        city.Occupied[(int)CitizenJob.None] = Mathf.Max(0, city.Occupied[(int)CitizenJob.None] - 1);
        workTile = PickWorkTile(city, best, roll);
        return best;
    }

    // Where a new worker goes: a random good tile for the job in this district. Scholars
    // (no tile yields ≥ 1 science) and any job with no good tiles work at the city itself.
    // Soldiers get NoWorkTile — they patrol the kingdom rather than stand at a post.
    private static Vector2Int PickWorkTile(City city, CitizenJob job, uint roll)
    {
        if (job == CitizenJob.Soldier) return NoWorkTile;

        var tiles = city.WorkTiles[(int)job];
        if (tiles.Count == 0) return city.Tile;
        return tiles[(int)((roll >> 8) % (uint)tiles.Count)];
    }

    // Rolls every city's job figures up to its kingdom: head-counts for the UI and military
    // strength, and staffing levels (workers ÷ capacity) that ResourceSystem scales income by.
    private void UpdateKingdomWorkforce()
    {
        foreach (var civ in civManager.ActiveCivs)
        {
            for (int j = 0; j < CitizenJobs.Count; j++)
            {
                _workerTotals[j]   = 0;
                _capacityTotals[j] = 0;
            }

            bool anyResidents = false;
            int  cityCount    = 0;
            foreach (var city in _cities)
            {
                if (city.IsDestroyed || city.CivId != civ.Id) continue;
                cityCount++;
                if (city.Population > 0) anyResidents = true;
                for (int j = 0; j < CitizenJobs.Count; j++)
                {
                    _workerTotals[j]   += city.Occupied[j];
                    _capacityTotals[j] += city.Capacity[j];
                }
            }

            float cityStrength = cityCount * settings.StrengthPerCity;

            // No census yet (kingdom founded mid-sweep) → leave its job defaults untouched, but
            // still give it the strength of its cities so neighbours don't see a strength of 0
            if (!anyResidents)
            {
                civ.MilitaryStrength = cityStrength;
                continue;
            }

            for (int j = 0; j < CitizenJobs.Count; j++)
            {
                civ.JobCounts[j]   = _workerTotals[j];
                civ.JobStaffing[j] = _capacityTotals[j] > 0
                    ? Mathf.Clamp01((float)_workerTotals[j] / _capacityTotals[j])
                    : 1f;
            }

            // Each soldier counts 1, each living city StrengthPerCity. The soldier head-count
            // includes armies away on campaign: they report to their home city's census.
            civ.MilitaryStrength = _workerTotals[(int)CitizenJob.Soldier] + cityStrength;
        }
    }

    // ── Secession ─────────────────────────────────────────────────────────────

    // Spark Rebellion god power: the kingdom's least loyal non-capital city secedes now,
    // taking along every other restless city whose prince would also rebel.
    // Returns false (nothing happens) if the kingdom has no city other than its capital.
    public bool ForceSecession(Civilization civ)
    {
        City target = null;
        foreach (var city in _cities)
        {
            if (city.IsDestroyed || city.IsCapital || city.CivId != civ.Id) continue;
            if (target == null || city.Loyalty < target.Loyalty) target = city;
        }
        if (target == null) return false;

        // Divine agitation: sour the residents first so a believable share follows the prince
        citizenManager.AdjustLoyalty(civ.Id, -SparkRebellionLoyaltyHit, target.Id);
        return Secede(target) != null; // null = the rebellion failed
    }

    // A rebellion: `trigger` breaks away, and every other restless city of the same kingdom
    // whose prince would rebel goes with it. The rebels form ONE kingdom, rather than a string
    // of one-city states the old king could pick off one at a time. The least greedy rebel
    // prince is crowned, since an honest court gives the young kingdom its best chance.
    // Returns the new kingdom, or null if the rebellion failed.
    private Civilization Secede(City trigger)
    {
        var parent = civManager.GetCiv(trigger.CivId);
        if (parent == null || parent.IsCollapsed || trigger.IsCapital) return null;

        // group[0] is always the trigger; districts[i] holds the tiles of group[i]
        var group     = new List<City>();
        var districts = new List<List<Vector2Int>>();
        if (!GatherRebels(parent, trigger, group, districts)) return null;

        // The crown: the living prince with the lowest greed. Strict `<` means a tie keeps the
        // earlier city, and the trigger comes first. No living prince anywhere (possible via
        // Spark Rebellion) → the trigger city is the capital and a citizen is crowned below.
        City    capitalCity = trigger;
        Notable king        = null;
        foreach (var city in group)
        {
            var prince = city.Governor;
            if (prince == null || !prince.IsAlive) continue;
            if (king != null && prince.TraitGreed >= king.TraitGreed) continue;
            king        = prince;
            capitalCity = city;
        }

        var tiles = new List<Vector2Int>();
        foreach (var district in districts) tiles.AddRange(district);

        // try/finally guarantees the flag is cleared even if something below throws —
        // otherwise OnCivExpanded would ignore every future expansion.
        Civilization rebel;
        _secessionInProgress = true;
        try
        {
            rebel = civManager.SpawnSecessionCiv(parent, capitalCity.Tile, tiles);
        }
        finally
        {
            _secessionInProgress = false;
        }
        if (rebel == null) return null;

        // Tiles keep their CityId, so every rebel city keeps its own district
        foreach (var city in group)
        {
            city.CivId              = rebel.Id;
            city.UnrestSweeps       = 0;
            city.NewAllegianceBonus = NewAllegianceBonus;

            if (city == capitalCity)
            {
                city.IsCapital = true;
                city.Governor  = null; // capitals are governed by the civ's Leader (the king, installed below)
            }
            else if (city.Governor != null)
            {
                // The other princes keep their cities and follow them into the new kingdom
                citizenManager.TransferNotable(city.Governor, rebel);
            }
        }

        // Residents choose sides: the disloyal follow the rebels, the loyal stay with the
        // old king (they're now standing on foreign land, so they are moved home). One call
        // covers every district: it works on whoever stands on rebel-owned tiles.
        citizenManager.DefectCitizens(parent, rebel, DefectionThreshold);

        if (king != null) citizenManager.InstallLeader(rebel, king);
        else              citizenManager.PromoteLeader(rebel);

        parent.Corruption *= PostSecessionCorruption;

        foreach (var city in group)
        {
            city.LoyaltyTarget = ComputeLoyaltyTarget(city, rebel);
            city.Loyalty       = city.LoyaltyTarget;
        }

        EventBus.Publish(new CitySecededEvent(parent.Id, rebel.Id, capitalCity.Name, king?.Name ?? ""));
        foreach (var city in group)
            if (city != capitalCity)
                EventBus.Publish(new CityJoinedRebellionEvent(parent.Id, rebel.Id, city.Name));
        EventBus.Publish(new RebellionEvent(parent.Id, rebel.Id));
        return rebel;
    }

    // Fills `group` with the trigger and every city that joins it, and `districts` with each
    // one's tiles (same order, trigger first). Returns false if the trigger itself can't
    // secede: its district is empty, or it alone would take everything the parent owns.
    private bool GatherRebels(Civilization parent, City trigger,
                              List<City> group, List<List<Vector2Int>> districts)
    {
        // Collection initializer: the list starts out holding the trigger
        var candidates = new List<City> { trigger };
        foreach (var city in _cities)
            if (city != trigger && WouldJoinRebellion(city, parent))
                candidates.Add(city);

        // One pass over the parent's land sorts each tile into its candidate's district —
        // cheaper than scanning the whole territory once per city
        var byCity = new Dictionary<int, List<Vector2Int>>();
        foreach (var city in candidates) byCity[city.Id] = new List<Vector2Int>();
        foreach (var pos in parent.Territory)
        {
            var info = worldMap.GetTile(pos);
            if (info != null && byCity.TryGetValue(info.CityId, out var district))
                district.Add(pos);
        }

        int total = 0;
        foreach (var city in candidates)
        {
            var district = byCity[city.Id];
            if (district.Count == 0)
            {
                if (city == trigger) return false; // no land, no rebellion
                continue;                          // a joiner with no land is just left behind
            }
            group.Add(city);
            districts.Add(district);
            total += district.Count;
        }

        // The parent must keep at least one tile. Drop joiners, last added first; the
        // trigger (index 0) is never dropped.
        while (total >= parent.Territory.Count && group.Count > 1)
        {
            int last = group.Count - 1;
            total -= districts[last].Count;
            group.RemoveAt(last);
            districts.RemoveAt(last);
        }
        return total < parent.Territory.Count; // false: the trigger alone would take it all
    }

    // Who joins someone else's rebellion: a non-capital city of the same kingdom that is
    // already restless (at least one sweep of unrest) and whose prince would rebel. It needn't
    // have reached SecessionUnrestSweeps itself — the uprising next door is the push it needed.
    // Its own tile must still be the parent's: a city lost earlier this tick (OnTick destroys
    // it next tick) could otherwise end up as the rebels' capital on foreign soil.
    private bool WouldJoinRebellion(City city, Civilization parent) =>
        !city.IsDestroyed && !city.IsCapital && city.CivId == parent.Id &&
        city.UnrestSweeps >= 1 && PrinceWouldRebel(city) &&
        worldMap.GetTile(city.Tile)?.OwnerCivId == parent.Id;

    // ── Conquest ──────────────────────────────────────────────────────────────

    // The one writer of a city's harbour. BoatSystem chooses the site (FindHarbourSite) and pays
    // for it; this only records it. Called again to rebuild a dormant harbour, possibly elsewhere.
    public void SetHarbour(City city, Vector2Int harbourTile, Vector2Int dockTile)
    {
        if (city == null || city.IsDestroyed) return;
        city.HasHarbour  = true;
        city.HarbourTile = harbourTile;
        city.DockTile    = dockTile;
    }

    // The one writer of a city's siege state (WarSystem decides the values each tick).
    public void SetSiegeState(City city, float progress, int capturingCivId, bool underAttack)
    {
        if (city == null) return;
        city.CaptureProgress = Mathf.Clamp(progress, 0f, 100f);
        city.CapturingCivId  = capturingCivId;
        city.UnderAttack     = underAttack;
    }

    // An army takes `city` for `conqueror`. Its district (or, if it was the loser's last city,
    // all the loser's land) changes hands, its prince is removed, and residents choose sides.
    // A captured capital's throne moves to the loser's most populous remaining city. Does NOT
    // collapse the loser: on CapturedLastCity WarSystem does that once this returns.
    public CaptureResult CaptureCity(City city, Civilization conqueror)
    {
        if (city == null || city.IsDestroyed) return CaptureResult.Failed;
        var loser = civManager.GetCiv(city.CivId);
        if (loser == null || loser.IsCollapsed) return CaptureResult.Failed;
        if (conqueror == null || conqueror.IsCollapsed || conqueror.Id == loser.Id) return CaptureResult.Failed;

        bool wasCapital    = city.IsCapital;
        byte joinerLoyalty = (byte)Mathf.Clamp(settings.ConqueredLoyalty, 0, 100);

        // The loser's other cities that still stand on their own land. One whose tile is already
        // lost is not counted: OnTick destroys it next tick, so it can't take the throne or keep
        // the kingdom alive. Strict `>` keeps the earlier (lower id) city on a tie.
        City heir = null;
        _keptCityTiles.Clear();
        foreach (var other in _cities)
        {
            if (other == city || other.IsDestroyed || other.CivId != loser.Id) continue;
            if (worldMap.GetTile(other.Tile)?.OwnerCivId != loser.Id) continue;
            _keptCityTiles.Add(other.Tile);
            if (heir == null || other.Population > heir.Population) heir = other;
        }
        bool lastCity = heir == null;

        // The land that goes with the city
        var tiles = _captureTiles;
        tiles.Clear();
        if (lastCity)
        {
            tiles.AddRange(loser.Territory); // a copy: TransferTiles removes from Territory as it goes
        }
        else
        {
            foreach (var pos in loser.Territory)
            {
                var info = worldMap.GetTile(pos);
                if (info == null || info.CityId != city.Id) continue;
                // Never another city's own tile, so every remaining city keeps the ground it stands on
                if (_keptCityTiles.Contains(pos)) continue;
                tiles.Add(pos);
            }
        }

        // The city's own tile too (a flood can strip it, or its CityId can be stale), so the
        // city never ends up on land its new kingdom does not own. A tile some third kingdom
        // has since claimed is left alone.
        var cityTile = worldMap.GetTile(city.Tile);
        if (cityTile != null && !tiles.Contains(city.Tile) &&
            (cityTile.OwnerCivId == loser.Id || cityTile.OwnerCivId == -1))
            tiles.Add(city.Tile);

        // Throne first, so loyal residents walking home head for the NEW capital
        if (wasCapital && !lastCity) MoveThrone(loser, city, heir);

        HandOver(city, loser, conqueror, tiles);

        if (lastCity)
        {
            // The fallen kingdom's whole realm is now administered by the city that was its last
            foreach (var pos in tiles)
            {
                var info = worldMap.GetTile(pos);
                if (info != null) info.CityId = city.Id;
            }
            citizenManager.AbsorbCitizens(loser, conqueror, joinerLoyalty);
        }
        else
        {
            // Before DefectCitizens, which finds the residents by this city's CityId
            if (cityTile != null && cityTile.OwnerCivId == conqueror.Id) cityTile.CityId = city.Id;

            // Loyal residents stay the loser's citizens on foreign soil and walk home. No
            // minimum following is forced: a conqueror needs no new kingdom populated.
            citizenManager.DefectCitizens(loser, conqueror, DefectionThreshold, joinerLoyalty,
                                          forceMinimum: false, onlyCityId: city.Id);
        }

        city.LoyaltyTarget = ComputeLoyaltyTarget(city, conqueror);
        city.Loyalty       = settings.ConqueredLoyalty;

        EventBus.Publish(new CityCapturedEvent(loser.Id, conqueror.Id, city.Name, wasCapital));
        return lastCity ? CaptureResult.CapturedLastCity : CaptureResult.Captured;
    }

    // A captured capital's throne moves to `heir`. The king is a person, not a place: he stays
    // king and now rules from the heir city.
    private void MoveThrone(Civilization loser, City fallen, City heir)
    {
        fallen.IsCapital = false;
        heir.IsCapital   = true;

        // The king governs a capital himself, so its prince steps down. A prince's death
        // triggers no succession.
        if (heir.Governor != null) citizenManager.KillNotable(heir.Governor);
        heir.Governor     = null;
        heir.UnrestSweeps = 0;

        loser.MoveCapital(heir.Tile);

        // Only reached when an heir city exists, so a new capital really was chosen
        EventBus.Publish(new CapitalMovedEvent(loser.Id, heir.Name));
    }

    // The hand-over shared by both capture paths: land, owner, prince and siege state.
    private void HandOver(City city, Civilization loser, Civilization conqueror, List<Vector2Int> tiles)
    {
        // Same guard as Secede: the tiles keep their CityId instead of being re-districted.
        // try/finally clears the flag even if something throws.
        _secessionInProgress = true;
        try
        {
            civManager.TransferTiles(loser, conqueror, tiles);
        }
        finally
        {
            _secessionInProgress = false;
        }

        city.CivId     = conqueror.Id;
        city.IsCapital = false;

        // The old prince is removed. The conqueror's next sweep appoints a new one: the
        // dead-prince check in CompleteLoyaltySweep also fires for a null Governor.
        if (city.Governor != null) citizenManager.KillNotable(city.Governor);
        city.Governor           = null;
        city.UnrestSweeps       = 0;
        city.NewAllegianceBonus = 0f;
        SetSiegeState(city, 0f, -1, false);
    }
}

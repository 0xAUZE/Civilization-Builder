using System.Collections.Generic;
using UnityEngine;

// Owns every City: founding, district (tile → city) assignment, per-city loyalty
// aggregates, and secession. The only class that creates or mutates City instances.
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
//                  than loyal breaks away as a new kingdom, with the prince as king.
//                  Disloyal residents join him; loyal ones walk back to the old kingdom.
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

    // True while Secede() is moving tiles to the new civ. CivilizationManager publishes a
    // CivExpandedEvent per tile during that hand-over; this flag stops OnCivExpanded from
    // re-districting them (they already belong to the seceding city).
    private bool _secessionInProgress;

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

        // Far from every existing city and enough people to support another → found one here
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
        // A non-capital city whose own tile is no longer held by its kingdom has fallen.
        // Capitals are exempt: losing a capital to conquest collapses the whole civ, which
        // OnCivCollapsed handles.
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

    private City FindNearestCity(int civId, Vector2Int tile, out float distance)
    {
        City best     = null;
        int  bestSqr  = int.MaxValue;
        foreach (var city in _cities)
        {
            if (city.IsDestroyed || city.CivId != civId) continue;
            int sqr = (city.Tile - tile).sqrMagnitude;
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            best    = city;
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
            if (!city.IsCapital && (city.Governor == null || !city.Governor.IsAlive))
                city.Governor = citizenManager.PromoteNearestCitizen(civ, city.Tile, NotableRole.Prince);

            city.LoyaltyTarget = ComputeLoyaltyTarget(city, civ);

            // The capital never secedes (a disloyal capital would be a coup — not modelled yet)
            if (city.IsCapital) { city.UnrestSweeps = 0; continue; }

            // Unrest needs people: a freshly founded city with no residents yet can't be restless
            city.UnrestSweeps = city.Population > 0 && city.Loyalty < settings.SecessionLoyaltyThreshold
                ? city.UnrestSweeps + 1
                : 0;

            if (city.UnrestSweeps >= settings.SecessionUnrestSweeps && PrinceWouldRebel(city))
                (seceding ??= new List<City>()).Add(city); // `??=` creates the list on first use
        }

        UpdateKingdomWorkforce();

        if (seceding == null) return;

        // One secession per kingdom per sweep, so a kingdom can't shatter in a single tick
        var splitThisSweep = new HashSet<int>();
        foreach (var city in seceding)
            if (splitThisSweep.Add(city.CivId)) // Add returns false if the id was already present
                Secede(city);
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
            if (city.Governor != null)
                target += (city.Governor.TraitFealty - city.Governor.TraitAmbition) * PrinceInfluence;
        }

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
            foreach (var city in _cities)
            {
                if (city.IsDestroyed || city.CivId != civ.Id) continue;
                if (city.Population > 0) anyResidents = true;
                for (int j = 0; j < CitizenJobs.Count; j++)
                {
                    _workerTotals[j]   += city.Occupied[j];
                    _capacityTotals[j] += city.Capacity[j];
                }
            }

            // No census yet (kingdom founded mid-sweep) → leave its defaults untouched
            if (!anyResidents) continue;

            for (int j = 0; j < CitizenJobs.Count; j++)
            {
                civ.JobCounts[j]   = _workerTotals[j];
                civ.JobStaffing[j] = _capacityTotals[j] > 0
                    ? Mathf.Clamp01((float)_workerTotals[j] / _capacityTotals[j])
                    : 1f;
            }
        }
    }

    // ── Secession ─────────────────────────────────────────────────────────────

    // Spark Rebellion god power: the kingdom's least loyal non-capital city secedes now.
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
        return Secede(target);
    }

    private bool Secede(City city)
    {
        var parent = civManager.GetCiv(city.CivId);
        if (parent == null || parent.IsCollapsed || city.IsCapital) return false;

        // The district: every parent tile this city administers
        var tiles = new List<Vector2Int>();
        foreach (var pos in parent.Territory)
            if (worldMap.GetTile(pos)?.CityId == city.Id) tiles.Add(pos);

        // Nothing to take, or it would take everything the parent has
        if (tiles.Count == 0 || tiles.Count >= parent.Territory.Count) return false;

        var prince = city.Governor != null && city.Governor.IsAlive ? city.Governor : null;

        // try/finally guarantees the flag is cleared even if something below throws —
        // otherwise OnCivExpanded would ignore every future expansion.
        Civilization rebel;
        _secessionInProgress = true;
        try
        {
            rebel = civManager.SpawnSecessionCiv(parent, city.Tile, tiles);
        }
        finally
        {
            _secessionInProgress = false;
        }
        if (rebel == null) return false;

        // The city is now the capital of the new kingdom; its tiles keep CityId = city.Id
        city.CivId        = rebel.Id;
        city.IsCapital    = true;
        city.Governor     = null; // capitals are governed by the civ's Leader
        city.UnrestSweeps = 0;

        // Residents choose sides: the disloyal follow the prince, the loyal stay with the
        // old king (they're now standing on foreign land, so they walk home).
        citizenManager.DefectCitizens(parent, rebel, DefectionThreshold);

        if (prince != null) citizenManager.InstallLeader(rebel, prince);
        else                citizenManager.PromoteLeader(rebel);

        parent.Corruption     *= PostSecessionCorruption;
        parent.CorruptionTicks = 0;

        city.LoyaltyTarget = ComputeLoyaltyTarget(city, rebel);
        city.Loyalty       = city.LoyaltyTarget;

        EventBus.Publish(new CitySecededEvent(parent.Id, rebel.Id, city.Name, prince?.Name ?? ""));
        EventBus.Publish(new RebellionEvent(parent.Id, rebel.Id));
        return true;
    }
}

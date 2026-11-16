using System.Collections.Generic;
using UnityEngine;

// Owns the global flat citizen array and all Notable instances.
// Population authority: this system writes civ.Population each tick via ResourcesTickedEvent.
// ResourceSystem accumulates food → GrowthBuffer; CitizenManager flushes that buffer into births.
public class CitizenManager : MonoBehaviour
{
    [SerializeField] private GameSettings       settings;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private WorldMap            worldMap; // tile ownership lookups for movement
    [SerializeField] private CitySystem          citySystem; // loyalty targets + per-city aggregates
    [SerializeField] private PathSystem          pathSystem; // route maps for trips; optional (see Initialize)

    private const byte  StartingLoyalty      = 60;  // newborns and placed citizens: mildly loyal
    private const byte  DefectorLoyalty      = 75;  // rebels start out keen on the king they chose
    private const float PersonalLoyaltyBias  = 25f; // × (faith − aggression): the devout are easier to please
    private const float AtWorkShuffleChance  = 0.15f; // chance per tick a worker shifts position near their workplace

    // Flat array — all civs' citizens in one allocation, indexed by slot number.
    private Citizen[]  _citizens;
    // Free slot pool: pop a slot to allocate a citizen, push it back on death.
    private Stack<int> _freeSlots;
    // One past the highest slot ever handed out. Low slots are allocated first, so loops
    // over "all citizens" can stop here instead of walking the whole MaxCitizens array.
    private int _slotHighWater;

    // Read-only view of every slot that has ever been used (check Alive on each entry).
    // ReadOnlySpan is a window onto the array: no copy is made, and callers cannot
    // write through it — so CitizenRenderer can read positions without owning the data.
    public System.ReadOnlySpan<Citizen> Slots =>
        new System.ReadOnlySpan<Citizen>(_citizens, 0, _slotHighWater);

    // Per-civ territory as an indexable list (HashSet has no random access), used to pick
    // spawn tiles. Rebuilt lazily whenever its size no longer matches civ.Territory.
    private readonly Dictionary<int, List<Vector2Int>> _territoryCache = new();

    // The 8 surrounding tiles, used for wandering steps
    private static readonly Vector2Int[] NeighborOffsets =
    {
        new( 1, 0), new( 1, 1), new(0,  1), new(-1,  1),
        new(-1, 0), new(-1,-1), new(0, -1), new( 1, -1),
    };

    // Per-civ population counts, updated incrementally to avoid O(n) scans on every read.
    private Dictionary<int, int> _civPopulations = new();

    // All named individuals ever created (dead ones kept for history; IsAlive distinguishes them).
    private List<Notable> _notables = new();
    // Maps civId → index in _notables of that civ's current living leader; -1 if none.
    private Dictionary<int, int> _leaderIndex = new();

    // Time-slice cursor — one bucket of citizens runs autonomy logic per tick.
    private int _batchCursor;
    private int _batchSize;

    // The tick being processed, cached from TickEvent so methods called from outside OnTick
    // (crowning, founding a city) can stamp a death date relative to "now".
    private int _currentTick;

    // Whether a PathSystem is available, checked once in Initialize. Comparing a Unity
    // component to null runs Unity's overloaded == (it asks the engine whether the object
    // still exists), which isn't something to repeat 10,000 times a tick.
    private bool _hasPathSystem;

    // ── Name generation tables ────────────────────────────────────────────────
    private static readonly string[] Prefixes =
        { "Al", "Bran", "Cas", "Dor", "El", "Fen", "Gor", "Har", "Ith", "Jor",
          "Kal", "Lor", "Mav", "Nor", "Orin", "Par", "Ren", "Sol", "Tar", "Vin" };
    private static readonly string[] Suffixes =
        { "an", "en", "or", "is", "ax", "im", "us", "on", "ar", "ith",
          "wyn", "dra", "len", "mor", "ris", "san", "tel", "val", "wen", "zar" };

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    public void Initialize()
    {
        // The scene is wired by hand and can lag the code: if the slot is empty, borrow the
        // PathSystem GameManager holds. If there is none at all, citizens fall back to the
        // older greedy steps over their own kingdom's tiles.
        if (pathSystem == null && GameManager.Instance != null)
            pathSystem = GameManager.Instance.PathSystem;
        _hasPathSystem = pathSystem != null;
        if (!_hasPathSystem)
            Debug.LogWarning("CitizenManager: no PathSystem assigned; citizens will use greedy steps and cannot cross foreign land.");

        _citizens  = new Citizen[settings.MaxCitizens];
        _freeSlots = new Stack<int>(settings.MaxCitizens);

        // Push in reverse so slot 0 is popped first — initial citizens land in low indices,
        // which improves cache locality during early-game linear scans.
        for (int i = settings.MaxCitizens - 1; i >= 0; i--)
            _freeSlots.Push(i);

        _batchSize = Mathf.Max(1, settings.MaxCitizens / settings.CitizenBatchDivisor);

        // Seed citizens for all civs that already exist (civManager.Initialize runs first).
        foreach (var civ in civManager.ActiveCivs)
            SeedCiv(civ);

        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<ResourcesTickedEvent>(OnResourcesTicked);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<ResourcesTickedEvent>(OnResourcesTicked);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    // ── Tick: autonomous agent behavior (time-sliced) ─────────────────────────

    private void OnTick(TickEvent e)
    {
        _currentTick = e.TickCount;

        // Movement runs for EVERY citizen each tick (not time-sliced like the state logic
        // below) so the renderer always has a fresh Prev → Pos pair to interpolate.
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (c.Alive) MoveCitizen(ref c, (uint)e.TickCount);
        }

        int end = Mathf.Min(_batchCursor + _batchSize, settings.MaxCitizens);
        for (int i = _batchCursor; i < end; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive) continue;
            UpdateCitizenState(ref c, (uint)e.TickCount);
            UpdateCityLife(ref c, (uint)e.TickCount);
        }

        // Wrap cursor — each full cycle ("sweep") visits every citizen once.
        if (end >= settings.MaxCitizens)
        {
            _batchCursor = 0;
            // Every citizen has now reported a loyalty sample: let CitySystem fold them into
            // city averages and resolve any secessions. Runs after the loop above, so it is
            // safe for it to change citizens' allegiance.
            if (citySystem != null) citySystem.CompleteLoyaltySweep();
        }
        else
        {
            _batchCursor = end;
        }

        // Last, so a prince who dies here is replaced by the next sweep rather than mid-sweep
        AgeRulers();
    }

    // Kings and princes whose time has come die of old age. A dead king is succeeded at
    // once (KillNotable → TriggerSuccession); a dead prince's city appoints a new one on
    // the next loyalty sweep (CitySystem.CompleteLoyaltySweep).
    private void AgeRulers()
    {
        // Index loop with the count captured first: killing a king runs TriggerSuccession,
        // which appends the successor to _notables. A foreach would throw "Collection was
        // modified", and a successor crowned this tick shouldn't be checked until the next.
        int count = _notables.Count;
        for (int i = 0; i < count; i++)
        {
            var n = _notables[i];
            if (!n.IsAlive || n.DeathTick < 0 || _currentTick < n.DeathTick) continue;
            if (n.Role != NotableRole.Leader && n.Role != NotableRole.Prince) continue;

            // OnCivCollapsed already killed a fallen civ's notables; this is a safety net
            var civ = civManager.GetCiv(n.CivId);
            if (civ == null || civ.IsCollapsed) continue;

            // Kings already announce their death via LeaderDiedEvent (from TriggerSuccession)
            if (n.Role == NotableRole.Prince)
                EventBus.Publish(new PrinceDiedEvent(n.CivId, n.Name));

            KillNotable(n);
        }
    }

    // A citizen's once-per-sweep dealings with their city: review their job, drift their
    // loyalty, and report both so the city can take its census.
    private void UpdateCityLife(ref Citizen c, uint tick)
    {
        if (citySystem == null) return;

        // Citizens standing outside their kingdom's districts (crossing foreign or unclaimed
        // land on a trip, or stranded) are skipped this sweep: their job and loyalty are left
        // as they are, and they are missing from their city's head-count until next time.
        var city = citySystem.GetCityAt(new Vector2Int(c.TileX, c.TileY), c.CivId);
        if (city == null) return;

        UpdateJob(ref c, city, tick);
        UpdateLoyalty(ref c, city);
        citySystem.ReportSample(city, c.Loyalty, c.Job);
    }

    private void UpdateJob(ref Citizen c, City city, uint tick)
    {
        // A job belongs to the city that offered it. If the workplace is no longer in this
        // city's district (they changed city, the district was redrawn, the land was lost),
        // the job is gone and they start again here.
        if (c.Job != CitizenJob.None && c.WorkX >= 0 &&
            citySystem.GetCityAt(new Vector2Int(c.WorkX, c.WorkY), c.CivId) != city)
        {
            c.Job = CitizenJob.None;
        }

        var  workTile = new Vector2Int(c.WorkX, c.WorkY);
        uint roll     = Hash(c.Seed ^ (tick * 0x85EBCA6Bu)); // own prime: independent of the other rolls

        // `ref workTile` lets ReviewJob overwrite our local when it assigns a new workplace
        c.Job = citySystem.ReviewJob(city, c.Job, c.TraitAggression, c.TraitIndustriousness, roll, ref workTile);

        if (c.Job == CitizenJob.None) workTile = CitySystem.NoWorkTile;
        c.WorkX = (short)workTile.x;
        c.WorkY = (short)workTile.y;
    }

    // Moves one citizen's loyalty a step toward what their city's conditions justify.
    private void UpdateLoyalty(ref Citizen c, City city)
    {
        // Same conditions, different people: the faithful forgive more, the aggressive less,
        // and those with no work resent the king for it.
        float target = city.LoyaltyTarget + (c.TraitFaith - c.TraitAggression) * PersonalLoyaltyBias;
        if (c.Job == CitizenJob.None) target -= settings.UnemployedLoyaltyPenalty;
        target = Mathf.Clamp(target, 0f, 100f);

        // MoveTowards changes the value by at most the given step — loyalty has inertia
        float next = Mathf.MoveTowards(c.Loyalty, target, settings.LoyaltyDriftPerSweep);
        c.Loyalty  = (byte)Mathf.RoundToInt(next);
    }

    // Shifts loyalty for a civ's citizens at once (god powers). Pass cityId to affect only
    // the residents of one city; the default -1 means the whole civ.
    public void AdjustLoyalty(int civId, int delta, int cityId = -1)
    {
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civId) continue;
            if (cityId >= 0 && worldMap.GetTile(new Vector2Int(c.TileX, c.TileY))?.CityId != cityId) continue;
            c.Loyalty = (byte)Mathf.Clamp(c.Loyalty + delta, 0, 100);
        }
    }

    // A new king is an unknown quantity: everyone's opinion moves halfway back to neutral
    private void SoftenLoyalty(int civId)
    {
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (c.Alive && c.CivId == civId)
                c.Loyalty = (byte)((c.Loyalty + 50) / 2);
        }
    }

    private void UpdateCitizenState(ref Citizen c, uint tick)
    {
        // Per-tick pseudo-random roll — unique per citizen per tick without Unity.Random calls.
        // Multiplying tick by a large prime avoids low-bit correlation between consecutive ticks.
        uint  r    = Hash(c.Seed ^ (tick * 2654435761u));
        float roll = (r & 0xFFFF) / 65535f; // normalize to [0,1)

        // Common state transitions — traits bias the distribution.
        if      (roll < 0.05f * c.TraitAggression)           c.State = (byte)AgentState.Feuding;
        else if (roll < 0.2f + 0.4f * c.TraitIndustriousness) c.State = (byte)AgentState.Working;
        else                                                   c.State = (byte)AgentState.Idle;

        // Rare emergent events — second independent hash so these don't correlate with the state roll.
        uint  r2       = Hash(r ^ 0xBEEFCAFEu);
        float rareRoll = (r2 & 0xFFFF) / 65535f;

        // Only one rare event fires per citizen per process cycle — chained thresholds enforce that.
        float feudThreshold = 0.002f * c.TraitAggression;
        float convThreshold = feudThreshold + 0.001f * c.TraitFaith;
        float migThreshold  = convThreshold + 0.001f;

        if (rareRoll < feudThreshold)
        {
            c.State = (byte)AgentState.Feuding;
            EventBus.Publish(new CitizenFeudEvent(c.CivId, new Vector2Int(c.TileX, c.TileY)));
        }
        else if (rareRoll < convThreshold)
        {
            string priestName = TryPromoteToPriest(c.CivId, c.Seed);
            EventBus.Publish(new CitizenConvertedEvent(c.CivId, priestName));
        }
        else if (rareRoll < migThreshold)
        {
            // Head for the civ's capital. No teleport: while the state is Migrating,
            // MoveCitizen walks them there along PathSystem's route, a tile at a time (rough
            // ground takes several ticks per tile), until the next state roll.
            var from = new Vector2Int(c.TileX, c.TileY);
            var to   = civManager.GetCiv(c.CivId)?.Capital ?? from;
            EventBus.Publish(new CitizenMigratedEvent(c.CivId, from, to));
            c.State = (byte)AgentState.Migrating;
        }
    }

    // ── Movement ──────────────────────────────────────────────────────────────

    // One tick of movement. Citizens walk a tile at a time. A step takes one tick or more
    // depending on the ground (TerrainData.MoveCost), and a citizen mid-step makes no
    // decisions. Between steps:
    //   • Purposeful trips (commuting to work, migrating to the capital, heading home from
    //     foreign land) follow PathSystem's route maps. These may cross any passable land,
    //     whoever owns it, but never water or mountains.
    //   • Wandering and pottering about at work stay on the kingdom's own tiles, so only
    //     trips ever lead a citizen across a border.
    //   • A citizen off their kingdom's land with no route back (another island, a mountain,
    //     a capital on a mountain) is placed on the nearest tile their kingdom owns.
    // With no PathSystem every route comes back Unreachable, which drops everyone onto the
    // older greedy step over owned tiles.
    private void MoveCitizen(ref Citizen c, uint tick)
    {
        // Last tick's position becomes the interpolation start, even if we stand still
        c.PrevX = c.PosX;
        c.PrevY = c.PosY;

        // Mid-step: keep walking. Decisions wait until they reach the tile, so a slow step is
        // never abandoned halfway with the dot left between tiles.
        if (c.StepTicks > 0)
        {
            AdvanceStep(ref c);
            return;
        }

        var  here      = new Vector2Int(c.TileX, c.TileY);
        bool onOwnLand = IsOwnedBy(here, c.CivId);
        var  civ       = civManager.GetCiv(c.CivId); // O(1) list lookup; null for a bad id

        // Independent roll per citizen per tick (different prime than UpdateCitizenState
        // so movement doesn't correlate with the state roll).
        uint r = Hash(c.Seed ^ (tick * 0x9E3779B1u));

        // A workplace only counts while the kingdom still owns it. A lost one is ignored here,
        // and the next job review (UpdateJob) takes the job away.
        var  work     = new Vector2Int(c.WorkX, c.WorkY);
        bool hasWork  = c.Job != CitizenJob.None && c.WorkX >= 0 && IsOwnedBy(work, c.CivId);
        // sqrMagnitude ≤ 2 means "the work tile or one of its 8 neighbors"
        bool nearWork = hasWork && (work - here).sqrMagnitude <= 2;

        // ── Choose a trip destination, if this citizen has somewhere to be ──
        bool hasDest = false;
        var  dest    = here;
        if (c.State == (byte)AgentState.Migrating && civ != null && IsOwnedBy(civ.Capital, c.CivId))
        {
            // Migrants head for the capital. A capital the kingdom no longer owns is skipped:
            // the trip would end on foreign soil and bounce off the rescue below.
            hasDest = true;
            dest    = civ.Capital;
        }
        else if (hasWork && (!nearWork || !onOwnLand))
        {
            // Commute. Also chosen when standing on foreign land right beside the workplace:
            // the work tile is a step away on our own land, while "home" (the capital) could
            // be the far side of the kingdom.
            hasDest = true;
            dest    = work;
        }
        else if (!onOwnLand)
        {
            // Off the kingdom's land with nowhere to be: head home. In practice the trip ends at
            // the first owned tile they reach, because onOwnLand is then true and nothing
            // below sends them out again.
            if (civ == null || civ.Territory.Count == 0) return;
            hasDest = true;
            dest    = civ.Capital;
        }

        if (hasDest)
        {
            var result = RouteStep(here, dest, out var next);
            if (result == PathStep.Step)
            {
                BeginStep(ref c, next, r);
                return;
            }
            // The route map is queued for a later tick: wait, rather than wander off and
            // re-request it from somewhere else
            if (result == PathStep.Pending) return;
            // Arrived on own land: done. Arrived on foreign land can only mean the "home"
            // capital is no longer ours, so treat it like having no route.
            if (result == PathStep.Arrived && onOwnLand) return;

            // ── No route (or no PathSystem) ──
            if (!onOwnLand)
            {
                // The rescue for another landmass, a mountain, or a capital on a mountain:
                // instant placement on the nearest tile the kingdom owns
                if (civ == null || civ.Territory.Count == 0) return;
                PlaceOnTile(ref c, FindNearestOwnedTile(civ, here), tick);
                return;
            }
            if (TryStepToward(here, dest, c.CivId, out var greedy))
            {
                BeginStep(ref c, greedy, r);
                return;
            }
            if (c.State == (byte)AgentState.Migrating) return;
            // Blocked commute → fall through and wander, which usually shakes them loose to a
            // tile with a clear line next time
        }

        // Everything below keeps to the kingdom's own tiles. Every off-land case has already
        // stepped, waited or been placed home above; this is only a safety net.
        if (!onOwnLand) return;

        // At work: potter about within a tile of the workplace
        if (nearWork)
        {
            if ((r & 0xFFFF) / 65535f >= AtWorkShuffleChance) return;

            int first = (int)((r >> 16) & 7u);
            for (int i = 0; i < 8; i++)
            {
                var spot = here + NeighborOffsets[(first + i) & 7];
                if ((work - spot).sqrMagnitude > 2 || !IsOwnedBy(spot, c.CivId)) continue;
                BeginStep(ref c, spot, r);
                return;
            }
            return;
        }

        // Working citizens stay put more; everyone else wanders at the base chance
        float chance = settings.CitizenMoveChance;
        if (c.State == (byte)AgentState.Working) chance *= 0.5f;
        if ((r & 0xFFFF) / 65535f >= chance) return;

        // Try the 8 neighbors starting from a random direction; take the first owned one
        int start = (int)((r >> 16) & 7u);
        for (int i = 0; i < 8; i++)
        {
            var spot = here + NeighborOffsets[(start + i) & 7];
            if (!IsOwnedBy(spot, c.CivId)) continue;
            BeginStep(ref c, spot, r);
            return;
        }
    }

    // Asks PathSystem for the next step toward dest. Without one, every trip is "no route",
    // which sends callers to the greedy fallback.
    private PathStep RouteStep(Vector2Int from, Vector2Int dest, out Vector2Int next)
    {
        if (!_hasPathSystem)
        {
            next = from;
            return PathStep.Unreachable;
        }
        return pathSystem.GetStep(from, dest, out next);
    }

    // Starts a step onto an adjacent tile. Tile changes now (logic always uses Tile); Pos
    // slides to a spot inside the new tile over the step's ticks.
    private void BeginStep(ref Citizen c, Vector2Int tile, uint salt)
    {
        // Diagonals cost 1.4×, the same factor PathSystem costs routes with, so the walk
        // takes as long as the route assumed
        bool  diagonal = tile.x != c.TileX && tile.y != c.TileY;
        float cost     = (_hasPathSystem ? pathSystem.GetMoveCost(tile) : 1f) * (diagonal ? 1.4f : 1f);

        // Whole ticks, plus one more with a chance equal to the leftover fraction. A cost of
        // 1.4 takes 1 tick 60% of the time and 2 ticks 40%, so on average it's exactly 1.4.
        int   ticks = (int)cost; // (int) truncates toward zero, i.e. the whole part
        float roll  = (Hash(c.Seed ^ (salt * 0x27D4EB2Fu)) & 0xFFFF) / 65535f; // own prime
        if (roll < cost - ticks) ticks++;
        ticks = Mathf.Clamp(ticks, 1, 255); // StepTicks is a byte

        c.TileX = (short)tile.x;
        c.TileY = (short)tile.y;
        // `out c.GoalX` writes straight into the citizen's field; no temporary needed
        SpotInTile(c.Seed, tile, salt, out c.GoalX, out c.GoalY);
        c.StepTicks = (byte)ticks;

        // Take the first slice now so the move shows this tick. A 1-tick step lands on Goal
        // immediately, exactly where the old instant step would have put them.
        AdvanceStep(ref c);
    }

    // One tick's worth of a step. Dividing what's left by the ticks left gives equal slices:
    // with 3 ticks to go we cover 1/3 of the way, then half of the rest, then all of it. The
    // last slice always lands on Goal, so rounding error can't build up into a drift.
    private static void AdvanceStep(ref Citizen c)
    {
        c.PosX += (c.GoalX - c.PosX) / c.StepTicks;
        c.PosY += (c.GoalY - c.PosY) / c.StepTicks;
        c.StepTicks--;
    }

    // Fallback when PathSystem has no route (or there is no PathSystem): the owned neighbor
    // that gets closest to target in a straight line, if any is closer than here. It can't see
    // around obstacles and never leaves the kingdom's land, but it also needs no route map.
    private bool TryStepToward(Vector2Int here, Vector2Int target, int civId, out Vector2Int step)
    {
        step = here;
        int best = (target - here).sqrMagnitude;
        foreach (var offset in NeighborOffsets)
        {
            var next = here + offset;
            int dist = (target - next).sqrMagnitude;
            if (dist >= best || !IsOwnedBy(next, civId)) continue;
            best = dist;
            step = next;
        }
        return step != here;
    }

    // A pseudo-random spot inside a tile. The 0.15–0.85 range keeps dots off the tile edges
    // so they read as "on" the tile. Shared by stepping and placement so both pick spots the
    // same way.
    private static void SpotInTile(uint seed, Vector2Int tile, uint salt, out float x, out float y)
    {
        uint h = Hash(seed ^ (salt * 2246822519u));
        x = tile.x + 0.15f + 0.7f * ((h & 0xFFFF) / 65535f);
        y = tile.y + 0.15f + 0.7f * ((h >> 16)    / 65535f);
    }

    // Instant placement for spawning, promotions and the rescue teleport. Puts the citizen at
    // a spot inside the tile and cancels any step in progress; otherwise they would keep
    // sliding toward the old goal.
    private static void PlaceOnTile(ref Citizen c, Vector2Int tile, uint salt)
    {
        c.TileX = (short)tile.x;
        c.TileY = (short)tile.y;
        SpotInTile(c.Seed, tile, salt, out c.PosX, out c.PosY);
        c.GoalX     = c.PosX;
        c.GoalY     = c.PosY;
        c.StepTicks = 0;
    }

    // GetTile returns null off-map; `?.` then yields null, which never equals civId
    private bool IsOwnedBy(Vector2Int pos, int civId) =>
        worldMap.GetTile(pos)?.OwnerCivId == civId;

    private List<Vector2Int> GetTerritoryList(Civilization civ)
    {
        if (!_territoryCache.TryGetValue(civ.Id, out var list))
            _territoryCache[civ.Id] = list = new List<Vector2Int>();

        // Cheap staleness check: territory changed size since we last copied it
        if (list.Count != civ.Territory.Count)
        {
            list.Clear();
            list.AddRange(civ.Territory);
        }
        return list;
    }

    // Random tile the civ owns; falls back to the capital for a civ with no land yet
    private Vector2Int PickSpawnTile(Civilization civ)
    {
        var list = GetTerritoryList(civ);
        if (list.Count == 0) return civ.Capital;

        var tile = list[Random.Range(0, list.Count)];
        if (IsOwnedBy(tile, civ.Id)) return tile;

        // Same size but different tiles (one lost, one gained) — force a rebuild and retry
        list.Clear();
        list.AddRange(civ.Territory);
        return list.Count > 0 ? list[Random.Range(0, list.Count)] : civ.Capital;
    }

    private static Vector2Int FindNearestOwnedTile(Civilization civ, Vector2Int from)
    {
        var best     = civ.Capital;
        int bestDist = int.MaxValue;
        foreach (var tile in civ.Territory)
        {
            int dist = (tile - from).sqrMagnitude;
            if (dist >= bestDist) continue;
            bestDist = dist;
            best     = tile;
        }
        return best;
    }

    // Returns the new Priest's name if one was promoted, or empty string if the civ already has one.
    private string TryPromoteToPriest(int civId, uint seed)
    {
        foreach (var n in _notables)
            if (n.IsAlive && n.CivId == civId && n.Role == NotableRole.Priest)
                return string.Empty;

        float faith = (Hash(seed ^ 5u) & 0xFFFF) / 65535f;
        var priest  = new Notable(GenerateName(seed ^ 0xF00Du), civId, NotableRole.Priest,
                                  aggression: 0f, courage: 0f, faith: faith);
        _notables.Add(priest);
        EventBus.Publish(new CitizenPromotedEvent(civId, priest.Name, "Priest"));
        return priest.Name;
    }

    // ── Resource tick: births and starvation deaths ───────────────────────────

    // Runs after ResourceSystem.OnTick — guaranteed because ResourceSystem publishes
    // ResourcesTickedEvent at the end of its TickEvent handler.
    private void OnResourcesTicked(ResourcesTickedEvent e)
    {
        foreach (var civ in civManager.ActiveCivs)
        {
            // Flush the fractional growth buffer ResourceSystem accumulated this tick.
            if (civ.GrowthBuffer >= 1f)
            {
                int births = Mathf.FloorToInt(civ.GrowthBuffer);
                civ.GrowthBuffer -= births; // keep the fractional remainder
                SpawnCitizens(civ, births);
            }

            // Starvation: once tolerance is exceeded, a share of the citizens the land
            // cannot feed dies each tick (at least one), so big shortfalls shrink fast.
            if (civ.FamineTicks > settings.FamineTolerance)
            {
                // How many citizens the food deficit leaves unfed. Guard the divide:
                // with FoodPerCitizen <= 0 nobody eats, so fall back to one death.
                float unfed = settings.FoodPerCitizen > 0f
                    ? -civ.FoodIncome / settings.FoodPerCitizen
                    : 1f;

                // CeilToInt rounds up, so any shortfall at all costs at least one life
                int deaths = Mathf.Max(1, Mathf.CeilToInt(unfed * settings.StarvationDeathShare));
                deaths     = Mathf.Min(deaths, civ.Population);

                // Stop early if the civ dies out — CollapseSystem handles extinction next tick
                for (int d = 0; d < deaths && civ.Population > 0; d++)
                    KillOneCitizen(civ);
            }
        }
    }

    // ── Collapse: wipe the civ's entire population ────────────────────────────

    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        // Kill every citizen and mark their slots free for reuse.
        for (int i = 0; i < settings.MaxCitizens; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (c.Alive && c.CivId == e.CivId)
                FreeCitizenSlot(i);
        }

        // Kill all notables (including leader) without triggering succession —
        // there is no civ left to succeed into.
        foreach (var notable in _notables)
            if (notable.IsAlive && notable.CivId == e.CivId)
                notable.Kill();

        _civPopulations[e.CivId] = 0;
        _leaderIndex[e.CivId]    = -1;
    }

    // ── Seeding a new civ ─────────────────────────────────────────────────────

    // Called for civs spawned mid-game (rebellions). Seeds StartingPopulation citizens and a leader.
    public void SeedNewCiv(Civilization civ) => SeedCiv(civ);

    // Called by CivPlacementController each time the player clicks to add one citizen.
    // The citizen appears on the clicked tile. If that tile is outside the kingdom's border,
    // MoveCitizen walks them home over land, or places them on the nearest owned tile if no
    // land route exists (water, a mountain in the way).
    public void AddCitizen(Civilization civ, Vector2Int tile) => SpawnCitizens(civ, 1, tile);

    private void SeedCiv(Civilization civ)
    {
        SpawnCitizens(civ, settings.StartingPopulation);
        PromoteLeader(civ);
    }

    // Crowns a leader drawn from the civ's own citizens and records them as current.
    // Public so CivPlacementController can crown a placed kingdom's founder, and CitySystem
    // can crown a leader for a seceding city whose prince is dead.
    public void PromoteLeader(Civilization civ)
    {
        var leader = CreateLeaderForCiv(civ.Id);
        CrownLeader(civ, leader);

        EventBus.Publish(new CitizenPromotedEvent(civ.Id, leader.Name, "Leader"));
    }

    // Makes an existing notable (a seceding prince) the leader of a civ — same person,
    // new allegiance and title. Used instead of PromoteLeader when the leader already exists.
    public void InstallLeader(Civilization civ, Notable notable)
    {
        notable.CivId = civ.Id;
        notable.Role  = NotableRole.Leader;
        CrownLeader(civ, notable); // a prince keeps the death date they were given as prince

        EventBus.Publish(new CitizenPromotedEvent(civ.Id, notable.Name, "Leader"));
    }

    // Moves a notable to another civ without changing their role: a prince whose city joined
    // a rebellion goes on governing it, now for the new king. CivId must follow the city —
    // AgeRulers looks up the notable's civ by this id (and PrinceDiedEvent reports it), and
    // OnCivCollapsed kills every notable of a fallen civ, so a prince left on the old
    // kingdom's id would die with the old kingdom while still ruling a rebel city.
    public void TransferNotable(Notable notable, Civilization to)
    {
        notable.CivId = to.Id;
    }

    // The one place a leader is recorded as a civ's current ruler — shared by PromoteLeader,
    // InstallLeader and TriggerSuccession so the three crowning paths can't drift apart.
    private void CrownLeader(Civilization civ, Notable leader)
    {
        int index = _notables.IndexOf(leader);
        if (index < 0)
        {
            index = _notables.Count;
            _notables.Add(leader);
        }
        _leaderIndex[civ.Id] = index;

        // The ruler's greed decides where corruption heads; ResourceSystem drifts it there
        civ.CorruptionTarget = leader.TraitGreed * 100f;

        // Notable has no seed of its own; its index in _notables is unique per person,
        // and AssignLifespan mixes in the current tick on top.
        AssignLifespan(leader, (uint)index * 2654435761u);
    }

    // Gives a king or prince a death date, rolled between RulerLifespanMin and Max ticks
    // from now. A date that is already set is never overwritten — a prince who secedes
    // and becomes king keeps their age.
    private void AssignLifespan(Notable notable, uint seed)
    {
        if (notable.DeathTick >= 0) return;

        // Own salt (0xA5A5u) and a tick-mixing prime so the roll doesn't correlate with
        // the trait rolls derived from the same seed
        uint  h = Hash(seed ^ 0xA5A5u ^ ((uint)_currentTick * 0xC2B2AE35u));
        float t = (h & 0xFFFF) / 65535f; // normalize to [0,1]

        int lifespan = Mathf.RoundToInt(Mathf.Lerp(settings.RulerLifespanMin, settings.RulerLifespanMax, t));
        notable.DeathTick = _currentTick + lifespan;
    }

    // Promotes the living citizen of civ nearest to tile into a named Notable and moves
    // them onto that tile. Used to found cities (the founder becomes the prince) and to
    // replace a dead prince. Returns null if the civ has no living citizens.
    public Notable PromoteNearestCitizen(Civilization civ, Vector2Int tile, NotableRole role)
    {
        int best     = -1;
        int bestDist = int.MaxValue;
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civ.Id) continue;
            int dist = (new Vector2Int(c.TileX, c.TileY) - tile).sqrMagnitude;
            if (dist >= bestDist) continue;
            bestDist = dist;
            best     = i;
        }
        if (best < 0) return null;

        // Prev is left alone, so the renderer shows them travelling to the site this tick
        PlaceOnTile(ref _citizens[best], tile, _citizens[best].Seed);

        var notable = CreateNotableFromCitizen(best, civ.Id, role);
        _notables.Add(notable);
        // Princes age out of office like kings; seeded from the citizen they were
        if (role == NotableRole.Prince) AssignLifespan(notable, _citizens[best].Seed);
        EventBus.Publish(new CitizenPromotedEvent(civ.Id, notable.Name, role.ToString()));
        return notable;
    }

    // A city has seceded: `to` now owns its district. Residents (citizens of `from`
    // standing on that land) choose sides — those with loyalty below the threshold join
    // the new civ where they stand; the rest stay with `from` and, now on foreign soil,
    // walk back to the old kingdom's land (MoveCitizen; placed there directly if no land
    // route exists). Returns how many defected.
    public int DefectCitizens(Civilization from, Civilization to, int loyaltyThreshold)
    {
        _civPopulations.TryGetValue(from.Id, out int fromPop);
        int limit     = Mathf.Max(0, fromPop - 1); // the old kingdom always keeps at least one citizen
        int residents = 0;
        int moved     = 0;

        // Pass 1: the disloyal residents defect
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            if (!IsOwnedBy(new Vector2Int(c.TileX, c.TileY), to.Id)) continue;
            residents++;
            if (c.Loyalty >= loyaltyThreshold || moved >= limit) continue;
            Defect(ref c, to);
            moved++;
        }

        // Pass 2: a new kingdom needs people. If too few chose the prince, the remaining
        // residents are swept along until at least a quarter of them (minimum one) have joined.
        int minimum = Mathf.Min(limit, Mathf.Max(1, residents / 4));
        for (int i = 0; i < _slotHighWater && moved < minimum; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            if (!IsOwnedBy(new Vector2Int(c.TileX, c.TileY), to.Id)) continue;
            Defect(ref c, to);
            moved++;
        }

        // Pass 3: the district was empty — take anyone, so the new kingdom isn't born with
        // zero citizens. They keep their position and, standing on foreign soil, walk over to
        // the new kingdom's land (or are placed there if no land route exists).
        for (int i = 0; i < _slotHighWater && moved < minimum; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            Defect(ref c, to);
            moved++;
        }

        _civPopulations.TryGetValue(to.Id, out int toPop);
        _civPopulations[from.Id] = Mathf.Max(0, fromPop - moved);
        _civPopulations[to.Id]   = toPop + moved;

        // Write through the setters so PeakPopulation stays correct on the rebel side
        from.Population = _civPopulations[from.Id];
        to.Population   = _civPopulations[to.Id];
        return moved;
    }

    private static void Defect(ref Citizen c, Civilization to)
    {
        c.CivId   = to.Id;
        c.Loyalty = DefectorLoyalty;
        // Their old job was with the old kingdom; the new capital's job board takes over
        c.Job   = CitizenJob.None;
        c.WorkX = -1;
        c.WorkY = -1;
    }

    // ── Spawning / killing ────────────────────────────────────────────────────

    // `Vector2Int? at` is a nullable struct: null means "no specific tile — pick a random
    // tile the civ owns" (births); a value pins the spawn to that tile (player placement).
    private void SpawnCitizens(Civilization civ, int count, Vector2Int? at = null)
    {
        int spawned = 0;
        while (spawned < count && _freeSlots.Count > 0)
        {
            int slot = _freeSlots.Pop();
            if (slot >= _slotHighWater) _slotHighWater = slot + 1;
            InitCitizenSlot(slot, civ, at ?? PickSpawnTile(civ));
            spawned++;
        }

        _civPopulations.TryGetValue(civ.Id, out int current);
        _civPopulations[civ.Id] = current + spawned;

        // Write through the Civilization setter so PeakPopulation stays correct.
        civ.Population = _civPopulations[civ.Id];
    }

    private void InitCitizenSlot(int slot, Civilization civ, Vector2Int tile)
    {
        // Salt combines slot index and civ ID so two civs never share seeds for the same slot.
        uint seed = Hash((uint)(slot * 2654435761u) ^ (uint)(civ.Id * 1234567891));
        _citizens[slot] = new Citizen
        {
            Seed                 = seed,
            CivId                = civ.Id,
            TraitAggression      = (Hash(seed ^ 1u) & 0xFFFF) / 65535f,
            TraitFaith           = (Hash(seed ^ 2u) & 0xFFFF) / 65535f,
            TraitIndustriousness = (Hash(seed ^ 3u) & 0xFFFF) / 65535f,
            Loyalty              = StartingLoyalty,
            Job                  = CitizenJob.None,
            WorkX                = -1, // no workplace until their city gives them a job
            WorkY                = -1,
            State                = (byte)AgentState.Idle,
            Alive                = true,
        };

        // Position within the tile, then Prev = Pos so a newborn doesn't slide in from (0,0)
        ref Citizen c = ref _citizens[slot];
        PlaceOnTile(ref c, tile, (uint)slot);
        c.PrevX = c.PosX;
        c.PrevY = c.PosY;
    }

    private void KillOneCitizen(Civilization civ)
    {
        // Linear scan: 10k iterations take < 0.1ms (confirmed by spike results). Starvation
        // can now call this several times per civ per tick, so a heavy famine costs
        // deaths × MaxCitizens — acceptable for now, but a candidate for a batched kill.
        for (int i = 0; i < settings.MaxCitizens; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civ.Id) continue;

            FreeCitizenSlot(i);
            _civPopulations[civ.Id] = Mathf.Max(0, _civPopulations[civ.Id] - 1);
            civ.Population = _civPopulations[civ.Id];
            return;
        }
    }

    private void FreeCitizenSlot(int slot)
    {
        _citizens[slot].Alive = false;
        _citizens[slot].CivId = -1;
        _freeSlots.Push(slot);
    }

    // ── Notable system ────────────────────────────────────────────────────────

    // Returns the living leader for a civ, or null if the civ has no leader yet.
    public Notable GetLeader(int civId)
    {
        if (!_leaderIndex.TryGetValue(civId, out int idx)) return null;
        if (idx < 0 || idx >= _notables.Count)             return null;
        var n = _notables[idx];
        return n.IsAlive ? n : null;
    }

    public IReadOnlyList<Notable> Notables => _notables;

    // Called by god powers, disasters, lost cities and old age (AgeRulers) to kill a notable
    // and trigger succession if needed.
    public void KillNotable(Notable notable)
    {
        if (!notable.IsAlive) return;
        notable.Kill();
        if (notable.Role == NotableRole.Leader)
            TriggerSuccession(notable.CivId, notable.Name);
    }

    private void TriggerSuccession(int civId, string deadLeaderName)
    {
        var civ = civManager.GetCiv(civId);

        // Pick the successor at random from the civ's living citizens. Taking the first
        // living slot would crown the same citizen every time (a Notable is a copy — the
        // citizen behind it lives on), so every king would share one name and one greed.
        // "Reservoir sampling": the n-th candidate replaces the pick with chance 1/n, which
        // gives every citizen an equal chance in a single pass without building a list.
        int pick  = -1;
        int seen  = 0;
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civId) continue;
            seen++;
            if (Random.Range(0, seen) == 0) pick = i; // Range(0, n) is 0…n-1, so this is a 1/n chance
        }

        if (pick >= 0)
        {
            var successor = CreateNotableFromCitizen(pick, civId, NotableRole.Leader);
            if (civ != null)
            {
                CrownLeader(civ, successor);
                // A new ruler clears out part of the old court
                civ.Corruption *= settings.SuccessionCorruptionKeep;
            }
            else
            {
                // No Civilization to update (shouldn't happen) — just record the leader
                _leaderIndex[civId] = _notables.Count;
                _notables.Add(successor);
            }
            SoftenLoyalty(civId); // loyalty was to the old king; the new one starts nearer neutral

            EventBus.Publish(new LeaderDiedEvent(civId, deadLeaderName, successor.Name));
            EventBus.Publish(new CitizenPromotedEvent(civId, successor.Name, "Leader"));
            return;
        }

        // No living citizens — civ is effectively extinct; no successor exists.
        EventBus.Publish(new LeaderDiedEvent(civId, deadLeaderName, ""));
    }

    private Notable CreateLeaderForCiv(int civId)
    {
        for (int i = 0; i < settings.MaxCitizens; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (c.Alive && c.CivId == civId)
                return CreateNotableFromCitizen(i, civId, NotableRole.Leader);
        }
        // Fallback: generate a leader with no backing citizen (shouldn't happen post-seed).
        uint fallbackSeed = Hash((uint)civId * 9999991u);
        return new Notable(GenerateName(fallbackSeed), civId, NotableRole.Leader, 0.5f, 0.5f, 0.5f);
    }

    private Notable CreateNotableFromCitizen(int slot, int civId, NotableRole role)
    {
        ref Citizen c = ref _citizens[slot];
        // TraitCourage doesn't exist on Citizen (not needed for autonomy) — derive it from seed.
        float courage = (Hash(c.Seed ^ 4u) & 0xFFFF) / 65535f;
        // Ambition and fealty only matter for princes, but are derived for everyone so any
        // notable can be reconstructed from the citizen's seed alone.
        float ambition = (Hash(c.Seed ^ 6u) & 0xFFFF) / 65535f;
        float fealty   = (Hash(c.Seed ^ 7u) & 0xFFFF) / 65535f;
        // Greed only matters once they are king (it sets the corruption target), same idea
        float greed    = (Hash(c.Seed ^ 8u) & 0xFFFF) / 65535f;
        return new Notable(GenerateName(c.Seed), civId, role, c.TraitAggression, courage, c.TraitFaith,
                           ambition, fealty, greed);
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    // Called by god powers or disasters that need to remove multiple citizens at once.
    public void KillCitizens(Civilization civ, int count)
    {
        for (int i = 0; i < settings.MaxCitizens && count > 0; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civ.Id) continue;
            FreeCitizenSlot(i);
            _civPopulations[civ.Id] = Mathf.Max(0, _civPopulations[civ.Id] - 1);
            count--;
        }
        civ.Population = _civPopulations.TryGetValue(civ.Id, out int n) ? n : 0;
    }

    // Called by disasters (e.g. plague) that should strike a random cross-section of a civ.
    // KillCitizens always takes the lowest slots, the oldest citizens clustered around the
    // capital. This picks victims evenly from the whole population instead.
    public void KillRandomCitizens(Civilization civ, int count)
    {
        _civPopulations.TryGetValue(civ.Id, out int population);
        int toKill = Mathf.Min(count, population); // can't kill more citizens than are alive
        if (toKill <= 0) return;

        // "Selection sampling": each citizen dies with chance toKill / remaining, where
        // remaining is how many of this civ's citizens are still unvisited. Every citizen
        // gets the same overall chance, and the count comes out exact: once toKill equals
        // remaining, the chance is 1 and everyone left dies. One pass, no temporary list.
        int remaining = population;
        for (int i = 0; i < _slotHighWater && toKill > 0; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civ.Id) continue;

            // Range(0, remaining) is 0…remaining-1, so this is a toKill-in-remaining chance
            if (Random.Range(0, remaining) < toKill)
            {
                FreeCitizenSlot(i);
                _civPopulations[civ.Id] = Mathf.Max(0, _civPopulations[civ.Id] - 1);
                toKill--;
            }
            remaining--; // counted on every visit, whether this citizen died or not
        }
        civ.Population = _civPopulations.TryGetValue(civ.Id, out int n) ? n : 0;
    }

    public int GetPopulation(int civId) =>
        _civPopulations.TryGetValue(civId, out int n) ? n : 0;

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string GenerateName(uint seed)
    {
        string pre = Prefixes[(int)(Hash(seed)       % (uint)Prefixes.Length)];
        string suf = Suffixes[(int)(Hash(seed ^ 0xFFu) % (uint)Suffixes.Length)];
        return pre + suf;
    }

    // Wang hash: strong avalanche, branch-free, zero allocation.
    private static uint Hash(uint x)
    {
        x = (x ^ 61u) ^ (x >> 16);
        x *= 9u;
        x ^= x >> 4;
        x *= 0x27d4eb2du;
        x ^= x >> 15;
        return x;
    }
}

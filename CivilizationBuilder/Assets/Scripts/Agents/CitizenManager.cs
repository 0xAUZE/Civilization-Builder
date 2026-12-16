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
    [SerializeField] private WarSystem           warSystem;  // army march targets; optional (see Initialize)
    [SerializeField] private BoatSystem          boatSystem; // boat pickups for passengers; optional (see Initialize)

    private const byte  StartingLoyalty      = 60;  // newborns and placed citizens: mildly loyal
    private const byte  DefectorLoyalty      = 75;  // rebels start out keen on the king they chose
    private const float PersonalLoyaltyBias  = 25f; // × (faith − aggression): the devout are easier to please
    private const float AtWorkShuffleChance  = 0.15f; // chance per tick a worker shifts position near their workplace
    private const uint  GarrisonSalt         = 0x6A09E667u; // own salt for the "stays home as garrison" roll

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
    // Same idea for army orders. Following one needs the WarSystem (march targets) and the
    // CitySystem (a soldier's home city), so this is true only when both are present.
    private bool _hasWarSystem;
    // Same for boats: without a BoatSystem nobody is ever sent boarding, and anyone found
    // Boarding falls back to Idle
    private bool _hasBoatSystem;
    // And for the CitySystem, which HomeAnchor reads on the movement path
    private bool _hasCitySystem;

    // How many times the off-own-land rescue has placed a citizen on their kingdom's nearest
    // tile (an instant move, usually across water). A diagnostic: with colonies working it
    // should stay near 0. `private set` = readable everywhere, writable only here.
    public int RescueTeleports { get; private set; }

    // Scratch for DefectCitizens: the islands where the old kingdom still owns land
    private readonly HashSet<int> _fromIslands = new();
    // Scratch for FindColonists: distance of each kept candidate, parallel to the result list
    private readonly List<int> _colonistDist = new();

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

        // Same borrow for the WarSystem. GameManager initializes it AFTER this system, but
        // borrowing only needs the component to exist, not to be initialized. Without one,
        // nobody is ever given an army order, so movement is unchanged.
        if (warSystem == null && GameManager.Instance != null)
            warSystem = GameManager.Instance.WarSystem;
        _hasWarSystem = warSystem != null && citySystem != null;

        // And for the BoatSystem, which GameManager initializes after WarSystem
        if (boatSystem == null && GameManager.Instance != null)
            boatSystem = GameManager.Instance.BoatSystem;
        _hasBoatSystem = boatSystem != null;
        _hasCitySystem = citySystem != null;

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
            if (c.Alive) MoveCitizen(ref c, i, (uint)e.TickCount); // i = slot, for BoatSystem lookups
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

        // Soldiers under orders (marching, coming back or defending) belong to their HOME city wherever
        // they stand, usually outside the kingdom. Checked before the "outside any district"
        // skip below, which would otherwise drop them from the census.
        if (c.Order != (byte)ArmyOrder.None)
        {
            // ArmyCity holds City.Id + 1, so - 1 gives the id (and -1, i.e. none, for 0)
            var home = citySystem.GetCity(c.ArmyCity - 1);
            // The Job test is defensive: only soldiers are ever given orders
            if (home == null || home.CivId != c.CivId || c.Job != CitizenJob.Soldier)
            {
                Demobilise(ref c); // home city lost or seceded: service over
                return;
            }
            // Counted at home so the city doesn't hire a replacement while its army is away.
            // No job review or loyalty drift until they are back.
            citySystem.ReportSample(home, c.Loyalty, CitizenJob.Soldier);
            return;
        }

        // Boat passengers (walking to the harbour, or aboard) are out of city life until they step
        // ashore: a job review could hand a boarder a workplace to walk off to, and a passenger at
        // sea stands in no district anyway. Soldiers under orders were counted above, even at sea.
        if (IsOnBoatTrip(c.State)) return;

        // Citizens standing outside their kingdom's districts (crossing foreign or unclaimed
        // land on a trip, or stranded) are skipped this sweep: their job and loyalty are left
        // as they are, and they are missing from their city's head-count until next time.
        var city = citySystem.GetCityAt(new Vector2Int(c.TileX, c.TileY), c.CivId);
        if (city == null) return;

        UpdateJob(ref c, city, tick);
        // "The army of a city" is exactly the soldiers its census counts: a soldier joins the
        // army of whichever city reviewed them; anyone who is not a soldier has no army.
        c.ArmyCity = c.Job == CitizenJob.Soldier ? (ushort)(city.Id + 1) : (ushort)0;
        // A soldier hired (or back home) while his city is under siege joins its defence now.
        // Order is always None here: anyone under orders took the branch above.
        if (c.Job == CitizenJob.Soldier && city.UnderAttack) c.Order = (byte)ArmyOrder.Defend;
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
        // The state roll below would overwrite Boarding/Aboard; BoatSystem owns those states
        if (IsOnBoatTrip(c.State)) return;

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
    // Boat passengers: an Aboard citizen doesn't move here (BoatSystem carries them), and a
    // Boarding citizen walks to their boat's pickup tile ahead of any other trip or order.
    // `slot` is the citizen's index in _citizens, which BoatSystem keys passengers by.
    private void MoveCitizen(ref Citizen c, int slot, uint tick)
    {
        // Last tick's position becomes the interpolation start, even if we stand still
        c.PrevX = c.PosX;
        c.PrevY = c.PosY;

        // On a boat: BoatSystem moves them with it (MovePassengers), after this handler
        if (c.State == (byte)AgentState.Aboard) return;

        // Mid-step: keep walking. Decisions wait until they reach the tile, so a slow step is
        // never abandoned halfway with the dot left between tiles.
        if (c.StepTicks > 0)
        {
            AdvanceStep(ref c);
            return;
        }

        // A soldier in a fight stands his ground until it is decided. WarSystem records, per
        // tile, which kingdoms fought there in its latest pass, so only soldiers whose own
        // kingdom is in the fight hold; anyone else on the tile walks on.
        if (c.Job == CitizenJob.Soldier && _hasWarSystem &&
            warSystem.IsBattleTile(new Vector2Int(c.TileX, c.TileY), c.CivId)) return;

        // Walking to a boat outranks everything below, army orders included. If the trip fails
        // (no boat waiting, no route) WalkToBoat sets them Idle and they carry on as usual.
        if (c.State == (byte)AgentState.Boarding && WalkToBoat(ref c, slot, tick)) return;

        // Army orders outrank every trip below (migrating, commuting, heading home). Almost
        // everyone has no order, so for them this costs one byte compare.
        if (c.Order != (byte)ArmyOrder.None && FollowOrder(ref c, slot, tick)) return;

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
        bool migrating = c.State == (byte)AgentState.Migrating && civ != null;
        // `out var anchor` declares the variable inline; it is only meaningful when this returns true
        if (migrating && TryGetHomeAnchor(civ, here, out var anchor))
        {
            // Migrants head for the capital, or for their own landmass's nearest city when the
            // capital is across the sea (see TryGetHomeAnchor)
            hasDest = true;
            dest    = anchor;
        }
        else if (migrating && onOwnLand && _hasPathSystem)
        {
            // No city of theirs on this landmass to migrate to: stay put, rather than walk into
            // a route that doesn't exist and get rescued across the sea
            return;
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
            // The capital, or the nearest own city on this landmass. With neither, TryGetHomeAnchor
            // leaves `dest` as the capital; the route then comes back Unreachable and the rescue
            // below places them on their kingdom's nearest tile, as before.
            TryGetHomeAnchor(civ, here, out dest);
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
                RescueTeleports++;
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

    // One tick of an army order. Returns true when the order used the tick (a step, a wait for
    // a route map, or holding position); false when the order is over and the citizen should
    // carry on with MoveCitizen's ordinary logic this same tick.
    // `slot` is passed so a soldier stranded overseas can ask BoatSystem for a pickup.
    private bool FollowOrder(ref Citizen c, int slot, uint tick)
    {
        var  here = new Vector2Int(c.TileX, c.TileY);
        // Same roll MoveCitizen makes; here it only salts the step timing and landing spot
        uint r    = Hash(c.Seed ^ (tick * 0x9E3779B1u));

        // Defend has its own rules and never turns into Return, so it returns here and can't
        // fall into the Return code below
        if (c.Order == (byte)ArmyOrder.Defend) return HoldCity(ref c, here, r);

        if (c.Order == (byte)ArmyOrder.March)
        {
            // `out var target` declares the variable inline; it is only filled in when this returns true
            if (_hasWarSystem && warSystem.TryGetMarchTile(c.ArmyCity - 1, out var target))
            {
                // Within a tile of the enemy city: hold here. That is inside its siege radius, and
                // WarSystem's battle pass fights anyone who meets them.
                if ((target - here).sqrMagnitude <= 2) return true;

                var result = RouteStep(here, target, out var next);
                if (result == PathStep.Step)
                {
                    BeginStep(ref c, next, r);
                    return true;
                }
                if (result == PathStep.Pending || result == PathStep.Arrived) return true;
                // Unreachable: no land route to the target; head home instead (below)
            }
            // The order is gone (peace, target lost, no route): start home this same tick
            c.Order = (byte)ArmyOrder.Return;
        }

        // ── Return: walk back into the home city's district ──
        var home = _hasWarSystem ? citySystem.GetCity(c.ArmyCity - 1) : null;
        if (home == null || home.CivId != c.CivId)
        {
            // Home city lost, captured or seceded. The ordinary logic below walks them home, or
            // places them on their kingdom's land if no route exists.
            Demobilise(ref c);
            return false;
        }
        if (citySystem.GetCityAt(here, c.CivId) == home)
        {
            c.Order = (byte)ArmyOrder.None; // home: back to ordinary garrison duty
            return false;
        }

        var back = RouteStep(here, home.Tile, out var step);
        if (back == PathStep.Step)
        {
            BeginStep(ref c, step, r);
            return true;
        }
        if (back == PathStep.Pending) return true;

        // No land route home: an army overseas. Ask for one of its boats waiting off this
        // coast. BoatSystem makes him Boarding (Order stays Return) and WalkToBoat takes him
        // to the beach from next tick.
        if (_hasBoatSystem && boatSystem.RequestPickup(slot)) return true;

        // No boat either: stand down and let the ordinary logic (including the rescue for
        // someone stranded off their kingdom's land) take over
        c.Order = (byte)ArmyOrder.None;
        return false;
    }

    // One tick of the Defend order: walk to the home city's tile and hold ON it while the city
    // is under attack. Attackers hold within a tile of that same tile (FollowOrder), so every
    // besieger who has arrived stands next to every defender who has, and the fight always
    // comes to a decision. Same return meaning as FollowOrder.
    private bool HoldCity(ref Citizen c, Vector2Int here, uint r)
    {
        var home = _hasWarSystem ? citySystem.GetCity(c.ArmyCity - 1) : null;
        if (home == null || home.CivId != c.CivId || c.Job != CitizenJob.Soldier)
        {
            Demobilise(ref c); // home city lost or captured: service over
            return false;
        }

        // Siege lifted. Checked here as well as by StandDownGarrison, so a missed stand-down
        // corrects itself.
        if (!home.UnderAttack)
        {
            c.Order = (byte)ArmyOrder.None;
            return false;
        }

        // On the city tile: hold. Checked here instead of relying on RouteStep's Arrived,
        // because without a PathSystem every route comes back Unreachable, even from the
        // destination itself.
        if (here == home.Tile) return true;

        var result = RouteStep(here, home.Tile, out var next);
        if (result == PathStep.Step)
        {
            BeginStep(ref c, next, r);
            return true;
        }
        if (result == PathStep.Pending || result == PathStep.Arrived) return true;
        // No route to the city: give up the order and carry on as usual
        c.Order = (byte)ArmyOrder.None;
        return false;
    }

    // Ends a soldier's service. Every way out of soldiering must clear ArmyCity and Order too,
    // or a stale home city could later send a non-soldier to war.
    private static void Demobilise(ref Citizen c)
    {
        c.Job      = CitizenJob.None;
        c.WorkX    = -1;
        c.WorkY    = -1;
        c.ArmyCity = 0;
        c.Order    = (byte)ArmyOrder.None;
    }

    // One tick of walking to a boat. Returns true when the walk used the tick (a step, a wait for
    // a route map, or waiting on the pickup tile for BoatSystem to take them aboard); false when
    // the trip is off. They are then Idle and MoveCitizen's ordinary logic carries on this tick.
    private bool WalkToBoat(ref Citizen c, int slot, uint tick)
    {
        // `out var pickup` declares the variable inline; it's only filled in when this returns true
        if (!_hasBoatSystem || !boatSystem.TryGetPickupTile(slot, out var pickup))
        {
            c.State = (byte)AgentState.Idle; // their boat sailed, gave up or sank
            return false;
        }

        // There: wait. Only reached with StepTicks == 0 (mid-step returns earlier), which is
        // what BoatSystem needs to embark them.
        var here = new Vector2Int(c.TileX, c.TileY);
        if (here == pickup) return true;

        var result = RouteStep(here, pickup, out var next);
        if (result == PathStep.Step)
        {
            // Same roll MoveCitizen makes; it only salts the step timing and landing spot
            BeginStep(ref c, next, Hash(c.Seed ^ (tick * 0x9E3779B1u)));
            return true;
        }
        if (result == PathStep.Pending || result == PathStep.Arrived) return true;

        // No land route to the harbour (another landmass, or no PathSystem): give up.
        // BoatSystem drops them from the boat at its next check.
        c.State = (byte)AgentState.Idle;
        return false;
    }

    // ── Boat passengers (BoatSystem decides; these only write the citizen) ────
    //
    // BoatSystem is the authority on who rides which boat. These methods just put a citizen
    // into, through and out of the two boat states. Each checks the slot and that the citizen
    // is alive, so a stale slot can never touch a free or reused entry.

    private static bool IsOnBoatTrip(byte state) =>
        state == (byte)AgentState.Boarding || state == (byte)AgentState.Aboard;

    // A dead, never-used citizen for GetCitizen to hand out for a bad slot (Alive is false)
    private static readonly Citizen NoCitizen = new Citizen { CivId = -1 };

    // Read-only access to one citizen. `ref readonly` returns a reference to the array entry
    // itself, so nothing is copied and the caller can't write through it. A bad slot gets
    // NoCitizen, which is not Alive.
    public ref readonly Citizen GetCitizen(int slot)
    {
        // _slotHighWater is 0 before Initialize, so this also guards a null _citizens array
        if ((uint)slot >= (uint)_slotHighWater) return ref NoCitizen;
        return ref _citizens[slot];
    }

    // Sends a citizen walking to their boat (MoveCitizen → WalkToBoat). Any step in progress
    // finishes first.
    public bool SetBoarding(int slot)
    {
        if (!IsLiveSlot(slot)) return false;
        _citizens[slot].State = (byte)AgentState.Boarding;
        return true;
    }

    // Takes a citizen aboard: they move onto the boat's tile and position. Prev is left alone
    // (the renderer doesn't draw passengers aboard anyway).
    public bool Embark(int slot, Vector2Int boatTile, Vector2 boatPos)
    {
        if (!IsLiveSlot(slot)) return false;
        ref Citizen c = ref _citizens[slot];
        c.TileX     = (short)boatTile.x;
        c.TileY     = (short)boatTile.y;
        c.PosX      = c.GoalX = boatPos.x; // a = b = value sets both
        c.PosY      = c.GoalY = boatPos.y;
        c.StepTicks = 0;
        c.State     = (byte)AgentState.Aboard;
        return true;
    }

    // Every passenger in `slots` who is still alive and aboard takes the boat's tile and
    // position. Index loop: foreach through the IReadOnlyList interface would allocate.
    public void MovePassengers(IReadOnlyList<int> slots, Vector2Int boatTile, Vector2 boatPos)
    {
        for (int i = 0; i < slots.Count; i++)
        {
            int slot = slots[i];
            if (!IsLiveSlot(slot)) continue;
            ref Citizen c = ref _citizens[slot];
            if (c.State != (byte)AgentState.Aboard) continue;
            c.TileX     = (short)boatTile.x;
            c.TileY     = (short)boatTile.y;
            c.PosX      = c.GoalX = boatPos.x;
            c.PosY      = c.GoalY = boatPos.y;
            c.StepTicks = 0;
        }
    }

    // Puts a passenger ashore on shoreTile, Idle. Prev is set to the boat's position, so between
    // this tick and the next the renderer shows them stepping off the boat onto the shore.
    // resetJobs: colonists landing somewhere new lose their job, workplace and army (Demobilise
    // clears exactly those); the colony's job board gives them new ones at the next sweep.
    public bool Disembark(int slot, Vector2Int shoreTile, Vector2 boatPos, bool resetJobs = false)
    {
        if (!IsLiveSlot(slot)) return false;
        ref Citizen c = ref _citizens[slot];
        c.State = (byte)AgentState.Idle;
        if (resetJobs) Demobilise(ref c);
        PlaceOnTile(ref c, shoreTile, (uint)_currentTick);
        c.PrevX = boatPos.x;
        c.PrevY = boatPos.y;
        return true;
    }

    // Ends a boat trip wherever the citizen is: Boarding or Aboard becomes Idle; anything else
    // is left alone. Someone released at sea is then on no land of their kingdom, so the
    // ordinary rescue in MoveCitizen places them on its nearest tile.
    public void ReleasePassenger(int slot)
    {
        if (!IsLiveSlot(slot)) return;
        ref Citizen c = ref _citizens[slot];
        if (IsOnBoatTrip(c.State)) c.State = (byte)AgentState.Idle;
    }

    // In range and alive. (uint) turns a negative slot into a huge one, so one compare checks both ends.
    private bool IsLiveSlot(int slot) =>
        (uint)slot < (uint)_slotHighWater && _citizens[slot].Alive;

    // Fills `result` with up to `count` slots of the residents of `city` who are free to sail
    // as colonists, nearest to `near` (the harbour tile) first. Free = alive, of the city's
    // kingdom, standing in its district, not a soldier, under no army order and not already on
    // a boat. One pass over the citizens, keeping the best `count` in a small list sorted by
    // distance (insertion sort). Fine for a party of 20, and this runs only when a colony is
    // launched.
    public void FindColonists(City city, Vector2Int near, int count, List<int> result)
    {
        result.Clear();
        _colonistDist.Clear();
        if (city == null || count <= 0 || !_hasCitySystem) return;

        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != city.CivId) continue;
            if (c.Job == CitizenJob.Soldier || c.Order != (byte)ArmyOrder.None || IsOnBoatTrip(c.State)) continue;

            var tile = new Vector2Int(c.TileX, c.TileY);
            int dist = (tile - near).sqrMagnitude;
            // List full and this one no nearer than the farthest kept: skip before the district lookup
            if (result.Count == count && dist >= _colonistDist[count - 1]) continue;
            if (citySystem.GetCityAt(tile, c.CivId) != city) continue;

            // Find the insertion point that keeps the lists sorted nearest-first
            int at = result.Count;
            while (at > 0 && _colonistDist[at - 1] > dist) at--;
            if (result.Count == count)
            {
                // Full: drop the farthest to make room (at ≤ count - 1 here, so it stays valid)
                result.RemoveAt(count - 1);
                _colonistDist.RemoveAt(count - 1);
            }
            result.Insert(at, i);
            _colonistDist.Insert(at, dist);
        }
    }

    // ── Armies (orders come from WarSystem) ───────────────────────────────────

    // Sends a city's army out: every living soldier of that city who is not already under
    // orders starts marching, except the garrison, who stay home. WarSystem has stored the
    // target; MoveCitizen reads it each step. WarSystem calls this again for reinforcements.
    // The garrison roll is a hash of each soldier's seed, so the same people stay home every time.
    public void DeployArmy(int cityId)
    {
        var city = citySystem != null ? citySystem.GetCity(cityId) : null;
        if (city == null) return;

        ushort tag   = (ushort)(cityId + 1); // ArmyCity stores City.Id + 1
        int    civId = city.CivId;           // a loyal soldier left behind by a secession or capture
                                             // can still carry the old tag; never march them for the new owner
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.ArmyCity != tag || c.CivId != civId) continue;
            if (c.Job != CitizenJob.Soldier || c.Order != (byte)ArmyOrder.None) continue;
            // (hash & 0xFFFF) / 65535 is a fixed number in [0,1] for this person: below the share = garrison
            if ((Hash(c.Seed ^ GarrisonSalt) & 0xFFFF) / 65535f < settings.ArmyGarrisonShare) continue;
            c.Order = (byte)ArmyOrder.March;
        }
    }

    // The overseas version of DeployArmy (WarSystem, launching a convoy): marches at most
    // maxCount of the city's soldiers, with the same garrison rule, choosing only those standing
    // on `landmass` (the embark harbour's, so they can walk to it; -1 = anywhere) and not already
    // on a boat. Fills `deployed` with the slots it ordered out, for BoatSystem.LaunchConvoy.
    public void DeployArmy(int cityId, int maxCount, List<int> deployed, int landmass)
    {
        deployed.Clear();
        var city = citySystem != null ? citySystem.GetCity(cityId) : null;
        if (city == null || maxCount <= 0) return;

        ushort tag   = (ushort)(cityId + 1); // ArmyCity stores City.Id + 1
        int    civId = city.CivId;
        for (int i = 0; i < _slotHighWater && deployed.Count < maxCount; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.ArmyCity != tag || c.CivId != civId) continue;
            if (c.Job != CitizenJob.Soldier || c.Order != (byte)ArmyOrder.None || IsOnBoatTrip(c.State)) continue;
            // Same fixed garrison roll as DeployArmy, so the same people stay home
            if ((Hash(c.Seed ^ GarrisonSalt) & 0xFFFF) / 65535f < settings.ArmyGarrisonShare) continue;
            if (landmass >= 0 && _hasPathSystem &&
                pathSystem.GetLandmass(new Vector2Int(c.TileX, c.TileY)) != landmass) continue;
            c.Order = (byte)ArmyOrder.March;
            deployed.Add(i);
        }
    }

    // A city has come under attack: its soldiers at home (no other orders) walk to the city
    // tile and hold on it. Its army abroad stays on campaign. Only soldiers of the city's
    // current kingdom.
    public void RallyGarrison(int cityId)
    {
        var city = citySystem != null ? citySystem.GetCity(cityId) : null;
        if (city == null) return;

        ushort tag   = (ushort)(cityId + 1);
        int    civId = city.CivId;
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.ArmyCity != tag || c.CivId != civId) continue;
            if (c.Job != CitizenJob.Soldier || c.Order != (byte)ArmyOrder.None) continue;
            c.Order = (byte)ArmyOrder.Defend;
        }
    }

    // The siege is over: the city's defenders go back to ordinary garrison duty.
    public void StandDownGarrison(int cityId)
    {
        ushort tag = (ushort)(cityId + 1);
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.ArmyCity != tag || c.Order != (byte)ArmyOrder.Defend) continue;
            c.Order = (byte)ArmyOrder.None;
        }
    }

    // Calls a city's marching army home. Soldiers already returning are left alone.
    public void RecallArmy(int cityId)
    {
        ushort tag = (ushort)(cityId + 1);
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.ArmyCity != tag || c.Order != (byte)ArmyOrder.March) continue;
            c.Order = (byte)ArmyOrder.Return;
        }
    }

    // Marching soldiers per home city, in one pass. counts is indexed by city id; the caller
    // sizes and clears it.
    public void CountDeployedByCity(int[] counts)
    {
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.Order != (byte)ArmyOrder.March || c.Job != CitizenJob.Soldier) continue;
            int city = c.ArmyCity - 1;
            // Casting to uint turns a negative index into a huge one, so one compare checks both ends
            if ((uint)city < (uint)counts.Length) counts[city]++;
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

    // The rescue's landing spot: the nearest tile the kingdom owns on the same landmass as
    // `from`, so nobody is moved across water when there is own land they could have walked to.
    // Only when the kingdom owns nothing on that landmass (or `from` is at sea) does it take
    // the nearest owned tile anywhere: the true cross-water rescue.
    private Vector2Int FindNearestOwnedTile(Civilization civ, Vector2Int from)
    {
        int land = _hasPathSystem ? pathSystem.GetLandmass(from) : -1; // -1 = no preference

        var best         = civ.Capital;
        int bestDist     = int.MaxValue;
        var bestHere     = civ.Capital; // nearest on the same landmass
        int bestHereDist = int.MaxValue;
        foreach (var tile in civ.Territory)
        {
            int dist = (tile - from).sqrMagnitude;
            if (dist < bestDist)
            {
                bestDist = dist;
                best     = tile;
            }
            // The landmass lookup only for a tile that would beat the current same-landmass best
            if (land >= 0 && dist < bestHereDist && pathSystem.GetLandmass(tile) == land)
            {
                bestHereDist = dist;
                bestHere     = tile;
            }
        }
        return bestHereDist < int.MaxValue ? bestHere : best;
    }

    // Where a citizen heading "home" (migrating, or walking back from foreign land) should go:
    // the capital if it stands on the citizen's landmass, otherwise the nearest living city of
    // their kingdom on that landmass. Returns false when there is no such place (their only
    // cities are across the sea, or they stand on no landmass); `anchor` is then the capital,
    // which callers may still use as before.
    // Cost: for anyone on the capital's landmass (nearly everyone) it is two array reads. The
    // few travellers on a colony's island scan the city list (tens of entries). No cache: these
    // trips are rare (a migration roll, or walking back from foreign soil), and a cache would
    // need clearing on every founding, capture, secession and relocation.
    private bool TryGetHomeAnchor(Civilization civ, Vector2Int here, out Vector2Int anchor)
    {
        anchor = civ.Capital;
        // No PathSystem means no landmasses: the capital, as before, if the kingdom still holds it
        if (!_hasPathSystem) return IsOwnedBy(civ.Capital, civ.Id);

        int land = pathSystem.GetLandmass(here);
        if (land < 0) return false; // at sea, or on a tile no walker can stand on
        if (pathSystem.GetLandmass(civ.Capital) == land && IsOwnedBy(civ.Capital, civ.Id)) return true;
        if (!_hasCitySystem) return false;

        bool found   = false;
        int  bestSqr = int.MaxValue;
        var  cities  = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++) // index loop: foreach over an IReadOnlyList allocates
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != civ.Id) continue;
            // An owned city tile, so the trip never ends on foreign soil
            if (pathSystem.GetLandmass(city.Tile) != land || !IsOwnedBy(city.Tile, civ.Id)) continue;
            int sqr = (city.Tile - here).sqrMagnitude;
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            anchor  = city.Tile;
            found   = true;
        }
        if (!found) anchor = civ.Capital;
        return found;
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
    // replace a dead prince. Citizens on the tile's landmass are preferred, so a colony's new
    // prince comes from the colony rather than being brought in across the sea; only if the
    // kingdom has nobody there does the nearest citizen anywhere get the post.
    // Returns null if the civ has no living citizens.
    public Notable PromoteNearestCitizen(Civilization civ, Vector2Int tile, NotableRole role)
    {
        int land = _hasPathSystem ? pathSystem.GetLandmass(tile) : -1; // -1 = no preference

        int best         = -1;
        int bestDist     = int.MaxValue;
        int bestHere     = -1; // nearest on the same landmass
        int bestHereDist = int.MaxValue;
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civ.Id) continue;
            // This teleports the chosen citizen, which would pull a passenger off a boat at sea
            if (IsOnBoatTrip(c.State)) continue;
            var pos  = new Vector2Int(c.TileX, c.TileY);
            int dist = (pos - tile).sqrMagnitude;
            if (dist < bestDist)
            {
                bestDist = dist;
                best     = i;
            }
            // The landmass lookup only for a citizen who would beat the current same-landmass best
            if (land >= 0 && dist < bestHereDist && pathSystem.GetLandmass(pos) == land)
            {
                bestHereDist = dist;
                bestHere     = i;
            }
        }
        if (bestHere >= 0) best = bestHere;
        if (best < 0) return null;

        // Prev is left alone, so the renderer shows them travelling to the site this tick
        PlaceOnTile(ref _citizens[best], tile, _citizens[best].Seed);
        return PromoteCitizen(best, civ, role);
    }

    // Promotes one particular citizen, where they stand, into a named Notable: a colony's
    // founder (CitySystem.FoundColony). Princes get a lifespan. Returns null if the slot is not
    // a living citizen of civ.
    public Notable PromoteCitizen(int slot, Civilization civ, NotableRole role)
    {
        if (civ == null || !IsLiveSlot(slot) || _citizens[slot].CivId != civ.Id) return null;

        var notable = CreateNotableFromCitizen(slot, civ.Id, role);
        _notables.Add(notable);
        // Princes age out of office like kings; seeded from the citizen they were
        if (role == NotableRole.Prince) AssignLifespan(notable, _citizens[slot].Seed);
        EventBus.Publish(new CitizenPromotedEvent(civ.Id, notable.Name, role.ToString()));
        return notable;
    }

    // A city has seceded or been captured: `to` now owns its district. Residents (citizens of
    // `from` standing on that land) choose sides. Those with loyalty below the threshold join
    // `to` where they stand, with joinerLoyalty. The rest stay with `from` and, now on foreign
    // soil, walk back to the old kingdom's land (MoveCitizen; placed there directly if no land
    // route exists). Returns how many defected.
    //   forceMinimum — a new rebel kingdom needs people, so passes 2–3 sweep some along; a
    //                  conqueror needs no minimum following (false).
    //   onlyCityId   — when ≥ 0, only `to`-owned tiles administered by that city count as the
    //                  district. A conqueror already owns other land, and the loser's soldiers
    //                  besieging its other cities must not be taken for residents of this one.
    public int DefectCitizens(Civilization from, Civilization to, int loyaltyThreshold,
                              byte joinerLoyalty = DefectorLoyalty, bool forceMinimum = true,
                              int onlyCityId = -1)
    {
        _civPopulations.TryGetValue(from.Id, out int fromPop);
        int limit     = Mathf.Max(0, fromPop - 1); // the old kingdom always keeps at least one citizen
        int residents = 0;
        int moved     = 0;

        // The islands where `from` still owns land. The caller has already moved the tiles, so
        // this is what the old kingdom keeps. One pass over its territory per call.
        _fromIslands.Clear();
        foreach (var pos in from.Territory)
        {
            var info = worldMap.GetTile(pos);
            if (info != null) _fromIslands.Add(info.IslandId);
        }

        // Pass 1: the disloyal residents defect. So do loyal ones whose island the old kingdom
        // no longer holds any of (a colony that seceded or fell): staying loyal would leave them
        // no way home but a rescue across the sea.
        // Boat passengers are skipped in every pass: a boarder or passenger belongs to the boat's
        // kingdom until they step ashore.
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id || IsOnBoatTrip(c.State)) continue;
            if (!IsResident(c.TileX, c.TileY, to.Id, onlyCityId)) continue;
            residents++;
            if (moved >= limit) continue;
            // IsResident has checked the tile, so GetTile can't return null here
            bool fromHoldsIsland = _fromIslands.Contains(worldMap.GetTile(new Vector2Int(c.TileX, c.TileY)).IslandId);
            if (c.Loyalty >= loyaltyThreshold && fromHoldsIsland) continue;
            Defect(ref c, to, joinerLoyalty);
            moved++;
        }

        if (forceMinimum)
        {
            // Pass 2: a new kingdom needs people. If too few chose the prince, the remaining
            // residents are swept along until at least a quarter of them (minimum one) have joined.
            int minimum = Mathf.Min(limit, Mathf.Max(1, residents / 4));
            for (int i = 0; i < _slotHighWater && moved < minimum; i++)
            {
                ref Citizen c = ref _citizens[i];
                if (!c.Alive || c.CivId != from.Id || IsOnBoatTrip(c.State)) continue;
                if (!IsResident(c.TileX, c.TileY, to.Id, onlyCityId)) continue;
                Defect(ref c, to, joinerLoyalty);
                moved++;
            }

            // Pass 3: the district was empty — take anyone, so the new kingdom isn't born with
            // zero citizens. They keep their position and, standing on foreign soil, walk over to
            // the new kingdom's land (or are placed there if no land route exists).
            for (int i = 0; i < _slotHighWater && moved < minimum; i++)
            {
                ref Citizen c = ref _citizens[i];
                if (!c.Alive || c.CivId != from.Id || IsOnBoatTrip(c.State)) continue;
                Defect(ref c, to, joinerLoyalty);
                moved++;
            }
        }

        _civPopulations.TryGetValue(to.Id, out int toPop);
        _civPopulations[from.Id] = Mathf.Max(0, fromPop - moved);
        _civPopulations[to.Id]   = toPop + moved;

        // Write through the setters so PeakPopulation stays correct on the receiving side
        from.Population = _civPopulations[from.Id];
        to.Population   = _civPopulations[to.Id];
        return moved;
    }

    // A kingdom's last city has fallen: every living citizen of `from`, wherever they stand,
    // becomes a citizen of `to`. Soldiers abroad become `to`'s unemployed and walk to its land
    // through the ordinary movement code. Returns how many moved.
    public int AbsorbCitizens(Civilization from, Civilization to, byte loyalty)
    {
        int moved = 0;
        for (int i = 0; i < _slotHighWater; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            Defect(ref c, to, loyalty);
            moved++;
        }

        _civPopulations.TryGetValue(to.Id, out int toPop);
        _civPopulations[from.Id] = 0;
        _civPopulations[to.Id]   = toPop + moved;

        from.Population = 0;
        to.Population   = _civPopulations[to.Id]; // setter keeps PeakPopulation right
        return moved;
    }

    // Standing on land `civId` owns and, if onlyCityId ≥ 0, administered by that city.
    // GetTile returns null off-map, which counts as not resident.
    private bool IsResident(short x, short y, int civId, int onlyCityId)
    {
        var info = worldMap.GetTile(new Vector2Int(x, y));
        return info != null && info.OwnerCivId == civId &&
               (onlyCityId < 0 || info.CityId == onlyCityId);
    }

    private static void Defect(ref Citizen c, Civilization to, byte loyalty)
    {
        c.CivId   = to.Id;
        c.Loyalty = loyalty;
        // Their old job was with the old kingdom; the new kingdom's job board takes over.
        // That includes soldiering: no home army, no orders.
        c.Job      = CitizenJob.None;
        c.WorkX    = -1;
        c.WorkY    = -1;
        c.ArmyCity = 0;
        c.Order    = (byte)ArmyOrder.None;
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

    // Kills one specific citizen (WarSystem's battles). Same bookkeeping as the other kill
    // methods, with no scan. Returns false if the slot is out of range or already free.
    public bool KillCitizen(int slot)
    {
        // _slotHighWater is 0 before Initialize, so this also guards a null _citizens array
        if ((uint)slot >= (uint)_slotHighWater) return false;
        if (!_citizens[slot].Alive) return false;

        int civId = _citizens[slot].CivId;
        FreeCitizenSlot(slot);

        _civPopulations.TryGetValue(civId, out int population);
        _civPopulations[civId] = Mathf.Max(0, population - 1);
        var civ = civManager.GetCiv(civId);
        if (civ != null) civ.Population = _civPopulations[civId]; // setter keeps PeakPopulation right
        return true;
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

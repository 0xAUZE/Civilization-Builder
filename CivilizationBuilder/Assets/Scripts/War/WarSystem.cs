using System.Collections.Generic;
using UnityEngine;

// Wars as objects with rules, and the armies that fight them.
//
// How the pieces fit:
//   • Wars      — one record per pair of kingdoms at war. DeclareWar and MakePeace are the only
//                 places that change Civilization.AtWarWith, so the records and AtWarWith
//                 always agree. Peace starts a truce: the pair can't go to war again for
//                 TruceTicks.
//   • Armies    — each city of a kingdom at war may send its soldiers, less a garrison, against
//                 the nearest enemy city on the same landmass, and later recruits after them.
//                 This class only picks targets and gives orders (CitizenManager.DeployArmy /
//                 RecallArmy / RallyGarrison). CitizenManager walks the soldiers, reading the
//                 target each step through TryGetMarchTile.
//   • Battles   — every tick, soldiers of warring kingdoms within a tile of an enemy may die:
//                 BattleLethality × (enemies / friends) ^ BattleOddsExponent, so the side with
//                 more men near the fight loses fewer of them. A soldier whose own kingdom fought
//                 on his tile in the latest pass holds his ground (IsBattleTile); soldiers of
//                 other kingdoms walk on through.
//   • Sieges    — marching enemy soldiers near a city fill its capture meter unless its own
//                 kingdom is fighting on or next to the city tile
//                 (its garrison holds on the city tile itself, next to every besieger). At 100,
//                 CitySystem.CaptureCity hands the city, its district and the residents who
//                 choose to go over to the besieger. A kingdom that loses its last city is
//                 absorbed and collapses (CollapseSystem.TriggerCollapse, reason "conquest").
//   • Stalemate — a war with no progress (a filling or contested siege, or a capture) for
//                 WarStalemateTicks ends in a white peace.
//   • Peace     — at each review the losing side of a war may sue for peace: a side that has
//                 lost a city to the enemy in this war, or whose MilitaryStrength is below
//                 PeaceOfferStrengthRatio × the enemy's (if both qualify, the weaker offers).
//                 The enemy's ruler accepts with one roll: the calmer the ruler and the older
//                 the war, the likelier (PeaceAcceptChance, PeaceWearinessTicks). Accepted → a
//                 white peace through MakePeace (captured cities stay captured). Refused →
//                 PeaceRefusedEvent. Either way that war gets no new offer for
//                 PeaceOfferCooldownTicks.
public class WarSystem : MonoBehaviour
{
    [SerializeField] private GameSettings        settings;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private CitySystem          citySystem;
    [SerializeField] private CitizenManager      citizenManager;
    [SerializeField] private PathSystem          pathSystem;     // land-route checks; borrowed from GameManager if empty
    [SerializeField] private WorldMap            worldMap;       // map size and tile owners; found on this GameObject if empty
    [SerializeField] private CollapseSystem      collapseSystem; // ends a kingdom whose last city falls; optional
    [SerializeField] private BoatSystem          boatSystem;     // overseas wars; borrowed if empty, optional

    // Ticks between reviews of stalemates, peace offers and army orders. Matches one loyalty sweep at the
    // default CitizenBatchDivisor (10), and ticks start at 1, so each review runs on the same
    // tick a sweep completes and sees a fresh census.
    private const int OrderReviewInterval = 10;
    private const int NoTarget            = -1;
    private const int NoSlot              = -1; // end of a tile's soldier list
    private const int SiegeLogCooldownTicks = 200; // at most one "besieged" log line per city per this many ticks

    // A class rather than a struct so NoteProgress, CountCityLost and the peace review can
    // change a record in place (a struct taken out of a List is a copy).
    private sealed class War
    {
        public int CivA;
        public int CivB;
        public int StartTick;
        public int LastProgressTick;
        public int CitiesLostByA;  // cities CivA has lost to CivB in this war
        public int CitiesLostByB;  // cities CivB has lost to CivA in this war
        public int NextOfferTick;  // no peace offer is made in this war before this tick
    }

    private readonly List<War> _wars = new();

    // Unordered pair of civ ids → tick until which they may not declare war on each other.
    // Not a hot path, so a Dictionary is fine.
    private readonly Dictionary<long, int> _truceUntil = new();

    // Indexed by home city id: the id of the city its army is marching on, or NoTarget.
    // Plain arrays because TryGetMarchTile runs for every marching soldier every step.
    // They grow (doubling) as CitySystem founds cities; city ids are never reused.
    private int[] _armyTarget = System.Array.Empty<int>();
    // Scratch for CountDeployedByCity, kept as a field so reviews don't allocate
    private int[] _deployed   = System.Array.Empty<int>();
    // Indexed by city id: the tick a SiegeBegunEvent was last published for it (-1 = never)
    private int[] _siegeLoggedTick = System.Array.Empty<int>();

    // ── Battle pass scratch (allocated once in Initialize, reused every tick) ──
    // Soldiers of warring kingdoms, bucketed by tile as singly linked lists threaded through
    // two int arrays: _tileHead[tile] is the slot of the first soldier on that tile (NoSlot =
    // none) and _nextInTile[slot] the slot of the next soldier on the same tile. Rebuilding
    // them is one pass over the citizens with no allocation, unlike a List per tile.
    // Tile index = y * width + x.
    private int[] _tileHead    = System.Array.Empty<int>();
    private int[] _nextInTile  = System.Array.Empty<int>();
    // Tiles whose head was set in the latest pass, so only those are reset next pass
    private readonly List<int> _occupiedTiles = new();
    // Per tile: the tick of the latest pass that saw fighting there (-1 = never)
    private int[] _battleStamp = System.Array.Empty<int>();
    // Per tile: which kingdoms' soldiers on it had enemies in that pass, one bit per kingdom
    // (see CivBit). Only meaningful while the tile's _battleStamp matches.
    private ulong[] _battleCivs = System.Array.Empty<ulong>();
    private int   _mapWidth;
    private int   _mapHeight;

    // Per civ id: is that kingdom at war with anyone? Rebuilt at the start of each pass so the
    // bucketing doesn't look up a Civilization per citizen.
    private bool[] _civAtWar = System.Array.Empty<bool>();
    private int    _civCount;

    // Soldiers per kingdom in one block of tiles. Parallel arrays searched linearly: only a
    // handful of kingdoms ever meet in one place, so this beats a Dictionary and never allocates.
    // Not readonly because they double (Array.Resize) if a block ever holds more kingdoms.
    private int[] _tallyCiv     = new int[8];
    private int[] _tallyCount   = new int[8];
    private int[]   _tallyEnemies = new int[8];   // battles only: soldiers in the block hostile to that kingdom
    private float[] _tallyChance  = new float[8]; // battles only: that kingdom's death chance per soldier, before DefenderAdvantage
    private int   _tallyLen;

    // Slots killed in this tick's battles, applied after every tile has been fought
    private readonly List<int> _victims = new();
    // Cities whose capture meter reached 100 this tick, resolved after the siege loop.
    // A list of named tuples: each entry is a (CityId, ConquerorId) pair with readable names.
    private readonly List<(int CityId, int ConquerorId)> _captureQueue = new();

    // True while any city may have capture progress, a capturer or UnderAttack set. Lets the
    // no-war ticks skip the city loop entirely once everything has been tidied.
    private bool _siegeStateDirty;

    private int  _currentTick;
    private bool _hasPathSystem;
    private bool _hasCollapseSystem;
    private bool _hasBoatSystem;
    // Scratch for an overseas launch: the soldiers DeployArmy ordered out, handed to LaunchConvoy
    private readonly List<int> _convoySlots = new();
    private bool _initialized;

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    // Called by GameManager after CitizenManager.Initialize().
    public void Initialize()
    {
        // Every simulation system sits on the WorldSystem GameObject, so an empty slot is filled
        // from this GameObject. GetComponent returns null when there is no such component.
        if (worldMap == null)       worldMap       = GetComponent<WorldMap>();
        if (collapseSystem == null) collapseSystem = GetComponent<CollapseSystem>();
        if (collapseSystem == null && GameManager.Instance != null)
            collapseSystem = GameManager.Instance.CollapseSystem;

        if (settings == null || civManager == null || citySystem == null || citizenManager == null || worldMap == null)
        {
            Debug.LogError("WarSystem: settings, civManager, citySystem, citizenManager or worldMap is unassigned; wars are disabled.");
            return;
        }

        if (pathSystem == null && GameManager.Instance != null)
            pathSystem = GameManager.Instance.PathSystem;
        _hasPathSystem = pathSystem != null;
        if (!_hasPathSystem)
            Debug.LogWarning("WarSystem: no PathSystem; land routes can't be confirmed, so kingdoms can't declare war and armies never march.");

        _hasCollapseSystem = collapseSystem != null;
        if (!_hasCollapseSystem)
            Debug.LogWarning("WarSystem: no CollapseSystem; a kingdom that loses its last city is left with no land or people, and nothing collapses it.");

        // Overseas wars need the BoatSystem. GameManager initializes it right AFTER this system,
        // but borrowing only needs the component to exist. Without one, wars stay on land.
        if (boatSystem == null) boatSystem = GetComponent<BoatSystem>();
        if (boatSystem == null && GameManager.Instance != null)
            boatSystem = GameManager.Instance.BoatSystem;
        _hasBoatSystem = boatSystem != null;

        // GameManager generates the world before any system initializes, so the size is final
        _mapWidth  = worldMap.Width;
        _mapHeight = worldMap.Height;
        int tileCount = _mapWidth * _mapHeight;
        _tileHead    = new int[tileCount];
        _battleStamp = new int[tileCount];
        _battleCivs  = new ulong[tileCount];
        System.Array.Fill(_tileHead, NoSlot);
        System.Array.Fill(_battleStamp, -1);
        _nextInTile  = new int[settings.MaxCitizens]; // one entry per citizen slot
        _occupiedTiles.Clear();

        EnsureCapacity(citySystem.Cities.Count);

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

    private void OnTick(TickEvent e)
    {
        _currentTick = e.TickCount;

        // Fighting and sieges run every tick, but only while some war is on. With no wars the
        // tile lists are stale and must not be read; leftover siege state is tidied instead.
        if (_wars.Count > 0)       RunBattlePass();
        else if (_siegeStateDirty) ClearAllSieges();

        if (e.TickCount % OrderReviewInterval != 0) return;

        // Stalemates and peace offers first: the peace they make recalls armies, so the army
        // review below sees the world after those wars have ended
        EndStalemates();
        ReviewPeaceOffers();
        ReviewArmyOrders();
    }

    // ── Public API: wars ──────────────────────────────────────────────────────

    public bool AreAtWar(int civA, int civB) => FindWar(civA, civB) >= 0;

    public bool InTruce(int civA, int civB) =>
        _truceUntil.TryGetValue(PairKey(civA, civB), out int until) && _currentTick < until;

    // Both alive and different, not already at war, no truce, and a route between them (by
    // land, or by sea from a working harbour: HasRoute).
    public bool CanDeclareWar(Civilization a, Civilization b)
    {
        if (!_initialized || !IsValidPair(a, b) || AreAtWar(a.Id, b.Id)) return false;
        if (InTruce(a.Id, b.Id)) return false;
        return HasRoute(a.Id, b.Id);
    }

    // Starts a war (a is the attacker). `force` (Incite War) skips the truce and land-route
    // checks but still refuses a dead kingdom, a kingdom against itself, or a war that is
    // already on. Returns whether a war started.
    public bool DeclareWar(Civilization a, Civilization b, bool force = false)
    {
        if (!_initialized || !IsValidPair(a, b) || AreAtWar(a.Id, b.Id)) return false;
        if (!force && (InTruce(a.Id, b.Id) || !HasRoute(a.Id, b.Id))) return false;

        a.DeclareWar(b.Id);
        b.DeclareWar(a.Id); // war is always mutual
        // The city-loss counters start at 0 (an int field's default). NextOfferTick = now, so the
        // losing side may sue for peace at the very next review.
        _wars.Add(new War
        {
            CivA = a.Id, CivB = b.Id, StartTick = _currentTick, LastProgressTick = _currentTick,
            NextOfferTick = _currentTick,
        });
        _truceUntil.Remove(PairKey(a.Id, b.Id)); // a god may break a truce; drop the stale entry

        EventBus.Publish(new WarDeclaredEvent(a.Id, b.Id));
        return true;
    }

    // Ends a war without a winner: clears it on both sides, starts the truce, recalls the
    // armies marching on each other, and publishes PeaceMadeEvent. suitorCivId is the side that
    // sued for peace (-1 = nobody sued: a stalemate or Broker Peace). Not at war → does nothing.
    // `= -1` makes the parameter optional, so the existing two-argument calls compile unchanged.
    public void MakePeace(Civilization a, Civilization b, int suitorCivId = -1)
    {
        if (!_initialized || a == null || b == null || a.Id == b.Id) return;
        int index = FindWar(a.Id, b.Id);
        if (index < 0) return;

        _wars.RemoveAt(index);
        a.EndWar(b.Id);
        b.EndWar(a.Id);
        _truceUntil[PairKey(a.Id, b.Id)] = _currentTick + settings.TruceTicks;
        RecallArmiesBetween(a.Id, b.Id);

        EventBus.Publish(new PeaceMadeEvent(a.Id, b.Id, suitorCivId));
    }

    // Marks a war as still going somewhere, so it isn't ended as a stalemate. Called by the
    // siege pass (a meter filling or a contested siege) and when a city is captured.
    public void NoteProgress(int civA, int civB)
    {
        int index = FindWar(civA, civB);
        if (index >= 0) _wars[index].LastProgressTick = _currentTick;
    }

    // ── Public API: armies and battles ────────────────────────────────────────

    // The tile the army of homeCityId is ordered to march to (its target city's tile).
    // Called for every marching soldier on every step, so it is array lookups only.
    public bool TryGetMarchTile(int homeCityId, out Vector2Int tile)
    {
        tile = default;
        // (uint) turns a negative id into a huge number, so one compare checks both ends
        if ((uint)homeCityId >= (uint)_armyTarget.Length) return false;

        int target = _armyTarget[homeCityId];
        if (target == NoTarget) return false;

        // Read live: a capital that relocates takes its army's destination with it, and a
        // retarget at the next review turns marching soldiers without sending them home first
        var city = citySystem.Cities[target];
        if (city.IsDestroyed) return false; // lost since the last review: march home now
        tile = city.Tile;
        return true;
    }

    // The city the army of homeCityId is marching on, or -1. For UI and tests.
    public int GetArmyTarget(int homeCityId) =>
        (uint)homeCityId < (uint)_armyTarget.Length ? _armyTarget[homeCityId] : NoTarget;

    // Calls off a city's campaign and recalls its army. BoatSystem uses it when the last boat of a
    // convoy fails to load, so the soldiers stand down at home instead of trying to march overseas.
    public void CancelArmyOrder(int homeCityId)
    {
        if ((uint)homeCityId >= (uint)_armyTarget.Length) return;
        ClearTarget(homeCityId);
    }

    // Did soldiers of kingdom civId on this tile have enemies around them in the latest battle
    // pass? CitizenManager asks before it moves a soldier, so only those actually fighting hold;
    // an army of another kingdom marching through the same tile keeps walking.
    // CitizenManager's tick handler runs BEFORE this class's, so during tick N it still sees
    // _currentTick = N-1 and the stamps of pass N-1 match; anything asking after our handler
    // sees pass N. Either way the answer is about the latest pass. With no wars the pass doesn't
    // run but _currentTick keeps advancing, so old stamps stop matching by themselves.
    public bool IsBattleTile(Vector2Int tile, int civId)
    {
        // Before Initialize the size is 0, so this also covers the empty arrays
        if ((uint)tile.x >= (uint)_mapWidth || (uint)tile.y >= (uint)_mapHeight) return false;
        int index = tile.y * _mapWidth + tile.x;
        return _battleStamp[index] == _currentTick && (_battleCivs[index] & CivBit(civId)) != 0;
    }

    // One bit of a 64-bit mask per kingdom. `& 63` wraps the id into 0–63, so kingdoms whose ids
    // are 64 apart share a bit. For such a pair this is no worse than the old per-tile stamp:
    // one may wait while the other fights.
    private static ulong CivBit(int civId) => 1UL << (civId & 63);

    // ── Collapse ──────────────────────────────────────────────────────────────

    // Nobody stays at war with a dead kingdom, and no army marches on its (destroyed) cities.
    // No PeaceMadeEvent: the collapse is its own log line.
    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        int dead    = e.CivId;
        var deadCiv = civManager.GetCiv(dead);

        // Backwards, so RemoveAt doesn't shift the records still to be visited
        for (int i = _wars.Count - 1; i >= 0; i--)
        {
            var war = _wars[i];
            if (war.CivA != dead && war.CivB != dead) continue;

            int other = war.CivA == dead ? war.CivB : war.CivA;
            // Civilization is a plain C# class, so `?.` is safe here (not a Unity object)
            civManager.GetCiv(other)?.EndWar(dead);
            deadCiv?.EndWar(other);
            _wars.RemoveAt(i);
        }

        var cities = citySystem.Cities;
        int count  = Mathf.Min(cities.Count, _armyTarget.Length);
        for (int i = 0; i < count; i++)
        {
            int target = _armyTarget[i];
            if (target == NoTarget) continue;

            // The dead kingdom's own armies died with it (CitizenManager freed every citizen),
            // so there is nobody to recall; just forget the order
            if (cities[i].CivId == dead)            _armyTarget[i] = NoTarget;
            else if (cities[target].CivId == dead)  ClearTarget(i);
        }
    }

    // ── Battle pass ───────────────────────────────────────────────────────────

    // One tick of fighting and sieges: bucket the soldiers, fight, bury the dead, update every
    // city's siege, then resolve the captures.
    private void RunBattlePass()
    {
        // A read-only window onto CitizenManager's citizen array: no copy. ReadOnlySpan is a
        // "ref struct", so it can only live in locals and parameters, never in a field.
        var slots = citizenManager.Slots;

        EnsureCapacity(citySystem.Cities.Count); // captures below index _armyTarget by city id
        MarkKingdomsAtWar();
        BucketSoldiers(slots);
        FightBattles(slots);

        // Deaths only now that every tile has been fought: killing during the walk would change
        // the soldiers the remaining tiles count
        for (int i = 0; i < _victims.Count; i++)
            citizenManager.KillCitizen(_victims[i]);
        _victims.Clear();

        // The tile lists still hold the slots of the dead; the siege count skips anyone not Alive.
        // The span still shows the same array, so it sees the deaths.
        UpdateSieges(slots);
        ResolveCaptures();
    }

    private void MarkKingdomsAtWar()
    {
        var civs = civManager.AllCivs;
        _civCount = civs.Count;
        if (_civAtWar.Length < _civCount)
            _civAtWar = new bool[Mathf.Max(16, _civCount * 2)]; // rare: civ ids are never reused

        for (int i = 0; i < _civCount; i++)
        {
            var civ = civs[i];
            _civAtWar[i] = !civ.IsCollapsed && civ.AtWarWith.Count > 0;
        }
    }

    // One pass over every citizen: each living soldier of a kingdom at war is pushed onto the
    // list of the tile he stands on.
    private void BucketSoldiers(System.ReadOnlySpan<Citizen> slots)
    {
        // Empty only the lists filled last pass, not the whole map
        for (int n = 0; n < _occupiedTiles.Count; n++)
            _tileHead[_occupiedTiles[n]] = NoSlot;
        _occupiedTiles.Clear();

        // Only if MaxCitizens changed after Initialize; no need to keep the old contents
        if (_nextInTile.Length < slots.Length) _nextInTile = new int[slots.Length];

        for (int i = 0; i < slots.Length; i++)
        {
            // `ref readonly` reads the citizen where it lies; `var c = slots[i]` would copy all 60 bytes
            ref readonly Citizen c = ref slots[i];
            if (!c.Alive || c.Job != CitizenJob.Soldier) continue;
            if ((uint)c.CivId >= (uint)_civCount || !_civAtWar[c.CivId]) continue;
            // (uint) on a negative short gives a huge number, so one compare checks both ends
            if ((uint)c.TileX >= (uint)_mapWidth || (uint)c.TileY >= (uint)_mapHeight) continue;

            int tile = c.TileY * _mapWidth + c.TileX;
            if (_tileHead[tile] == NoSlot) _occupiedTiles.Add(tile);
            _nextInTile[i]  = _tileHead[tile]; // push onto the front of this tile's list
            _tileHead[tile] = i;
        }
    }

    // Every soldier with enemies in the 3×3 block around him may die, with chance
    // BattleLethality × (enemies / friends) ^ BattleOddsExponent (at most 1), lowered by
    // DefenderAdvantage on his own kingdom's land. Being outnumbered raises the chance and
    // outnumbering lowers it, so numbers count (how sharply is set by the exponent).
    private void FightBattles(System.ReadOnlySpan<Citizen> slots)
    {
        for (int n = 0; n < _occupiedTiles.Count; n++)
        {
            int tile = _occupiedTiles[n];
            int tx   = tile % _mapWidth;
            int ty   = tile / _mapWidth;

            TallyBlock(tx, ty, slots);
            if (_tallyLen < 2) continue; // one kingdom alone in the block: nobody to fight

            // For each kingdom in the block, how many of the soldiers there are its enemies.
            // A kingdom that is present but not at war with it counts for neither side.
            bool anyEnemies = false;
            for (int a = 0; a < _tallyLen; a++)
            {
                int enemies = 0;
                for (int b = 0; b < _tallyLen; b++)
                    if (b != a && AreAtWar(_tallyCiv[a], _tallyCiv[b])) enemies += _tallyCount[b];
                _tallyEnemies[a] = enemies;

                // Every soldier of this kingdom in the block faces the same odds, so the chance is
                // worked out once here rather than per soldier (Mathf.Pow is not free).
                // friends = _tallyCount[a] is never 0: a kingdom is only in the tally once it has a
                // soldier in the block, so the divisor is safe. The (float) cast stops integer
                // division from rounding 3 / 4 down to 0.
                _tallyChance[a] = enemies > 0
                    ? Mathf.Clamp01(settings.BattleLethality *
                                    Mathf.Pow((float)enemies / _tallyCount[a], settings.BattleOddsExponent))
                    : 0f;
                if (enemies > 0) anyEnemies = true;
            }
            if (!anyEnemies) continue;

            // `?.` and `??` are safe on TileInfo (a plain C# class); -1 = nobody owns the tile
            int   owner    = worldMap.GetTile(new Vector2Int(tx, ty))?.OwnerCivId ?? -1;
            ulong fighters = 0; // bit per kingdom whose soldiers on this tile have enemies near
            for (int s = _tileHead[tile]; s != NoSlot; s = _nextInTile[s])
            {
                ref readonly Citizen c = ref slots[s];
                int k = FindTally(c.CivId);
                if (k < 0) continue; // can't happen: the block tally includes this tile

                int enemies = _tallyEnemies[k];
                if (enemies == 0) continue;
                fighters |= CivBit(c.CivId); // `|=` sets this kingdom's bit, keeping the others

                // Already clamped to 1 per kingdom above. The defender's factor comes after the
                // clamp, so even a hopelessly outnumbered man holds on a little longer on his own land.
                float chance = _tallyChance[k];
                if (c.CivId == owner) chance *= settings.DefenderAdvantage;
                if (Random.value < chance) _victims.Add(s);
            }

            // Each occupied tile is visited once per pass, so the mask is simply this pass's
            if (fighters != 0)
            {
                _battleStamp[tile] = _currentTick;
                _battleCivs[tile]  = fighters;
            }
        }
    }

    // Fills the tally with the soldiers per kingdom in the 3×3 block centred on (cx, cy).
    private void TallyBlock(int cx, int cy, System.ReadOnlySpan<Citizen> slots)
    {
        _tallyLen = 0;
        int x0 = Mathf.Max(0, cx - 1), x1 = Mathf.Min(_mapWidth  - 1, cx + 1);
        int y0 = Mathf.Max(0, cy - 1), y1 = Mathf.Min(_mapHeight - 1, cy + 1);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            for (int s = _tileHead[y * _mapWidth + x]; s != NoSlot; s = _nextInTile[s])
                AddToTally(slots[s].CivId);
    }

    private void AddToTally(int civId)
    {
        int k = FindTally(civId);
        if (k >= 0)
        {
            _tallyCount[k]++;
            return;
        }

        if (_tallyLen == _tallyCiv.Length)
        {
            // Array.Resize makes a bigger array and copies the old entries across
            int size = _tallyLen * 2;
            System.Array.Resize(ref _tallyCiv, size);
            System.Array.Resize(ref _tallyCount, size);
            System.Array.Resize(ref _tallyEnemies, size);
            System.Array.Resize(ref _tallyChance, size);
        }
        _tallyCiv[_tallyLen]   = civId;
        _tallyCount[_tallyLen] = 1;
        _tallyLen++;
    }

    private int FindTally(int civId)
    {
        for (int k = 0; k < _tallyLen; k++)
            if (_tallyCiv[k] == civId) return k;
        return -1;
    }

    // ── Sieges ────────────────────────────────────────────────────────────────

    // Every living city of a kingdom at war: count attackers around it, check for fighting at its walls, move its
    // capture meter, rally or stand down its garrison, and queue a capture at 100.
    private void UpdateSieges(System.ReadOnlySpan<Citizen> slots)
    {
        var  cities = citySystem.Cities;
        bool dirty  = false;

        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed) continue;

            var owner = civManager.GetCiv(city.CivId);
            if (owner == null || owner.IsCollapsed || owner.AtWarWith.Count == 0)
            {
                ResetSiege(city); // a kingdom at peace is besieged by nobody
                continue;
            }

            TallyAttackers(city, owner, slots);
            int attacker = DominantAttacker(city.CapturingCivId, out int attackers);

            // The walls hold only while the owner is actually fighting at them. Counting every
            // owner soldier within SiegeRadius used to let a few defenders skirmishing two tiles
            // away freeze the meter for hundreds of ticks while the main besieging army stood
            // idle on the other side of the city, never adjacent to them.
            bool contested = attackers > 0 && FoughtAtWalls(city, owner.Id);

            float progress = city.CaptureProgress;
            int   capturer = city.CapturingCivId;
            if (attackers > 0 && !contested)
            {
                // Unopposed: the strongest besieger fills the meter. A different kingdom taking
                // over the siege starts again from nothing.
                if (capturer != attacker)
                {
                    capturer = attacker;
                    progress = 0f;
                }
                progress += settings.CaptureRatePerTick;
                NoteProgress(owner.Id, attacker);
                if (progress >= 100f) _captureQueue.Add((city.Id, attacker)); // resolved after this loop
            }
            else if (contested)
            {
                // Contested: the meter holds, but fighting at the walls is not a stalemate
                NoteProgress(owner.Id, attacker);
            }
            else
            {
                progress = Mathf.Max(0f, progress - settings.CaptureDecayPerTick);
                if (progress <= 0f) capturer = -1;
            }

            bool underAttack    = attackers > 0;
            bool wasUnderAttack = city.UnderAttack;
            citySystem.SetSiegeState(city, progress, capturer, underAttack);

            // After the state is written, so FollowOrder already sees UnderAttack when it runs
            if (underAttack && !wasUnderAttack)
            {
                citizenManager.RallyGarrison(city.Id);

                // Throttled so a siege flickering in and out of range doesn't spam the log.
                // -1 means this city has never been logged, so the first siege always shows.
                int lastLogged = _siegeLoggedTick[city.Id];
                if (lastLogged < 0 || _currentTick - lastLogged >= SiegeLogCooldownTicks)
                {
                    _siegeLoggedTick[city.Id] = _currentTick;
                    EventBus.Publish(new SiegeBegunEvent(owner.Id, attacker, city.Name));
                }
            }
            else if (!underAttack && wasUnderAttack) citizenManager.StandDownGarrison(city.Id);

            if (progress > 0f || underAttack || capturer != -1) dirty = true;
        }

        _siegeStateDirty = dirty;
    }

    // Did the city's own kingdom fight on the city tile or one of its 8 neighbours in this tick's
    // battle pass? Defenders hold ON the city tile and attackers hold within one tile of it
    // (CitizenManager), so a garrison that has reached its post always shows up here.
    private bool FoughtAtWalls(City city, int ownerId)
    {
        for (int dy = -1; dy <= 1; dy++)
        for (int dx = -1; dx <= 1; dx++)
            if (IsBattleTile(new Vector2Int(city.Tile.x + dx, city.Tile.y + dy), ownerId)) return true;
        return false;
    }

    // Leaves the marching soldiers of kingdoms at war with the city's owner that stand within
    // SiegeRadius of it (a square, clamped to the map) in the tally, per kingdom. Only soldiers
    // on campaign besiege: an enemy patrol wandering its own land near a border city, or an army
    // walking home, would otherwise fill the meter and keep the war from ever ending in a
    // stalemate. Defenders are not counted here; FoughtAtWalls decides whether the walls hold.
    private void TallyAttackers(City city, Civilization owner, System.ReadOnlySpan<Citizen> slots)
    {
        _tallyLen = 0;

        int r  = Mathf.Max(0, settings.SiegeRadius);
        int x0 = Mathf.Max(0, city.Tile.x - r), x1 = Mathf.Min(_mapWidth  - 1, city.Tile.x + r);
        int y0 = Mathf.Max(0, city.Tile.y - r), y1 = Mathf.Min(_mapHeight - 1, city.Tile.y + r);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            for (int s = _tileHead[y * _mapWidth + x]; s != NoSlot; s = _nextInTile[s])
            {
                ref readonly Citizen c = ref slots[s];
                if (!c.Alive) continue; // killed in this tick's battles
                // Soldiers aboard a boat (or walking to one) don't besiege: an army must land first
                if (c.State == (byte)AgentState.Aboard || c.State == (byte)AgentState.Boarding) continue;

                if (c.Order == (byte)ArmyOrder.March && owner.AtWarWith.Contains(c.CivId))
                    AddToTally(c.CivId);
            }
        }
    }

    // The attacking kingdom with the most soldiers in the tally, or -1 if there are none.
    // On a tie the kingdom already besieging (`preferred`) keeps the siege.
    private int DominantAttacker(int preferred, out int attackers)
    {
        attackers = 0;
        int best      = -1;
        int bestCount = 0;
        for (int k = 0; k < _tallyLen; k++)
        {
            int count = _tallyCount[k];
            attackers += count;
            // `>` keeps the first of equals, unless a later equal is the current besieger
            if (count > bestCount || (count == bestCount && _tallyCiv[k] == preferred))
            {
                best      = _tallyCiv[k];
                bestCount = count;
            }
        }
        return best;
    }

    // Clears a city's siege state and stands its garrison down. Does nothing if there is none.
    private void ResetSiege(City city)
    {
        if (city.CaptureProgress <= 0f && city.CapturingCivId == -1 && !city.UnderAttack) return;

        bool wasUnderAttack = city.UnderAttack;
        citySystem.SetSiegeState(city, 0f, -1, false);
        if (wasUnderAttack) citizenManager.StandDownGarrison(city.Id);
    }

    // No wars at all: no siege state may survive. Runs once after the last war ends.
    private void ClearAllSieges()
    {
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
            if (!cities[i].IsDestroyed) ResetSiege(cities[i]);
        _siegeStateDirty = false;
    }

    // Captures queued by UpdateSieges, handled one at a time after every loop over cities and
    // citizens has finished, because a capture moves land and people.
    private void ResolveCaptures()
    {
        for (int i = 0; i < _captureQueue.Count; i++)
        {
            var (cityId, conquerorId) = _captureQueue[i]; // unpacks the tuple into two locals

            // Re-check everything: an earlier capture this tick may have ended this war, or
            // destroyed the loser along with its cities
            var city = citySystem.GetCity(cityId); // null if destroyed
            if (city == null) continue;
            var loser     = civManager.GetCiv(city.CivId); // fetched now: CaptureCity changes city.CivId
            var conqueror = civManager.GetCiv(conquerorId);
            if (loser == null || loser.IsCollapsed || conqueror == null || conqueror.IsCollapsed) continue;
            if (!AreAtWar(loser.Id, conqueror.Id)) continue;

            switch (citySystem.CaptureCity(city, conqueror))
            {
                case CaptureResult.Captured:
                    NoteProgress(loser.Id, conqueror.Id);
                    CountCityLost(loser.Id, conqueror.Id); // lets the loser sue for peace
                    // The loser's army from this city is recalled. On the way back each soldier
                    // finds his home city in foreign hands and demobilises (CitizenManager.FollowOrder).
                    ClearTarget(city.Id);
                    break;

                case CaptureResult.CapturedLastCity:
                    // No recall pass needed: AbsorbCitizens cleared the orders of every one of the
                    // loser's people, and only soldiers of a city's current kingdom are ever sent
                    // out under its tag (DeployArmy)
                    _armyTarget[city.Id] = NoTarget;
                    EventBus.Publish(new WarEndedEvent(conqueror.Id, loser.Id));
                    // The loser now owns no land and no citizens. Its CivCollapsedEvent removes its
                    // wars and army orders here (OnCivCollapsed).
                    if (_hasCollapseSystem) collapseSystem.TriggerCollapse(loser, "conquest");
                    break;

                // CaptureResult.Failed: nothing changed
            }
        }
        _captureQueue.Clear();
    }

    // ── Reviews ───────────────────────────────────────────────────────────────

    private void EndStalemates()
    {
        // Backwards: MakePeace removes record i (one record per pair), which only shifts the
        // records already visited
        for (int i = _wars.Count - 1; i >= 0; i--)
        {
            var war = _wars[i];
            if (_currentTick - war.LastProgressTick < settings.WarStalemateTicks) continue;

            var a = civManager.GetCiv(war.CivA);
            var b = civManager.GetCiv(war.CivB);
            if (a != null && b != null) MakePeace(a, b);
            else _wars.RemoveAt(i); // ids are never reused, so this can't happen; never keep a bad record
        }
    }

    // The losing side of each war may sue for peace (see the header comment). The other side's
    // ruler accepts or refuses with one roll. Runs after EndStalemates, so a war that has just
    // ended as a stalemate is already gone. Allocates nothing.
    private void ReviewPeaceOffers()
    {
        // Backwards: an accepted offer's MakePeace removes record i (one record per pair),
        // which only shifts the records already visited
        for (int i = _wars.Count - 1; i >= 0; i--)
        {
            // Defensive: if anything that reacts to a peace ever ended more than one war, skip
            // indices that no longer exist instead of reading past the end of the list
            if (i >= _wars.Count) continue;

            var war = _wars[i];
            if (_currentTick < war.NextOfferTick) continue; // still cooling down from the last offer

            var a = civManager.GetCiv(war.CivA);
            var b = civManager.GetCiv(war.CivB);
            // OnCivCollapsed removes a dead kingdom's wars, so this shouldn't happen; skip rather than guess
            if (a == null || b == null || a.IsCollapsed || b.IsCollapsed) continue;

            int suitorId = PickSuitor(war, a, b);
            if (suitorId < 0) continue; // neither side is losing badly enough to ask

            // Accepted or refused, this war waits for its next offer (an accepted one removes the
            // record anyway, so this only matters on a refusal)
            war.NextOfferTick = _currentTick + settings.PeaceOfferCooldownTicks;

            int   winnerId = suitorId == a.Id ? b.Id : a.Id; // the side that didn't sue decides
            float chance   = AcceptChance(winnerId, war.StartTick);
            // Random.value can return exactly 1, so a certain acceptance is checked on its own
            bool  accepted = chance >= 1f || Random.value < chance;

            if (accepted) MakePeace(a, b, suitorId); // white peace: each side keeps what it holds
            else          EventBus.Publish(new PeaceRefusedEvent(suitorId, winnerId));
        }
    }

    // The side that sues for peace in this war, or -1 if neither qualifies. A side qualifies if
    // it has lost a city to the other in this war, or is outmatched (IsOutmatched). If both
    // qualify, the weaker offers; on equal strength, the side that lost more cities; still
    // equal, CivA.
    private int PickSuitor(War war, Civilization a, Civilization b)
    {
        float strengthA = a.MilitaryStrength;
        float strengthB = b.MilitaryStrength;
        bool  aQualifies = war.CitiesLostByA > 0 || IsOutmatched(strengthA, strengthB);
        bool  bQualifies = war.CitiesLostByB > 0 || IsOutmatched(strengthB, strengthA);

        if (aQualifies && !bQualifies) return a.Id;
        if (bQualifies && !aQualifies) return b.Id;
        if (!aQualifies)               return -1; // neither qualifies

        // Both qualify. Strength is a soldier count plus StrengthPerCity per city, so an exact
        // float compare is fine here.
        if (strengthA != strengthB) return strengthA < strengthB ? a.Id : b.Id;
        if (war.CitiesLostByA != war.CitiesLostByB)
            return war.CitiesLostByA > war.CitiesLostByB ? a.Id : b.Id;
        return a.Id;
    }

    // Is a kingdom of strength `own` below PeaceOfferStrengthRatio × an enemy of strength `enemy`?
    // An enemy with no strength outmatches nobody, so two kingdoms at 0 never qualify this way.
    // `=>` makes this a one-line (expression-bodied) method.
    private bool IsOutmatched(float own, float enemy) =>
        enemy > 0f && Mathf.Max(0f, own) < settings.PeaceOfferStrengthRatio * enemy;

    // Chance that kingdom winnerId accepts a peace offer in a war that began at startTick:
    // (1 − its ruler's aggression) × PeaceAcceptChance, plus the war's age ÷ PeaceWearinessTicks,
    // clamped to 0–1. A calm ruler may accept early; once PeaceWearinessTicks have passed, every ruler does.
    private float AcceptChance(int winnerId, int startTick)
    {
        // GetLeader returns null when there is no living ruler; `?.` then gives null and `??`
        // a neutral 0.5. Notable is a plain C# class, so `?.` is safe here (not a Unity object).
        float aggression = citizenManager.GetLeader(winnerId)?.TraitAggression ?? 0.5f;
        float chance     = (1f - aggression) * settings.PeaceAcceptChance;

        // 0 or less turns war weariness off (and avoids dividing by zero)
        if (settings.PeaceWearinessTicks > 0)
            chance += (float)(_currentTick - startTick) / settings.PeaceWearinessTicks; // (float) stops integer division rounding down to 0

        return Mathf.Clamp01(chance);
    }

    // Counts a city that loserId gave up to conquerorId in their current war (for peace offers).
    private void CountCityLost(int loserId, int conquerorId)
    {
        int index = FindWar(loserId, conquerorId);
        if (index < 0) return;

        var war = _wars[index];
        if (war.CivA == loserId) war.CitiesLostByA++;
        else                     war.CitiesLostByB++;
    }

    private void ReviewArmyOrders()
    {
        var cities = citySystem.Cities;
        EnsureCapacity(cities.Count);

        // One pass over every citizen counts each city's marching soldiers
        System.Array.Clear(_deployed, 0, _deployed.Length);
        citizenManager.CountDeployedByCity(_deployed);

        for (int i = 0; i < cities.Count; i++)
        {
            var  city      = cities[i];
            bool hasTarget = _armyTarget[i] != NoTarget;
            var  civ       = city.IsDestroyed ? null : civManager.GetCiv(city.CivId);
            bool atWar     = civ != null && !civ.IsCollapsed && civ.AtWarWith.Count > 0;

            // Destroyed city, or a kingdom at peace: no army goes anywhere
            if (!atWar)
            {
                if (hasTarget) ClearTarget(i);
                continue;
            }

            if (hasTarget)
            {
                // Nobody is marching any more (the army died, or every soldier was demobilised):
                // the order lapses, so a fresh army can muster at the next review
                if (_deployed[i] == 0)
                {
                    ClearTarget(i);
                    continue;
                }

                // The target fell or stopped being an enemy: pick the next one and just overwrite
                // the order. Marching soldiers read it live, so they turn without going home first.
                int current = _armyTarget[i];
                if (!IsValidTarget(city, current))
                {
                    // An army overseas only retargets on the landmass it is on (the old target's):
                    // it is not shipped on mid-campaign. A land army only takes land targets.
                    var  old  = cities[current];
                    int  next = IsOverseas(city, current)
                        ? FindNearestOnLandmass(city, pathSystem.GetLandmass(old.Tile), old.Tile)
                        : FindLandTarget(city);
                    if (next == NoTarget)
                    {
                        ClearTarget(i);
                        continue;
                    }
                    _armyTarget[i] = next;
                }

                // A city under siege keeps its soldiers at home. No reinforcements overseas in
                // this stage: they would need a second convoy.
                if (!city.UnderAttack && !IsOverseas(city, _armyTarget[i])) TryReinforce(city, _deployed[i]);
                continue;
            }

            if (city.UnderAttack) continue; // no new campaigns while the enemy is at the gates
            TryIssueOrder(city);
        }
    }

    // Sends a city's army against the nearest enemy city it can reach, once enough soldiers
    // have been called up. DeployArmy keeps the garrison at home. A target on the city's own
    // landmass always comes first. Only when there is none does the army go overseas, and then
    // with no more soldiers than the boats docked at its embark harbour can carry.
    private void TryIssueOrder(City city)
    {
        int soldiers = city.Occupied[(int)CitizenJob.Soldier];
        if (soldiers < settings.ArmyMinSize) return;
        if (soldiers < settings.ArmyReadyShare * city.Openings[(int)CitizenJob.Soldier]) return;

        int target = FindLandTarget(city);
        if (target != NoTarget)
        {
            _armyTarget[city.Id] = target;
            citizenManager.DeployArmy(city.Id);
            return;
        }

        // ── Overseas ──
        target = FindOverseasTarget(city, out var embark);
        if (target == NoTarget) return;

        // Too few boats in port for an army of ArmyMinSize: no campaign yet (the AI builds more)
        int capacity = boatSystem.CountDockedBoats(embark) * settings.BoatCapacity;
        if (capacity < settings.ArmyMinSize) return;

        // Target first: the March order reads it. Only soldiers on the embark harbour's landmass
        // are sent, so every one of them can walk to the boats.
        _armyTarget[city.Id] = target;
        citizenManager.DeployArmy(city.Id, capacity, _convoySlots, pathSystem.GetLandmass(embark.HarbourTile));
        if (_convoySlots.Count >= settings.ArmyMinSize &&
            boatSystem.LaunchConvoy(city.Id, embark, _convoySlots, citySystem.Cities[target]))
            return;

        // Not enough soldiers on hand, or nowhere to land: call it off. ClearTarget recalls anyone
        // just ordered out; they are at home, so they simply stand down.
        ClearTarget(city.Id);
    }

    // A city whose army is already out sends the soldiers it has hired since, once it has at
    // least ArmyMinSize more at home than its garrison needs.
    private void TryReinforce(City city, int deployed)
    {
        int soldiers = city.Occupied[(int)CitizenJob.Soldier]; // the census counts the army abroad too
        int atHome   = soldiers - deployed;
        int garrison = Mathf.CeilToInt(soldiers * settings.ArmyGarrisonShare);
        if (atHome - garrison >= settings.ArmyMinSize)
            citizenManager.DeployArmy(city.Id); // marches only those not already under orders
    }

    // The nearest enemy city on the home city's own landmass (reachable on foot), or NoTarget.
    private int FindLandTarget(City home)
    {
        if (!_hasPathSystem) return NoTarget;
        return FindNearestOnLandmass(home, pathSystem.GetLandmass(home.Tile), home.Tile);
    }

    // The enemy city on `landmass` nearest to `from`, or NoTarget.
    private int FindNearestOnLandmass(City home, int landmass, Vector2Int from)
    {
        if (!_hasPathSystem || landmass < 0) return NoTarget;
        var cities  = citySystem.Cities;
        int best    = NoTarget;
        int bestSqr = int.MaxValue;
        for (int j = 0; j < cities.Count; j++)
        {
            if (!IsEnemyCity(home, j)) continue;
            if (pathSystem.GetLandmass(cities[j].Tile) != landmass) continue;
            int sqr = (cities[j].Tile - from).sqrMagnitude; // squared distance: no square root needed to compare
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            best    = j;
        }
        return best;
    }

    // The nearest enemy city across the sea, and the harbour the army would sail from: the
    // nearest working harbour of the home kingdom on the home city's landmass (the home city
    // itself if it has one) whose sea reaches the target's landmass. NoTarget if there is none.
    // O(cities²); only at army reviews, for cities with no target.
    private int FindOverseasTarget(City home, out City embark)
    {
        embark = null;
        if (!_hasPathSystem || !_hasBoatSystem) return NoTarget;
        int homeLand = pathSystem.GetLandmass(home.Tile);
        if (homeLand < 0) return NoTarget;

        var cities  = citySystem.Cities;
        int best    = NoTarget;
        int bestSqr = int.MaxValue;
        for (int j = 0; j < cities.Count; j++)
        {
            if (!IsEnemyCity(home, j)) continue;
            int land = pathSystem.GetLandmass(cities[j].Tile);
            if (land < 0 || land == homeLand) continue; // same landmass = a land target, not ours
            int sqr = (cities[j].Tile - home.Tile).sqrMagnitude;
            if (sqr >= bestSqr) continue;

            var harbour = FindEmbarkHarbour(home, homeLand, land);
            if (harbour == null) continue;
            bestSqr = sqr;
            best    = j;
            embark  = harbour;
        }
        return best;
    }

    // The working harbour of home's kingdom on homeLand, nearest the home city, whose sea
    // reaches targetLand; or null.
    private City FindEmbarkHarbour(City home, int homeLand, int targetLand)
    {
        City best    = null;
        int  bestSqr = int.MaxValue;
        var  cities  = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.CivId != home.CivId || !boatSystem.HarbourReachesLandmass(city, targetLand)) continue;
            if (pathSystem.GetLandmass(city.HarbourTile) != homeLand) continue; // the army must walk to it
            int sqr = (city.Tile - home.Tile).sqrMagnitude;
            if (sqr >= bestSqr) continue;
            bestSqr = sqr;
            best    = city;
        }
        return best;
    }

    // The city stands, its owner is alive, and that owner is at war with the home city's kingdom.
    private bool IsEnemyCity(City home, int targetId)
    {
        var cities = citySystem.Cities;
        if ((uint)targetId >= (uint)cities.Count) return false;

        var target = cities[targetId];
        if (target.IsDestroyed) return false;

        var owner = civManager.GetCiv(target.CivId);
        if (owner == null || owner.IsCollapsed) return false;
        return AreAtWar(home.CivId, target.CivId); // also rules out the home kingdom's own cities (a captured one included)
    }

    // A target an army already has stays worth marching on while it is an enemy city. Its
    // landmass never changes, so a land target stays on foot. An overseas target was checked
    // for a harbour when the army sailed; the army is there now, so no harbour is needed again.
    private bool IsValidTarget(City home, int targetId) =>
        _hasPathSystem && IsEnemyCity(home, targetId);

    // Is this target on a different landmass from the home city (an overseas campaign)?
    private bool IsOverseas(City home, int targetId)
    {
        var cities = citySystem.Cities;
        if (!_hasPathSystem || (uint)targetId >= (uint)cities.Count) return false;
        return !pathSystem.SameLandmass(home.Tile, cities[targetId].Tile);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void ClearTarget(int homeCityId)
    {
        if (_armyTarget[homeCityId] == NoTarget) return;
        _armyTarget[homeCityId] = NoTarget;
        citizenManager.RecallArmy(homeCityId); // one pass over citizens; only when an order ends
    }

    // Recalls every army of either kingdom that is marching on the other.
    private void RecallArmiesBetween(int civA, int civB)
    {
        var cities = citySystem.Cities;
        int count  = Mathf.Min(cities.Count, _armyTarget.Length);
        for (int i = 0; i < count; i++)
        {
            int target = _armyTarget[i];
            if (target == NoTarget) continue;

            int homeCiv   = cities[i].CivId;
            int targetCiv = cities[target].CivId;
            if ((homeCiv == civA && targetCiv == civB) || (homeCiv == civB && targetCiv == civA))
                ClearTarget(i);
        }
    }

    // A war can be fought between them: by land, or by sea, where a working harbour of either
    // kingdom has a sea that touches a landmass holding a living city of the other.
    private bool HasRoute(int civA, int civB) =>
        HasLandRoute(civA, civB) ||
        (_hasBoatSystem && (boatSystem.CanReachBySea(civA, civB) || boatSystem.CanReachBySea(civB, civA)));

    // Some living city of civA and some living city of civB stand on the same landmass, so an
    // army could walk from one to the other. O(cities²), checked only when a war is considered.
    // Public so CivAI can tell a sea-only war (it needs boats) from a land war.
    public bool HasLandRoute(int civA, int civB)
    {
        if (!_hasPathSystem) return false;

        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var a = cities[i];
            if (a.IsDestroyed || a.CivId != civA) continue;
            for (int j = 0; j < cities.Count; j++)
            {
                var b = cities[j];
                if (b.IsDestroyed || b.CivId != civB) continue;
                if (pathSystem.SameLandmass(a.Tile, b.Tile)) return true;
            }
        }
        return false;
    }

    private static bool IsValidPair(Civilization a, Civilization b) =>
        a != null && b != null && a.Id != b.Id && !a.IsCollapsed && !b.IsCollapsed;

    // Index in _wars of the war between two kingdoms (either order), or -1.
    // Linear scan: there are only ever a handful of wars.
    private int FindWar(int civA, int civB)
    {
        for (int i = 0; i < _wars.Count; i++)
        {
            var war = _wars[i];
            if ((war.CivA == civA && war.CivB == civB) || (war.CivA == civB && war.CivB == civA))
                return i;
        }
        return -1;
    }

    // One 64-bit key for an unordered pair: the smaller id in the high 32 bits, the larger in
    // the low 32, so (3, 7) and (7, 3) give the same key.
    private static long PairKey(int civA, int civB)
    {
        int lo = Mathf.Min(civA, civB);
        int hi = Mathf.Max(civA, civB);
        return ((long)lo << 32) | (uint)hi; // (uint) stops a negative id from filling the high bits
    }

    // Grows the per-city arrays to cover every city id. Doubling keeps the (rare) resizes cheap.
    private void EnsureCapacity(int cityCount)
    {
        if (cityCount <= _armyTarget.Length) return;

        int size = Mathf.Max(16, _armyTarget.Length * 2);
        while (size < cityCount) size *= 2;

        int oldSize = _armyTarget.Length;
        System.Array.Resize(ref _armyTarget, size); // keeps the existing entries
        for (int i = oldSize; i < size; i++) _armyTarget[i] = NoTarget;
        _deployed = new int[size];

        System.Array.Resize(ref _siegeLoggedTick, size); // keeps the existing entries
        for (int i = oldSize; i < size; i++) _siegeLoggedTick[i] = -1; // -1 = never logged
    }
}

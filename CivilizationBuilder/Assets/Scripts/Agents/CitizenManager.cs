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
        }
        // Wrap cursor — each full cycle visits every citizen once.
        _batchCursor = (end >= settings.MaxCitizens) ? 0 : end;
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
            // MoveCitizen walks them one tile per tick toward it (until the next state roll).
            var from = new Vector2Int(c.TileX, c.TileY);
            var to   = civManager.GetCiv(c.CivId)?.Capital ?? from;
            EventBus.Publish(new CitizenMigratedEvent(c.CivId, from, to));
            c.State = (byte)AgentState.Migrating;
        }
    }

    // ── Movement ──────────────────────────────────────────────────────────────

    // One movement step. Citizens only ever step onto an adjacent tile their own civ owns,
    // so they never cross water or wander into foreign land.
    private void MoveCitizen(ref Citizen c, uint tick)
    {
        // Last tick's position becomes the interpolation start, even if we stand still
        c.PrevX = c.PosX;
        c.PrevY = c.PosY;

        var here = new Vector2Int(c.TileX, c.TileY);

        // Stranded: the tile under them was lost (flood, conquest, civil war) or they were
        // placed just outside the border. Walk back to the nearest tile their civ owns.
        if (!IsOwnedBy(here, c.CivId))
        {
            var civ = civManager.GetCiv(c.CivId);
            if (civ == null || civ.Territory.Count == 0) return;
            PlaceOnTile(ref c, FindNearestOwnedTile(civ, here), tick);
            return;
        }

        // Independent roll per citizen per tick (different prime than UpdateCitizenState
        // so movement doesn't correlate with the state roll).
        uint r = Hash(c.Seed ^ (tick * 0x9E3779B1u));

        if (c.State == (byte)AgentState.Migrating)
        {
            var capital = civManager.GetCiv(c.CivId)?.Capital ?? here;
            if (here != capital && TryStepToward(here, capital, c.CivId, out var step))
                PlaceOnTile(ref c, step, r);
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
            var next = here + NeighborOffsets[(start + i) & 7];
            if (!IsOwnedBy(next, c.CivId)) continue;
            PlaceOnTile(ref c, next, r);
            return;
        }
    }

    // Greedy step: the owned neighbor that gets closest to target, if any is closer than here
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

    // Puts the citizen on a tile at a pseudo-random spot inside it. The 0.15–0.85 range
    // keeps dots off the tile edges so they read as "on" the tile.
    private static void PlaceOnTile(ref Citizen c, Vector2Int tile, uint salt)
    {
        uint h = Hash(c.Seed ^ (salt * 2246822519u));
        c.TileX = (short)tile.x;
        c.TileY = (short)tile.y;
        c.PosX  = tile.x + 0.15f + 0.7f * ((h & 0xFFFF) / 65535f);
        c.PosY  = tile.y + 0.15f + 0.7f * ((h >> 16)    / 65535f);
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

            // Starvation: kill one citizen per tick after tolerance is exceeded.
            if (civ.FamineTicks > settings.FamineTolerance)
                KillOneCitizen(civ);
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
    // The citizen appears on the clicked tile; if that tile is just outside the kingdom's
    // border, the stranded check in MoveCitizen walks them in on the next tick.
    public void AddCitizen(Civilization civ, Vector2Int tile) => SpawnCitizens(civ, 1, tile);

    private void SeedCiv(Civilization civ)
    {
        SpawnCitizens(civ, settings.StartingPopulation);
        PromoteLeader(civ);
    }

    // Crowns a leader drawn from the civ's own citizens and records them as current.
    // Public so CivilizationManager can give rebel civs a leader after a civil war.
    public void PromoteLeader(Civilization civ)
    {
        var leader = CreateLeaderForCiv(civ.Id);
        _leaderIndex[civ.Id] = _notables.Count;
        _notables.Add(leader);

        EventBus.Publish(new CitizenPromotedEvent(civ.Id, leader.Name, "Leader"));
    }

    // Moves count citizens between civs in place — same slots, new allegiance.
    // Used by civil wars so the rebel population comes out of the parent, not thin air.
    public void TransferCitizens(Civilization from, Civilization to, int count)
    {
        int moved = 0;

        // Pass 1: the people already living on the seceding land defect first — they
        // simply change allegiance where they stand.
        for (int i = 0; i < _slotHighWater && moved < count; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            if (!IsOwnedBy(new Vector2Int(c.TileX, c.TileY), to.Id)) continue;
            c.CivId = to.Id;
            moved++;
        }

        // Pass 2: not enough residents — anyone else makes up the numbers. They keep their
        // position; MoveCitizen sees them as stranded and walks them to the new civ's land.
        for (int i = 0; i < _slotHighWater && moved < count; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            c.CivId = to.Id;
            moved++;
        }

        _civPopulations.TryGetValue(from.Id, out int fromPop);
        _civPopulations.TryGetValue(to.Id,   out int toPop);
        _civPopulations[from.Id] = Mathf.Max(0, fromPop - moved);
        _civPopulations[to.Id]   = toPop + moved;

        // Write through the setters so PeakPopulation stays correct on the rebel side
        from.Population = _civPopulations[from.Id];
        to.Population   = _civPopulations[to.Id];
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
        // Linear scan is acceptable here: called at most once per civ per tick,
        // and 10k iterations take < 0.1ms (confirmed by spike results).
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

    // Called by god powers or disasters to kill a notable and trigger succession if needed.
    public void KillNotable(Notable notable)
    {
        if (!notable.IsAlive) return;
        notable.Kill();
        if (notable.Role == NotableRole.Leader)
            TriggerSuccession(notable.CivId, notable.Name);
    }

    private void TriggerSuccession(int civId, string deadLeaderName)
    {
        // Promote the first available living citizen of this civ to leader.
        for (int i = 0; i < settings.MaxCitizens; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != civId) continue;

            var successor = CreateNotableFromCitizen(i, civId, NotableRole.Leader);
            _leaderIndex[civId] = _notables.Count;
            _notables.Add(successor);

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
        return new Notable(GenerateName(c.Seed), civId, role, c.TraitAggression, courage, c.TraitFaith);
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

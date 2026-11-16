using System.Collections.Generic;
using UnityEngine;

// Owns the global flat citizen array and all Notable instances.
// Population authority: this system writes civ.Population each tick via ResourcesTickedEvent.
// ResourceSystem accumulates food → GrowthBuffer; CitizenManager flushes that buffer into births.
public class CitizenManager : MonoBehaviour
{
    [SerializeField] private GameSettings       settings;
    [SerializeField] private CivilizationManager civManager;

    // Flat array — all civs' citizens in one allocation, indexed by slot number.
    private Citizen[]  _citizens;
    // Free slot pool: pop a slot to allocate a citizen, push it back on death.
    private Stack<int> _freeSlots;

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
            // Move the citizen to their civ's capital; a future phase can pick a smarter destination.
            var from = new Vector2Int(c.TileX, c.TileY);
            var to   = civManager.GetCiv(c.CivId)?.Capital ?? from;
            EventBus.Publish(new CitizenMigratedEvent(c.CivId, from, to));
            c.TileX = (short)to.x;
            c.TileY = (short)to.y;
            c.State = (byte)AgentState.Migrating;
        }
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
    public void AddCitizen(Civilization civ) => SpawnCitizens(civ, 1);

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
        for (int i = 0; i < settings.MaxCitizens && moved < count; i++)
        {
            ref Citizen c = ref _citizens[i];
            if (!c.Alive || c.CivId != from.Id) continue;
            c.CivId = to.Id;
            c.TileX = (short)to.Capital.x;
            c.TileY = (short)to.Capital.y;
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

    private void SpawnCitizens(Civilization civ, int count)
    {
        int spawned = 0;
        while (spawned < count && _freeSlots.Count > 0)
        {
            int slot = _freeSlots.Pop();
            InitCitizenSlot(slot, civ);
            spawned++;
        }

        _civPopulations.TryGetValue(civ.Id, out int current);
        _civPopulations[civ.Id] = current + spawned;

        // Write through the Civilization setter so PeakPopulation stays correct.
        civ.Population = _civPopulations[civ.Id];
    }

    private void InitCitizenSlot(int slot, Civilization civ)
    {
        // Salt combines slot index and civ ID so two civs never share seeds for the same slot.
        uint seed = Hash((uint)(slot * 2654435761u) ^ (uint)(civ.Id * 1234567891));
        _citizens[slot] = new Citizen
        {
            Seed                 = seed,
            CivId                = civ.Id,
            TileX                = (short)civ.Capital.x,
            TileY                = (short)civ.Capital.y,
            TraitAggression      = (Hash(seed ^ 1u) & 0xFFFF) / 65535f,
            TraitFaith           = (Hash(seed ^ 2u) & 0xFFFF) / 65535f,
            TraitIndustriousness = (Hash(seed ^ 3u) & 0xFFFF) / 65535f,
            State                = (byte)AgentState.Idle,
            Alive                = true,
        };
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

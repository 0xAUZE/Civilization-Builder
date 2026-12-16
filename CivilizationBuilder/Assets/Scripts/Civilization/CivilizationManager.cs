using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Creates and owns all Civilization instances. The only class that may add or
// remove civs. Called by GameManager after world generation completes.
public class CivilizationManager : MonoBehaviour
{
    [SerializeField] private GameSettings      settings;
    [SerializeField] private WorldMap          worldMap;
    [SerializeField] private CitizenManager    citizenManager;
    [SerializeField] private WarSystem         warSystem;  // optional: borrowed from GameManager if empty
    [SerializeField] private CitySystem        citySystem; // optional: the AI's naval step and relocation check
    [SerializeField] private BoatSystem        boatSystem; // optional: harbours, boats, colonies
    [SerializeField] private PathSystem        pathSystem; // optional: colony sites (landmasses, sea bodies)

    private readonly List<Civilization> _civs = new();

    // Looked up on the first tick, not in Initialize: GameManager initializes this system
    // before WarSystem, and the lookup only needs the component to exist. Cached as bools so
    // Unity's overloaded null check isn't repeated every tick.
    private bool _systemsResolved;
    private bool _hasWarSystem;
    private bool _hasCitySystem;
    private bool _hasBoatSystem;
    private bool _hasPathSystem;

    // 12 distinct civ colors; index wraps for any civs beyond this count (including rebellions)
    private static readonly Color[] CivColors =
    {
        new Color(0.85f, 0.20f, 0.20f), // Red
        new Color(0.20f, 0.45f, 0.90f), // Blue
        new Color(0.90f, 0.75f, 0.10f), // Gold
        new Color(0.20f, 0.70f, 0.30f), // Green
        new Color(0.70f, 0.20f, 0.80f), // Purple
        new Color(0.90f, 0.50f, 0.10f), // Orange
        new Color(0.15f, 0.80f, 0.85f), // Cyan
        new Color(0.90f, 0.35f, 0.60f), // Pink
        new Color(0.55f, 0.35f, 0.15f), // Brown
        new Color(0.45f, 0.85f, 0.40f), // Lime
        new Color(0.55f, 0.55f, 0.90f), // Lavender
        new Color(0.90f, 0.90f, 0.40f), // Yellow
    };

    // ── Random name generation ────────────────────────────────────────────────
    // Civ names are root + government type, e.g. "Valmar Dominion" / "Kingdom of Tarwen".
    // Separate tables from CitizenManager's person names — different flavor.

    private static readonly string[] NameRoots1 =
        { "Val", "Tar", "Ker", "Ash", "Bel", "Cor", "Dra", "Eld", "Fal", "Gal",
          "Hol", "Ish", "Jar", "Kal", "Lum", "Mor", "Nar", "Oss", "Pyr", "Rua",
          "Ser", "Tol", "Umb", "Vor", "Wes", "Yor", "Zan" };
    private static readonly string[] NameRoots2 =
        { "mar", "wen", "dor", "eth", "ia", "or", "ath", "una", "ek", "ova",
          "ans", "ile", "und", "ara", "esh", "im", "oth", "ay", "ur", "enn" };
    private static readonly string[] NameTypes =
        { "Empire", "Kingdom", "Dominion", "Republic", "Clans", "Tribes",
          "Confederacy", "Realm", "League", "Dynasty" };

    // Pre-rolled next name so the CivPlacementUI preview always matches the actual spawn
    private string _nextCivName;

    private static string GenerateCivName()
    {
        string root = NameRoots1[Random.Range(0, NameRoots1.Length)]
                    + NameRoots2[Random.Range(0, NameRoots2.Length)];
        string type = NameTypes [Random.Range(0, NameTypes.Length)];
        // Two patterns keep the world map from sounding uniform
        return Random.value < 0.5f ? $"{root} {type}" : $"{type} of {root}";
    }

    // Returns the cached next name, rolling it on first call.
    // `??=` assigns only when the left side is null — safe here because string is
    // a plain C# class, not a UnityEngine.Object (see lessons-learned on fake null).
    private string PeekNextCivName() => _nextCivName ??= GenerateCivName();

    // Hands out the previewed name and rolls a fresh one for the next preview
    private string ConsumeNextCivName()
    {
        string name  = PeekNextCivName();
        _nextCivName = GenerateCivName();
        return name;
    }

    public IReadOnlyList<Civilization> AllCivs => _civs;

    // Filters out collapsed civs — use this in all systems that should ignore dead civs
    public IEnumerable<Civilization> ActiveCivs => _civs.Where(c => !c.IsCollapsed);

    // Returns null if civId is out of range — always guard the result before use
    public Civilization GetCiv(int civId) =>
        civId >= 0 && civId < _civs.Count ? _civs[civId] : null;

    // Preview helpers used by CivPlacementUI to show what the next spawned kingdom will look like
    public Color  GetNextCivColor() => CivColors[_civs.Count % CivColors.Length];
    public string GetNextCivName()  => PeekNextCivName();

    // Called by CollapseSystem after a civ dies. Hook for future respawn logic (Phase 8+).
    public void OnCivCollapsed(Civilization civ) { }

    // Creates a brand-new civ out of a rebellion: the given tiles (the districts of every
    // city that rebelled together, which need not touch each other) move from parent to the
    // new civ, whose capital is the new king's city tile. Called only by CitySystem.Secede,
    // which then handles the cities, citizens, the leader, and the events.
    // Publishes CivExpandedEvent per tile so WorldRenderer repaints the territory, then
    // NewCivSpawnedEvent so EraSystem can set the new civ's era.
    public Civilization SpawnSecessionCiv(Civilization parent, Vector2Int capital, List<Vector2Int> tiles)
    {
        if (tiles == null || tiles.Count == 0) return null;

        int    newId = _civs.Count;
        string name  = GenerateCivName(); // rebels declare a new nation, not "Rebel X"
        Color  color = CivColors[newId % CivColors.Length];

        var newCiv = new Civilization(newId, name, color, capital, 0);
        _civs.Add(newCiv);

        foreach (var pos in tiles)
        {
            parent.LoseTile(pos);
            worldMap.SetOwner(pos, newId);
            newCiv.ClaimTile(pos);
            EventBus.Publish(new CivExpandedEvent(newId, pos)); // WorldRenderer re-paints each tile
        }

        EventBus.Publish(new NewCivSpawnedEvent(newId));
        return newCiv;
    }

    // Hands tiles from one kingdom to another without creating or destroying a civ: a city
    // captured in war takes its district with it. Called only by CitySystem.CaptureCity.
    // Same per-tile steps as SpawnSecessionCiv. A tile `from` doesn't hold (a captured city's
    // own tile, lost earlier to a flood) is simply claimed: HashSet.Remove of a missing item
    // does nothing.
    public void TransferTiles(Civilization from, Civilization to, List<Vector2Int> tiles)
    {
        if (from == null || to == null || tiles == null) return;

        foreach (var pos in tiles)
        {
            from.LoseTile(pos);
            worldMap.SetOwner(pos, to.Id);
            to.ClaimTile(pos);
            EventBus.Publish(new CivExpandedEvent(to.Id, pos)); // WorldRenderer re-paints each tile
        }
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
    }

    // Stagger AI ticks: one civ processes per tick, rotating through all civs.
    // This spreads CPU cost and makes expansion look organic rather than simultaneous.
    private void OnTick(TickEvent e)
    {
        if (_civs.Count == 0) return;
        if (!_systemsResolved) ResolveOptionalSystems();

        var civ = _civs[e.TickCount % _civs.Count];
        // Pass a real null for each missing system, so CivAI's checks are unambiguous
        if (!civ.IsCollapsed)
            civ.AI.Tick(e.TickCount, worldMap, this, _hasWarSystem ? warSystem : null, settings, citizenManager,
                        _hasCitySystem ? citySystem : null,
                        _hasBoatSystem ? boatSystem : null,
                        _hasPathSystem ? pathSystem : null);
    }

    // Fills empty optional slots on the first tick: every simulation system sits on the
    // WorldSystem GameObject with this one, so GetComponent finds it; GameManager's properties
    // are the second fallback. Cached as bools so Unity's null check isn't repeated every tick.
    private void ResolveOptionalSystems()
    {
        _systemsResolved = true;

        if (warSystem == null && GameManager.Instance != null)
            warSystem = GameManager.Instance.WarSystem;
        _hasWarSystem = warSystem != null;
        if (!_hasWarSystem)
            Debug.LogWarning("CivilizationManager: no WarSystem found; kingdoms will never declare war.");

        if (citySystem == null) citySystem = GetComponent<CitySystem>();
        if (pathSystem == null) pathSystem = GetComponent<PathSystem>();
        if (pathSystem == null && GameManager.Instance != null)
            pathSystem = GameManager.Instance.PathSystem;
        if (boatSystem == null) boatSystem = GetComponent<BoatSystem>();
        if (boatSystem == null && GameManager.Instance != null)
            boatSystem = GameManager.Instance.BoatSystem;

        _hasCitySystem = citySystem != null;
        _hasPathSystem = pathSystem != null;
        _hasBoatSystem = boatSystem != null;
        if (!_hasCitySystem || !_hasPathSystem || !_hasBoatSystem)
            Debug.LogWarning("CivilizationManager: CitySystem, PathSystem or BoatSystem not found; kingdoms will never build harbours or send colonists.");
    }

    public void Initialize()
    {
        // No auto-spawn: the player places citizens via CivPlacementController,
        // which calls SpawnNewCiv when enough citizens cluster in a new area.
        EventBus.Subscribe<TickEvent>(OnTick);
    }

    // Creates a brand-new kingdom at the given capital tile. Only valid on unclaimed land.
    // Publishes NewCivSpawnedEvent so EraSystem sets Stone Age; caller must add the first
    // citizen separately via CitizenManager.AddCitizen().
    // Returns null if the tile is invalid or already owned.
    public Civilization SpawnNewCiv(Vector2Int capital)
    {
        var tile = worldMap.GetTile(capital);
        if (tile == null || tile.Data == null || !tile.Data.IsLand || tile.OwnerCivId >= 0)
            return null;

        int    newId  = _civs.Count;
        var    newCiv = new Civilization(newId, ConsumeNextCivName(),
                                         CivColors[newId % CivColors.Length], capital, 0);
        _civs.Add(newCiv);

        ClaimTile(newCiv, capital);
        // Only claim unclaimed passable neighbors — never steal territory from nearby kingdoms
        foreach (var neighbor in worldMap.GetPassableNeighbors(capital))
            if (worldMap.GetTile(neighbor)?.OwnerCivId == -1)
                ClaimTile(newCiv, neighbor);

        EventBus.Publish(new NewCivSpawnedEvent(newId));
        return newCiv;
    }

    // Moves a kingdom stranded on a foodless mountain to a new capital on lower ground.
    // Called only by CivAI. The order of steps matters to subscribers:
    //   release old land → move capital → CivRelocatedEvent (CitySystem moves the capital
    //   city) → claim new land (CivExpandedEvents district the new tiles to that city).
    // Citizens left standing on the abandoned land are walked home by CitizenManager.
    public void RelocateCiv(Civilization civ, Vector2Int newCapital)
    {
        var target = worldMap.GetTile(newCapital);
        if (target == null || target.Data == null || !target.Data.IsLand || target.OwnerCivId >= 0)
            return;

        var from = civ.Capital;

        // Copy the set first: LoseTile removes from Territory, and changing a collection
        // while a foreach is walking it throws InvalidOperationException
        foreach (var pos in new List<Vector2Int>(civ.Territory))
        {
            worldMap.SetOwner(pos, -1);
            civ.LoseTile(pos);
            EventBus.Publish(new CivTileLostEvent(civ.Id, pos)); // WorldRenderer clears the overlay
        }

        civ.MoveCapital(newCapital);

        // Published before claiming so the capital city is already at the new site when
        // the CivExpandedEvents below are districted
        EventBus.Publish(new CivRelocatedEvent(civ.Id, from, newCapital));

        // Same claim pattern as SpawnNewCiv
        ClaimTile(civ, newCapital);
        foreach (var neighbor in worldMap.GetPassableNeighbors(newCapital))
            if (worldMap.GetTile(neighbor)?.OwnerCivId == -1)
                ClaimTile(civ, neighbor);
    }

    // Claims a colony's landing tile and its free walkable neighbours for civ: the same claim
    // pattern as SpawnNewCiv, publishing CivExpandedEvent per tile. Called only by
    // CitySystem.FoundColony, which sets its guard first, so CitySystem doesn't district these
    // tiles or found a city on them before the colony city exists.
    public void ClaimColony(Civilization civ, Vector2Int tile)
    {
        if (civ == null || civ.IsCollapsed) return;
        var info = worldMap.GetTile(tile);
        if (info == null || info.Data == null || !info.Data.IsLand || info.OwnerCivId >= 0) return;

        ClaimTile(civ, tile);
        // Only unclaimed passable neighbours — never another kingdom's land
        foreach (var neighbor in worldMap.GetPassableNeighbors(tile))
            if (worldMap.GetTile(neighbor)?.OwnerCivId == -1)
                ClaimTile(civ, neighbor);
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    private void ClaimTile(Civilization civ, Vector2Int pos)
    {
        worldMap.SetOwner(pos, civ.Id);
        civ.ClaimTile(pos);
        EventBus.Publish(new CivExpandedEvent(civ.Id, pos));
    }
}

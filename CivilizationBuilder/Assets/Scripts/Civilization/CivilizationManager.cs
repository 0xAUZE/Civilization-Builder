using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Creates and owns all Civilization instances. The only class that may add or
// remove civs. Called by GameManager after world generation completes.
public class CivilizationManager : MonoBehaviour
{
    [SerializeField] private GameSettings      settings;
    [SerializeField] private WorldMap          worldMap;
    [SerializeField] private CollapseSystem    collapseSystem;
    [SerializeField] private CitizenManager    citizenManager;

    private readonly List<Civilization> _civs = new();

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

    // Creates a brand-new civ from a set of rebel tiles stripped from parent during a rebellion.
    // Publishes CivExpandedEvent per tile so WorldRenderer paints the territory automatically,
    // then publishes NewCivSpawnedEvent so EraSystem and CitizenManager can seed the new civ.
    public Civilization SpawnRebellionCiv(Civilization parent, List<Vector2Int> rebelTiles)
    {
        if (rebelTiles == null || rebelTiles.Count == 0) return null;

        var    capital = FindCentroid(rebelTiles);
        int    newId   = _civs.Count;
        string name    = GenerateCivName(); // rebels declare a new nation, not "Rebel X"
        Color  color   = CivColors[newId % CivColors.Length];

        var newCiv = new Civilization(newId, name, color, capital, 0);
        _civs.Add(newCiv);

        foreach (var pos in rebelTiles)
        {
            worldMap.SetOwner(pos, newId);
            newCiv.ClaimTile(pos);
            EventBus.Publish(new CivExpandedEvent(newId, pos)); // WorldRenderer re-paints each tile
        }

        EventBus.Publish(new NewCivSpawnedEvent(newId));
        return newCiv;
    }

    // Splits the most distant ~25% of the parent's territory into a brand-new AI civ,
    // with a matching share of its citizens defecting. Called by CollapseSystem when
    // corruption stays critical, and by the Spark Rebellion god power.
    // Returns the rebel civ, or null if the parent is too small to divide.
    public Civilization TriggerCivilWar(Civilization parent)
    {
        // Both sides need at least one tile and one citizen to be viable
        if (parent.Territory.Count < 2 || parent.Population < 2) return null;

        // Periphery rebels first: sort owned tiles farthest-from-capital first.
        // The capital sorts last (distance 0), so the parent always keeps it.
        var tiles = new List<Vector2Int>(parent.Territory);
        tiles.Sort((a, b) =>
            (b - parent.Capital).sqrMagnitude.CompareTo((a - parent.Capital).sqrMagnitude));

        int count      = Mathf.Max(1, tiles.Count / 4);
        var rebelTiles = new List<Vector2Int>(count);
        for (int i = 0; i < count; i++)
        {
            var pos = tiles[i];
            // Unclaim from parent first — SpawnRebellionCiv reassigns ownership and
            // publishes CivExpandedEvent, which re-paints the territory overlay.
            worldMap.SetOwner(pos, -1);
            parent.LoseTile(pos);
            rebelTiles.Add(pos);
        }

        var rebel = SpawnRebellionCiv(parent, rebelTiles);

        // A quarter of the people defect with the land (at least one), then crown
        // their own leader from among the defectors.
        citizenManager.TransferCitizens(parent, rebel, Mathf.Max(1, parent.Population / 4));
        citizenManager.PromoteLeader(rebel);

        // The schism vents the pressure — corruption restarts from zero
        parent.Corruption      = 0f;
        parent.CorruptionTicks = 0;

        EventBus.Publish(new RebellionEvent(parent.Id, rebel.Id));
        return rebel;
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
        var civ = _civs[e.TickCount % _civs.Count];
        if (!civ.IsCollapsed) civ.AI.Tick(e.TickCount, worldMap, this, collapseSystem, settings, citizenManager);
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

    // ── Private helpers ───────────────────────────────────────────────────────

    private void ClaimTile(Civilization civ, Vector2Int pos)
    {
        worldMap.SetOwner(pos, civ.Id);
        civ.ClaimTile(pos);
        EventBus.Publish(new CivExpandedEvent(civ.Id, pos));
    }

    // Returns the tile whose grid position is closest to the island's geometric centroid
    private static Vector2Int FindCentroid(List<Vector2Int> tiles)
    {
        float cx = tiles.Average(t => (float)t.x);
        float cy = tiles.Average(t => (float)t.y);
        var center = new Vector2(cx, cy);
        return tiles.OrderBy(t => (new Vector2(t.x, t.y) - center).sqrMagnitude).First();
    }
}

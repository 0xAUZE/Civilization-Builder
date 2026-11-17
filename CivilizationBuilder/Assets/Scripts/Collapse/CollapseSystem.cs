using System.Collections.Generic;
using UnityEngine;

// Evaluates each active civ every tick. Only two things fully destroy a civ:
// extinction (zero citizens — checked here) and conquest (its last city captured —
// WarSystem calls TriggerCollapse after CitySystem.CaptureCity has handed over its land and
// people). Corruption never collapses a civ; it erodes citizen loyalty, and disloyal cities
// secede under their princes (see CitySystem).
public class CollapseSystem : MonoBehaviour
{
    [SerializeField] private GameSettings settings;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private WorldMap worldMap;
    [SerializeField] private WorldRenderer worldRenderer;

    public void Initialize()
    {
        EventBus.Subscribe<TickEvent>(OnTick);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
    }

    private void OnTick(TickEvent e)
    {
        // Snapshot ActiveCivs to a list — collapse modifies the collection mid-loop
        foreach (var civ in new List<Civilization>(civManager.ActiveCivs))
            CheckExtinction(civ);
    }

    // ── Per-tick checks ───────────────────────────────────────────────────────

    // Famine no longer collapses a civ directly — starvation kills a share of the
    // unfed citizens each tick (CitizenManager) until the population hits zero and lands here.
    private void CheckExtinction(Civilization civ)
    {
        if (civ.IsCollapsed) return;
        // PeakPopulation guard: a freshly placed civ has 0 population for a moment
        // before its first citizen is added — don't collapse it in that window.
        if (civ.Population <= 0 && civ.PeakPopulation > 0)
            TriggerCollapse(civ, "extinction");
    }

    // ── Collapse execution ────────────────────────────────────────────────────

    // Public so WarSystem can end a conquered kingdom (reason "conquest"). After a conquest the
    // civ already owns no tiles and no citizens, so the tile loop below has nothing to do.
    public void TriggerCollapse(Civilization civ, string reason)
    {
        // Revert all owned tiles to unclaimed and mark as ruins before clearing Territory
        foreach (var pos in civ.Territory)
        {
            worldMap.SetOwner(pos, -1);
            var tile = worldMap.GetTile(pos);
            if (tile != null) tile.HasRuins = true;
            worldRenderer.ClearTerritoryTile(pos);
        }

        civ.Collapse(); // sets IsCollapsed, clears Territory
        civManager.OnCivCollapsed(civ);
        EventBus.Publish(new CivCollapsedEvent(civ.Id, reason));
    }
}

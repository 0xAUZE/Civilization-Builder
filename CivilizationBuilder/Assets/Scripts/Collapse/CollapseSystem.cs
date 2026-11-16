using System.Collections.Generic;
using UnityEngine;

// Evaluates each active civ every tick. Only two things fully destroy a civ:
// extinction (zero citizens — checked here) and conquest (capital captured —
// CivAI calls TriggerCollapse directly). Sustained critical corruption no longer
// collapses a civ; it fragments it via a civil war instead.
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
        // Snapshot ActiveCivs to a list — civil war / collapse modifies the collection mid-loop
        foreach (var civ in new List<Civilization>(civManager.ActiveCivs))
        {
            CheckCivilWar(civ);
            CheckExtinction(civ);
        }
    }

    // ── Per-tick checks ───────────────────────────────────────────────────────

    // Corruption held at/above CorruptionThreshold for CorruptionTolerance ticks
    // fragments the civ: the periphery secedes as a new AI civ (see TriggerCivilWar).
    private void CheckCivilWar(Civilization civ)
    {
        if (civ.IsCollapsed) return;
        if (civ.CorruptionTicks <= settings.CorruptionTolerance) return;

        // Re-arm the tolerance window even if the split is refused (civ too small
        // to divide) so we don't retry every tick while corruption sits at the cap.
        civ.CorruptionTicks = 0;
        civManager.TriggerCivilWar(civ);
    }

    // Famine no longer collapses a civ directly — starvation kills one citizen per
    // tick (CitizenManager) until the population hits zero and lands here.
    private void CheckExtinction(Civilization civ)
    {
        if (civ.IsCollapsed) return;
        // PeakPopulation guard: a freshly placed civ has 0 population for a moment
        // before its first citizen is added — don't collapse it in that window.
        if (civ.Population <= 0 && civ.PeakPopulation > 0)
            TriggerCollapse(civ, "extinction");
    }

    // ── Collapse execution ────────────────────────────────────────────────────

    // Public so Phase 7 (war conquest) and Phase 8 (corruption) can trigger collapse directly.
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

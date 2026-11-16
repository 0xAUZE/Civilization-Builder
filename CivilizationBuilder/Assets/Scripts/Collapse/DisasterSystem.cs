using System.Collections.Generic;
using UnityEngine;

// Rolls random disasters against active civs each tick.
// Three types: Famine (suppresses food yield for a duration), Plague (kills the leader,
// triggering Notable succession), Flood (destroys coastal tiles and marks them as ruins).
// Each type publishes a DisasterEvent so the EventLog UI can report it.
public class DisasterSystem : MonoBehaviour
{
    [SerializeField] private GameSettings        settings;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private WorldMap            worldMap;
    [SerializeField] private WorldRenderer       worldRenderer;
    [SerializeField] private CitizenManager      citizenManager;

    // Tracks ticks remaining on active famine disasters, keyed by civId.
    private readonly Dictionary<int, int> _famineDisasterTicks = new();

    public void Initialize()
    {
        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnTick(TickEvent e)
    {
        // Tick down active famines first so the "don't stack" guard is accurate.
        TickActiveFamines();

        foreach (var civ in new List<Civilization>(civManager.ActiveCivs))
        {
            if (Random.value < settings.DisasterChancePerTick)
                RollDisaster(civ);
        }
    }

    private void TickActiveFamines()
    {
        // Iterate a snapshot of the keys, not the dictionary itself. On Unity's Mono runtime,
        // even overwriting an existing key's value (dict[key] = x) invalidates a live
        // enumerator and throws "Collection was modified" on the next MoveNext().
        foreach (int civId in new List<int>(_famineDisasterTicks.Keys))
        {
            int remaining = _famineDisasterTicks[civId] - 1;
            if (remaining <= 0)
            {
                var civ = civManager.GetCiv(civId);
                if (civ != null && !civ.IsCollapsed) civ.FoodModifier = 1f;
                _famineDisasterTicks.Remove(civId);
            }
            else
            {
                _famineDisasterTicks[civId] = remaining;
            }
        }
    }

    // Weighted roll: 40% Famine, 35% Plague, 25% Flood.
    private void RollDisaster(Civilization civ)
    {
        float roll = Random.value;
        if      (roll < 0.40f) StrikeFamine(civ);
        else if (roll < 0.75f) StrikePlague(civ);
        else                   StrikeFlood(civ);
    }

    private void StrikeFamine(Civilization civ)
    {
        if (_famineDisasterTicks.ContainsKey(civ.Id)) return; // don't stack

        civ.FoodModifier = settings.DisasterFoodModifier;
        _famineDisasterTicks[civ.Id] = settings.DisasterFamineDuration;
        EventBus.Publish(new DisasterEvent(civ.Id, "Famine", civ.Capital));
    }

    private void StrikePlague(Civilization civ)
    {
        // Kill the leader to demonstrate Notable death and succession.
        var leader = citizenManager.GetLeader(civ.Id);
        if (leader != null) citizenManager.KillNotable(leader);
        EventBus.Publish(new DisasterEvent(civ.Id, "Plague", civ.Capital));
    }

    private void StrikeFlood(Civilization civ)
    {
        // Collect all coast tiles in the civ's territory; fizzles if there are none.
        var coastal = new List<Vector2Int>();
        foreach (var pos in civ.Territory)
        {
            if (worldMap.GetTile(pos)?.Terrain == TerrainType.Coast)
                coastal.Add(pos);
        }
        if (coastal.Count == 0) return;

        // Fisher-Yates shuffle so the tiles we destroy aren't always the same ones.
        for (int i = coastal.Count - 1; i > 0; i--)
        {
            int j = Random.Range(0, i + 1);
            (coastal[i], coastal[j]) = (coastal[j], coastal[i]);
        }

        int count = Mathf.Min(3, coastal.Count);
        for (int i = 0; i < count; i++)
        {
            var pos  = coastal[i];
            var tile = worldMap.GetTile(pos);
            worldMap.SetOwner(pos, -1);
            civ.LoseTile(pos);
            if (tile != null) tile.HasRuins = true;
            worldRenderer.ClearTerritoryTile(pos);
        }

        EventBus.Publish(new DisasterEvent(civ.Id, "Flood", coastal[0]));
    }

    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        // Remove tracking so we don't try to restore FoodModifier on a dead civ.
        _famineDisasterTicks.Remove(e.CivId);
    }
}

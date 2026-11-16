using System.Collections.Generic;
using UnityEngine;

// Rolls random disasters against active civs each tick.
// Three types, picked by the weights in GameSettings: Famine (suppresses food yield for a
// duration), Plague (kills a share of the citizens and may also kill the ruler, triggering
// succession), Flood (destroys coastal tiles and marks them as ruins).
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

    // Weighted roll using GameSettings' Famine/Plague/Flood weights. The weights are relative,
    // so they don't need to sum to 100. If they're all zero, no disaster happens.
    private void RollDisaster(Civilization civ)
    {
        float famine = settings.DisasterFamineWeight;
        float plague = settings.DisasterPlagueWeight;
        float total  = famine + plague + settings.DisasterFloodWeight;
        if (total <= 0f) return; // every weight is zero: disasters are switched off

        // Scale a 0–1 roll up to 0–total, then walk the weights cumulatively: each type
        // owns a slice of that range as wide as its weight
        float roll = Random.value * total;
        if      (roll < famine)          StrikeFamine(civ);
        else if (roll < famine + plague) StrikePlague(civ);
        else                             StrikeFlood(civ);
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
        // CeilToInt rounds up, so any plague on a populated kingdom kills at least one citizen.
        // The cap at Population - 1 means a plague alone never causes extinction; Max(0, …)
        // guards the Population == 0 case, where Population - 1 would be negative.
        int deaths = Mathf.CeilToInt(civ.Population * settings.PlagueDeathShare);
        deaths     = Mathf.Max(0, Mathf.Min(deaths, civ.Population - 1));

        // Citizens die first, so the random successor picked by TriggerSuccession comes from
        // the survivors. Random victims, so the plague doesn't hit the same people every time.
        if (deaths > 0) citizenManager.KillRandomCitizens(civ, deaths);

        // Decide now whether the ruler dies, so the log line can say so
        var  leader    = citizenManager.GetLeader(civ.Id);
        bool rulerDies = leader != null && Random.value < settings.PlagueKingDeathChance;

        // The ruler is a Notable, not a citizen slot, so they're named apart from the count
        string detail;
        if (deaths > 0) detail = rulerDies ? $"{deaths} citizens dead, and the ruler" : $"{deaths} citizens dead";
        else            detail = rulerDies ? "the ruler dies"                         : "no deaths";

        // Publish before killing the ruler. The log shows the newest entry first, so the
        // succession line (from LeaderDiedEvent) lands just above the plague that caused it
        EventBus.Publish(new DisasterEvent(civ.Id, "Plague", civ.Capital, detail));

        if (rulerDies) citizenManager.KillNotable(leader); // KillNotable triggers succession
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

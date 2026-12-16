using System.Collections.Generic;
using UnityEngine;

// Exposes the six god powers the player can activate. Powers are free and
// unlimited — the player is a god. Timed effects (Bless Harvest, Call Drought)
// restore FoodModifier automatically when their duration expires.
public class GodPowerSystem : MonoBehaviour
{
    [SerializeField] private CivilizationManager  civManager;
    [SerializeField] private WorldMap             worldMap;
    [SerializeField] private CitizenManager       citizenManager;
    [SerializeField] private CitySystem           citySystem;
    [SerializeField] private WarSystem            warSystem; // optional: borrowed from GameManager if empty
    [SerializeField] private PathSystem           pathSystem; // optional (Incite War across the sea): borrowed if empty
    [SerializeField] private GodPowerDefinition[] godPowers; // assign 6 assets in Inspector order

    // Immediate loyalty swing (points, 0–100 scale) each power causes among the civ's citizens
    private const int BlessLoyaltyGain  = 15;
    private const int DroughtLoyaltyHit = 10;
    private const int SmiteLoyaltyHit   = 10;

    public int SelectedCivId { get; private set; } = -1;
    public int PowerCount    => godPowers?.Length ?? 0;

    // Timed food modifier effects keyed by civId — mirrors DisasterSystem's famine tracker
    private readonly Dictionary<int, int> _foodModifierTicks = new();

    public void Initialize()
    {
        // Same fallback as CitizenManager's PathSystem: an empty slot borrows GameManager's
        if (warSystem == null && GameManager.Instance != null)
            warSystem = GameManager.Instance.WarSystem;
        if (pathSystem == null && GameManager.Instance != null)
            pathSystem = GameManager.Instance.PathSystem;

        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnTick(TickEvent e)
    {
        TickFoodModifiers();
    }

    private void TickFoodModifiers()
    {
        // Iterate a snapshot of the keys — writing to a Dictionary (even an existing key)
        // while enumerating it throws "Collection was modified" on Unity's Mono runtime.
        foreach (int civId in new List<int>(_foodModifierTicks.Keys))
        {
            int remaining = _foodModifierTicks[civId] - 1;
            if (remaining <= 0)
            {
                var civ = civManager.GetCiv(civId);
                if (civ != null && !civ.IsCollapsed) civ.FoodModifier = 1f;
                _foodModifierTicks.Remove(civId);
            }
            else
                _foodModifierTicks[civId] = remaining;
        }
    }

    // ── Public query API ──────────────────────────────────────────────────────

    public GodPowerDefinition GetDefinition(int index)  => godPowers[index];

    // No energy or cooldown gating — a power is usable whenever a living civ is selected
    public bool CanActivate(int powerIndex)
    {
        if (powerIndex < 0 || powerIndex >= PowerCount) return false;
        if (SelectedCivId < 0) return false;
        var civ = civManager.GetCiv(SelectedCivId);
        return civ != null && !civ.IsCollapsed;
    }

    public bool TryActivate(int powerIndex)
    {
        if (!CanActivate(powerIndex)) return false;
        var civ = civManager.GetCiv(SelectedCivId);

        switch (powerIndex)
        {
            case 0: BlessHarvest(civ);   break;
            case 1: CallDrought(civ);    break;
            case 2: InciteWar(civ);      break;
            case 3: SparkRebellion(civ); break;
            case 4: BrokerPeace(civ);    break;
            case 5: Smite(civ);          break;
        }

        EventBus.Publish(new GodPowerUsedEvent(godPowers[powerIndex].PowerName, civ.Id, civ.Capital));
        return true;
    }

    // ── Power implementations ─────────────────────────────────────────────────

    private void BlessHarvest(Civilization civ)
    {
        civ.FoodModifier = 2f;
        int dur = godPowers[0].EffectDurationTicks;
        if (dur > 0) _foodModifierTicks[civ.Id] = dur;
        citizenManager.AdjustLoyalty(civ.Id, BlessLoyaltyGain); // a blessed harvest endears the king
    }

    private void CallDrought(Civilization civ)
    {
        civ.FoodModifier = 0.1f;
        int dur = godPowers[1].EffectDurationTicks;
        if (dur > 0) _foodModifierTicks[civ.Id] = dur;
        citizenManager.AdjustLoyalty(civ.Id, -DroughtLoyaltyHit); // the people blame the king
    }

    private void InciteWar(Civilization civ)
    {
        if (warSystem == null) { Debug.LogWarning("GodPowerSystem: no WarSystem; Incite War fizzles."); return; }

        // Force war with the first border neighbour that can take one; fizzles if none can.
        // force: a god ignores truces and the land-route rule. DeclareWar still refuses a dead
        // kingdom or one already at war with this one, and returns whether a war started.
        var landIds = DiplomacyStrategy.FindNeighboringCivIds(civ, worldMap);
        foreach (var id in landIds)
        {
            var neighbor = civManager.GetCiv(id);
            if (neighbor == null) continue;
            if (warSystem.DeclareWar(civ, neighbor, force: true)) return;
        }

        // No land neighbour could take one: anyone across the sea. Neither side needs a harbour
        // yet; the AI's wartime naval step builds one and the transports.
        if (pathSystem == null || citySystem == null) return;
        foreach (var id in DiplomacyStrategy.FindSeaReachableCivIds(civ, civManager.AllCivs, citySystem, pathSystem, landIds))
        {
            var neighbor = civManager.GetCiv(id);
            if (neighbor == null) continue;
            if (warSystem.DeclareWar(civ, neighbor, force: true)) return;
        }
    }

    private void SparkRebellion(Civilization civ)
    {
        // Forces the kingdom's least loyal non-capital city to secede under its prince —
        // the same split that sustained unrest causes on its own. Fizzles (returns false)
        // if the kingdom has no city besides its capital.
        citySystem.ForceSecession(civ);
    }

    private void BrokerPeace(Civilization civ)
    {
        if (warSystem == null) { Debug.LogWarning("GodPowerSystem: no WarSystem; Broker Peace fizzles."); return; }

        // Snapshot the set: MakePeace removes from AtWarWith while we would be walking it
        foreach (var enemyId in new List<int>(civ.AtWarWith))
        {
            var enemy = civManager.GetCiv(enemyId);
            if (enemy != null) warSystem.MakePeace(civ, enemy);
        }
    }

    private void Smite(Civilization civ)
    {
        var leader = citizenManager.GetLeader(civ.Id);
        if (leader != null) citizenManager.KillNotable(leader);

        int killCount = Mathf.Max(1, civ.Population / 4);
        citizenManager.KillCitizens(civ, killCount);
        citizenManager.AdjustLoyalty(civ.Id, -SmiteLoyaltyHit); // survivors lose faith in the crown
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnCivSelected(CivSelectedEvent e) => SelectedCivId = e.CivId;

    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        _foodModifierTicks.Remove(e.CivId);
        if (SelectedCivId == e.CivId) SelectedCivId = -1;
    }
}

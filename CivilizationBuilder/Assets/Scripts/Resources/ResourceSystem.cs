using UnityEngine;

// Per-tick resource accumulation for all civs.
// Reads TerrainData yields from every owned tile, subtracts what the population eats
// (food upkeep), updates Civilization.Resources, and drives NET food → population
// growth/decline. Publishes ResourcesTickedEvent
// after all civs are processed so UI always reads fresh data.
public class ResourceSystem : MonoBehaviour
{
    [SerializeField] private GameSettings settings;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private WorldMap worldMap;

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
        foreach (var civ in civManager.ActiveCivs)
            ProcessCiv(civ);

        EventBus.Publish(new ResourcesTickedEvent());
    }

    // Lerp(a, b, t) blends from a (t = 0) to b (t = 1): unstaffed share → full yield
    private float StaffingMultiplier(Civilization civ, CitizenJob job) =>
        Mathf.Lerp(settings.UnstaffedYieldShare, 1f, civ.JobStaffing[(int)job]);

    private void ProcessCiv(Civilization civ)
    {
        float food = 0f, gold = 0f, production = 0f, science = 0f;

        foreach (var pos in civ.Territory)
        {
            var data = worldMap.GetTile(pos)?.Data;
            if (data == null) continue;
            food       += data.FoodYield;
            gold       += data.GoldYield;
            production += data.ProductionYield;
            science    += data.ScienceYield;
        }

        // Land only yields in full when people work it. Every tile gives UnstaffedYieldShare
        // of its yield regardless; the rest scales with how well the matching job is staffed
        // (Civilization.JobStaffing, 0–1, refreshed by CitySystem each sweep).
        food       *= StaffingMultiplier(civ, CitizenJob.Farmer);
        production *= StaffingMultiplier(civ, CitizenJob.Labourer);
        gold       *= StaffingMultiplier(civ, CitizenJob.Merchant);
        science    *= StaffingMultiplier(civ, CitizenJob.Scholar);

        // Apply disaster or god-power food modifier before anything downstream reads the yield.
        food *= civ.FoodModifier;

        // Every citizen eats each tick. Net food is what is left after feeding everyone —
        // negative when the land can no longer feed the population.
        float upkeep  = civ.Population * settings.FoodPerCitizen;
        float netFood = food - upkeep;

        // Military strength: land held plus the soldiers under arms — war checks always see fresh values
        civ.MilitaryStrength = civ.Territory.Count
                             + civ.JobCounts[(int)CitizenJob.Soldier] * settings.StrengthPerSoldier;

        // Cache per-tick income so UI and god powers can read without recalculating
        civ.FoodProduction   = food;
        civ.FoodUpkeep       = upkeep;
        civ.FoodIncome       = netFood; // net — can be negative
        civ.GoldIncome       = gold;
        civ.ProductionIncome = production;
        civ.ScienceIncome    = science;

        // Accumulate into resource bank; Science bucket consumed by EraSystem in Phase 5.
        // The food bank is clamped at zero so a starving civ never shows negative stores.
        // It does not buffer famine: starvation is driven by net income, not the bank.
        civ.Resources[ResourceType.Food]        = Mathf.Max(0f, civ.Resources[ResourceType.Food] + netFood);
        civ.Resources[ResourceType.Gold]       += gold;
        civ.Resources[ResourceType.Production] += production;
        civ.Resources[ResourceType.Science]    += science;

        // Accumulate surplus (net) food into the growth buffer; CitizenManager flushes it into
        // actual births via ResourcesTickedEvent so population changes go through the agent layer.
        if (netFood > 0f)
        {
            civ.GrowthBuffer += netFood * settings.PopulationGrowthRate;
            civ.FamineTicks   = 0;
        }
        else if (netFood < 0f)
        {
            // CitizenManager starts killing the unfed once FamineTolerance is exceeded —
            // a share of the shortfall each tick (StarvationDeathShare), at least one citizen.
            civ.FamineTicks++;
        }
        else
        {
            // Exactly break-even: everyone is fed, but there is no surplus to grow on
            civ.FamineTicks = 0;
        }

        // Corruption grows when territory outpaces gold income (administrative overreach).
        // Negative pressure decays corruption so a recovering economy can stabilise.
        float corruptionPressure = civ.Territory.Count - gold;
        civ.Corruption = Mathf.Clamp(
            civ.Corruption + settings.CorruptionGrowthRate * corruptionPressure, 0f, 100f);

        // Track consecutive ticks above threshold; CollapseSystem reads this for fragmentation.
        if (civ.Corruption >= settings.CorruptionThreshold)
            civ.CorruptionTicks++;
        else
            civ.CorruptionTicks = 0;
    }
}

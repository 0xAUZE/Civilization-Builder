using UnityEngine;

// Per-tick resource accumulation for all civs.
// Reads TerrainData yields from every owned tile, updates Civilization.Resources,
// and drives food → population growth/decline. Publishes ResourcesTickedEvent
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

        // Military strength: land held plus the soldiers under arms — war checks always see fresh values
        civ.MilitaryStrength = civ.Territory.Count
                             + civ.JobCounts[(int)CitizenJob.Soldier] * settings.StrengthPerSoldier;

        // Cache per-tick income so UI and god powers can read without recalculating
        civ.FoodIncome       = food;
        civ.GoldIncome       = gold;
        civ.ProductionIncome = production;
        civ.ScienceIncome    = science;

        // Accumulate into resource bank; Science bucket consumed by EraSystem in Phase 5
        civ.Resources[ResourceType.Food]       += food;
        civ.Resources[ResourceType.Gold]       += gold;
        civ.Resources[ResourceType.Production] += production;
        civ.Resources[ResourceType.Science]    += science;

        // Accumulate food into the growth buffer; CitizenManager flushes it into actual births
        // via ResourcesTickedEvent so population changes go through the agent layer.
        if (food > 0f)
        {
            civ.GrowthBuffer += food * settings.PopulationGrowthRate;
            civ.FamineTicks   = 0;
        }
        else
        {
            // CitizenManager kills one citizen per tick once FamineTolerance is exceeded.
            civ.FamineTicks++;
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

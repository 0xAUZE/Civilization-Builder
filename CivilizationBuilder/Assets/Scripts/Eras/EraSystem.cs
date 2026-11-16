using UnityEngine;

// Checks each civ's accumulated science every tick and advances its era when the
// threshold is met. Sets the starting era on all civs during Initialize().
public class EraSystem : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;

    [Tooltip("All eras in advancement order — Stone Age first, most advanced last")]
    [SerializeField] private EraDefinition[] eras;

    public void Initialize()
    {
        if (eras == null || eras.Length == 0)
        {
            Debug.LogError("[EraSystem] No EraDefinition assets assigned in Inspector.");
            return;
        }

        // Assign starting era before the first tick so UI and systems always see a valid era
        foreach (var civ in civManager.AllCivs)
            civ.CurrentEra = eras[0];

        EventBus.Subscribe<TickEvent>(OnTick);
        EventBus.Subscribe<NewCivSpawnedEvent>(OnNewCivSpawned);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Unsubscribe<NewCivSpawnedEvent>(OnNewCivSpawned);
    }

    // Rebellion civs start at Stone Age regardless of when they spawn.
    private void OnNewCivSpawned(NewCivSpawnedEvent e)
    {
        var civ = civManager.GetCiv(e.CivId);
        if (civ != null) civ.CurrentEra = eras[0];
    }

    private void OnTick(TickEvent e)
    {
        foreach (var civ in civManager.ActiveCivs)
            CheckAdvancement(civ);
    }

    private void CheckAdvancement(Civilization civ)
    {
        if (civ.CurrentEra == null) return;

        int idx = System.Array.IndexOf(eras, civ.CurrentEra);
        if (idx < 0 || idx >= eras.Length - 1) return; // unknown era or already at max

        var nextEra = eras[idx + 1];
        if (civ.Resources[ResourceType.Science] >= nextEra.ScienceCost)
        {
            civ.CurrentEra = nextEra;
            civ.Resources[ResourceType.Science] -= nextEra.ScienceCost; // consume the science cost
            EventBus.Publish(new EraAdvancedEvent(civ.Id, nextEra.EraName));
        }
    }
}

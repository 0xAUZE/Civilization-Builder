using UnityEngine;

// Central singleton that owns references to all game systems and controls
// initialization order: Generate world → Spawn civs → Start ticks.
public class GameManager : MonoBehaviour
{
    public static GameManager Instance { get; private set; }

    [Header("Systems")]
    [SerializeField] private TickSystem tickSystem;
    [SerializeField] private WorldGenerator worldGenerator;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private ResourceSystem resourceSystem;
    [SerializeField] private EraSystem eraSystem;
    [SerializeField] private CollapseSystem  collapseSystem;
    [SerializeField] private DisasterSystem  disasterSystem;
    [SerializeField] private GodPowerSystem  godPowerSystem;
    [SerializeField] private CitizenManager  citizenManager;
    [SerializeField] private PathSystem      pathSystem;
    [SerializeField] private WarSystem       warSystem;
    [SerializeField] private BoatSystem      boatSystem;

    private void Awake()
    {
        // Destroy any duplicate that Unity might create on scene reload
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
    }

    private void Start()
    {
        // Order matters: world must exist before civs can claim territory,
        // and civs must exist before ticks fire so AI has something to run.
        worldGenerator.Generate();

        // Straight after the world exists (route maps read its terrain) and before every system
        // that subscribes to TickEvent in Initialize. EventBus runs handlers in subscription
        // order, so PathSystem resets its per-tick build budget before any of them asks for a
        // path that tick. (CitySystem subscribes in Awake, so its tick handler still runs first.)
        // `!= null` here uses Unity's overloaded check, which also catches a destroyed component.
        if (pathSystem != null)
            pathSystem.Initialize();
        else
            Debug.LogError("GameManager: the PathSystem slot is unassigned. Add a PathSystem component to WorldSystem and assign it here; citizens cannot find routes without it.");

        civManager.Initialize();
        citizenManager.Initialize(); // must run after civManager so civs exist to seed

        // After CitizenManager, so each tick its handler (movement + the sweep's census) runs
        // before WarSystem reviews army orders with that tick's figures
        if (warSystem != null)
            warSystem.Initialize();
        else
            Debug.LogError("GameManager: the WarSystem slot is unassigned. Add a WarSystem component to WorldSystem and assign it here; kingdoms cannot go to war without it.");

        // Right after WarSystem, so each tick boats move after the battle pass: a boat whose
        // soldiers are fighting holds position, and that tick's deaths are already known
        if (boatSystem != null)
            boatSystem.Initialize();
        else
            Debug.LogError("GameManager: the BoatSystem slot is unassigned. Add a BoatSystem component to WorldSystem and assign it here; kingdoms cannot build harbours or boats without it.");

        resourceSystem.Initialize();
        eraSystem.Initialize();
        collapseSystem.Initialize();
        disasterSystem.Initialize();
        godPowerSystem.Initialize();
        tickSystem.Initialize();
    }

    private void OnDestroy()
    {
        // Clear all event subscriptions so nothing lingers between play sessions
        if (Instance == this)
            EventBus.Clear();
    }

    public TickSystem TickSystem => tickSystem;
    public PathSystem PathSystem => pathSystem;
    public WarSystem  WarSystem  => warSystem;
    public BoatSystem BoatSystem => boatSystem;
    public CollapseSystem CollapseSystem => collapseSystem;
}

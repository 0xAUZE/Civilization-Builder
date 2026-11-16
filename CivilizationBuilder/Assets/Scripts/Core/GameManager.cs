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
        civManager.Initialize();
        citizenManager.Initialize(); // must run after civManager so civs exist to seed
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
}

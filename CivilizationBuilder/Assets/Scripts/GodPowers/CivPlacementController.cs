using UnityEngine;
using UnityEngine.InputSystem;

// Handles citizen placement clicks when placement mode is active.
// Each click places one citizen on a land tile. Clicks on owned tiles add to that
// kingdom directly; clicks on unclaimed tiles within GameSettings.PlacementRadius of an existing
// kingdom add to it; clicks farther away spawn a brand-new kingdom.
public class CivPlacementController : MonoBehaviour
{
    [SerializeField] private WorldMap            worldMap;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private CitizenManager      citizenManager;
    [SerializeField] private GameSettings        settings; // read-only source of PlacementRadius

    private bool _placementMode;

    private void Awake()
    {
        EventBus.Subscribe<PlacementModeChangedEvent>(OnPlacementModeChanged);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<PlacementModeChangedEvent>(OnPlacementModeChanged);
    }

    private void OnPlacementModeChanged(PlacementModeChangedEvent e) => _placementMode = e.Active;

    private void Update()
    {
        if (!_placementMode) return;
        if (!Mouse.current.leftButton.wasPressedThisFrame) return;

        var screenPos = Mouse.current.position.ReadValue();
        var world     = Camera.main.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, 0f));
        var tilePos   = new Vector2Int(Mathf.FloorToInt(world.x), Mathf.FloorToInt(world.y));

        var tile = worldMap.GetTile(tilePos);
        if (tile == null || tile.Data == null || !tile.Data.IsLand) return;

        // Tile already owned — add citizen to that kingdom, no proximity check needed
        if (tile.OwnerCivId >= 0)
        {
            var owner = civManager.GetCiv(tile.OwnerCivId);
            if (owner != null && !owner.IsCollapsed)
                citizenManager.AddCitizen(owner, tilePos);
            return;
        }

        // Unclaimed tile — find the nearest non-collapsed kingdom within PlacementRadius
        var nearest = FindNearestKingdom(tilePos);
        if (nearest != null)
        {
            citizenManager.AddCitizen(nearest, tilePos);
            return;
        }

        // Nothing in range — spawn a new kingdom here, then seat the first citizen
        var newCiv = civManager.SpawnNewCiv(tilePos);
        if (newCiv != null)
        {
            citizenManager.AddCitizen(newCiv, tilePos);
            // The founding citizen becomes the leader. Without this a placed kingdom had
            // no leader at all (only rebel civs were crowned), so Smite's leader kill and
            // Plague silently did nothing to it. Must come after AddCitizen: PromoteLeader
            // draws the leader from the civ's living citizens.
            citizenManager.PromoteLeader(newCiv);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private Civilization FindNearestKingdom(Vector2Int tilePos)
    {
        Civilization nearest  = null;
        float        bestDist = settings.PlacementRadius; // anything farther is out of range

        var tileF = new Vector2(tilePos.x, tilePos.y);
        foreach (var civ in civManager.ActiveCivs)
        {
            float d = Vector2.Distance(tileF, new Vector2(civ.Capital.x, civ.Capital.y));
            if (d <= bestDist)
            {
                nearest  = civ;
                bestDist = d;
            }
        }
        return nearest;
    }
}

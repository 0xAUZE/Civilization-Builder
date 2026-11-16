using UnityEngine;
using UnityEngine.InputSystem;

// Translates left-clicks on the world map into CivSelectedEvents.
// Yields to CivPlacementController when placement mode is active.
// pixelsPerUnit = 1 in WorldRenderer, so floor(worldPos.xy) == tile coordinates directly.
public class MapInputHandler : MonoBehaviour
{
    [SerializeField] private WorldMap worldMap;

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
        if (_placementMode) return; // CivPlacementController owns clicks in this mode
        if (!Mouse.current.leftButton.wasPressedThisFrame) return;

        var screenPos = Mouse.current.position.ReadValue();
        var world     = Camera.main.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, 0f));
        var tilePos   = new Vector2Int(Mathf.FloorToInt(world.x), Mathf.FloorToInt(world.y));

        int civId = worldMap.GetTile(tilePos)?.OwnerCivId ?? -1;
        if (civId >= 0)
            EventBus.Publish(new CivSelectedEvent(civId));
    }
}

using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Tilemaps;

// Handles camera pan (middle mouse drag), zoom (scroll wheel), and tile hover
// highlight. Runs in Update() — this is UI/input work, not tick-driven simulation.
public class WorldMapController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private WorldMap worldMap;
    [SerializeField] private Tilemap  hoverOverlayTilemap; // child of Grid, sort order 2

    [Header("Zoom")]
    [SerializeField] private float zoomSpeed = 3f;
    [SerializeField] private float minZoom   = 3f;
    [SerializeField] private float maxZoom   = 20f;

    private Camera     _cam;
    private Tile       _hoverTile;

    // Pan state
    private bool    _isPanning;
    private Vector2 _panOriginScreen;
    private Vector3 _panOriginCamPos;

    // Hover state — track last position so we only update the tilemap on change
    private Vector2Int _lastHoveredTile = new(-99999, -99999);

    private void Awake()
    {
        _cam = Camera.main;
        BuildHoverTile();
    }

    private void Update()
    {
        HandleZoom();
        HandlePan();
        HandleHover();
    }

    // ── Zoom ──────────────────────────────────────────────────────────────────

    private void HandleZoom()
    {
        float scroll = Mouse.current.scroll.ReadValue().y;
        if (Mathf.Abs(scroll) < 1f) return;

        // Normalize: one mouse-wheel notch = 120 units on Windows
        float delta = (scroll / 120f) * zoomSpeed;
        _cam.orthographicSize = Mathf.Clamp(_cam.orthographicSize - delta, minZoom, maxZoom);
        ClampCameraPosition();
    }

    // ── Pan ───────────────────────────────────────────────────────────────────

    private void HandlePan()
    {
        if (Mouse.current.middleButton.wasPressedThisFrame)
        {
            _isPanning        = true;
            _panOriginScreen  = Mouse.current.position.ReadValue();
            _panOriginCamPos  = _cam.transform.position;
        }
        else if (Mouse.current.middleButton.wasReleasedThisFrame)
        {
            _isPanning = false;
        }

        if (!_isPanning) return;

        Vector2 screenDelta = Mouse.current.position.ReadValue() - _panOriginScreen;

        // One screen pixel = (orthographicSize * 2) / Screen.height world units
        float unitsPerPixel = (_cam.orthographicSize * 2f) / Screen.height;
        Vector3 worldDelta  = new Vector3(-screenDelta.x, -screenDelta.y, 0f) * unitsPerPixel;

        _cam.transform.position = _panOriginCamPos + worldDelta;
        ClampCameraPosition();
    }

    // ── Hover highlight ───────────────────────────────────────────────────────

    private void HandleHover()
    {
        if (hoverOverlayTilemap == null || _hoverTile == null) return;

        Vector2 screenPos = Mouse.current.position.ReadValue();
        Vector3 world     = _cam.ScreenToWorldPoint(new Vector3(screenPos.x, screenPos.y, 0f));
        var tilePos       = new Vector2Int(Mathf.FloorToInt(world.x), Mathf.FloorToInt(world.y));

        if (tilePos == _lastHoveredTile) return;

        // Clear old highlight
        hoverOverlayTilemap.SetTile(new Vector3Int(_lastHoveredTile.x, _lastHoveredTile.y, 0), null);

        // Highlight only land tiles
        var tile = worldMap?.GetTile(tilePos);
        if (tile?.Data != null && tile.Data.IsLand)
            hoverOverlayTilemap.SetTile(new Vector3Int(tilePos.x, tilePos.y, 0), _hoverTile);

        _lastHoveredTile = tilePos;
    }

    // ── Camera bounds ─────────────────────────────────────────────────────────

    private void ClampCameraPosition()
    {
        if (worldMap == null) return;

        float halfH   = _cam.orthographicSize;
        float halfW   = halfH * _cam.aspect;

        float clampX  = Mathf.Clamp(_cam.transform.position.x, halfW,  worldMap.Width  - halfW);
        float clampY  = Mathf.Clamp(_cam.transform.position.y, halfH,  worldMap.Height - halfH);
        _cam.transform.position = new Vector3(clampX, clampY, _cam.transform.position.z);
    }

    // ── Setup ─────────────────────────────────────────────────────────────────

    private void BuildHoverTile()
    {
        // Generate a semi-transparent yellow tile at runtime — no asset needed
        var tex = new Texture2D(1, 1) { filterMode = FilterMode.Point };
        tex.SetPixel(0, 0, Color.white);
        tex.Apply();

        // pixelsPerUnit = 1 matches WorldRenderer's sprite convention (1 pixel = 1 tile)
        var sprite = Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0.5f, 0.5f), 1f);

        _hoverTile        = ScriptableObject.CreateInstance<Tile>();
        _hoverTile.sprite = sprite;
        _hoverTile.color  = new Color(1f, 0.95f, 0.35f, 0.45f); // soft yellow, 45% opacity
        _hoverTile.flags  = TileFlags.LockColor;
    }
}

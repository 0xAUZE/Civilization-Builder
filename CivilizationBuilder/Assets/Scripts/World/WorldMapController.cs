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
    [SerializeField] private float zoomStep  = 0.15f; // fraction of current zoom per wheel notch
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
        if (Mathf.Approximately(scroll, 0f)) return;

        // Use only the scroll DIRECTION, not its magnitude. The raw value is 120 per notch
        // on some Input System versions/platforms and 1 per notch on others, so dividing
        // by 120 made zoom ~120x too slow here. Multiplying the size (instead of adding a
        // fixed amount) makes each notch feel the same whether zoomed in or out.
        float factor = 1f - Mathf.Sign(scroll) * zoomStep;
        _cam.orthographicSize = Mathf.Clamp(_cam.orthographicSize * factor, minZoom, GetMaxZoom());
        ClampCameraPosition();
    }

    // Largest allowed orthographic size: at least maxZoom, but always enough to fit the
    // whole map on screen so zooming out never stops short of the full-world view.
    private float GetMaxZoom()
    {
        if (worldMap == null || worldMap.Width == 0) return maxZoom;

        // orthographicSize is HALF the visible height in world units; visible width is
        // height * aspect, so fitting the map's width needs Width / (2 * aspect).
        float fitWholeMap = Mathf.Max(worldMap.Height / 2f, worldMap.Width / (2f * _cam.aspect));
        return Mathf.Max(maxZoom, fitWholeMap);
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

        // If the view is wider/taller than the map, the clamp range inverts (min > max) and
        // Mathf.Clamp flips between the two bounds on every call — that was the screen
        // shake when zoomed out. In that case just center the camera on that axis.
        float clampX  = halfW * 2f >= worldMap.Width
            ? worldMap.Width / 2f
            : Mathf.Clamp(_cam.transform.position.x, halfW, worldMap.Width - halfW);
        float clampY  = halfH * 2f >= worldMap.Height
            ? worldMap.Height / 2f
            : Mathf.Clamp(_cam.transform.position.y, halfH, worldMap.Height - halfH);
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

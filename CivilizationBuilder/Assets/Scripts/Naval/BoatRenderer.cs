using System.Collections.Generic;
using UnityEngine;

// Draws every boat on the map as a small hull sprite, tinted in its kingdom's colour.
// Presentation only: it reads BoatSystem.Boats and never changes them.
//
// Modelled on CityRenderer: one SpriteRenderer GameObject per boat, synced by polling in
// LateUpdate. A boat's view is created the first frame it is seen and destroyed once the
// boat is removed (sunk or scrapped). Boats move between ticks, so the position is
// blended PrevPos -> Pos by how far the current tick has progressed, like citizens.
public class BoatRenderer : MonoBehaviour
{
    [SerializeField] private BoatSystem boatSystem;

    [Tooltip("Colours each boat in its kingdom's colour. Found automatically if left empty.")]
    [SerializeField] private CivilizationManager civManager;

    [Tooltip("Draw order among the map layers: terrain 0, territory 1, hover 2, citizens 3")]
    [SerializeField] private int sortingOrder = 4;

    private const int   TexWidth        = 12;
    private const int   TexHeight       = 6;
    private const float BoatWidth       = 0.8f;  // tiles
    private const float SoldierDarken   = 0.6f;  // RGB multiplier when soldiers are aboard
    private const float BuildingAlpha   = 0.35f; // a boat still under construction is a ghost
    private const float FlipThreshold   = 0.001f; // ignore tiny drift when deciding which way it faces

    // Boat.Id -> its SpriteRenderer. Ids are never reused, so a stale entry can't be confused with a new boat.
    private readonly Dictionary<int, SpriteRenderer> _views = new();
    private Sprite _boatSprite;

    private void Awake()
    {
        _boatSprite = BuildBoatSprite();

        // Fallbacks so the scene works without wiring; run once, never per frame
        if (boatSystem == null) boatSystem = FindAnyObjectByType<BoatSystem>();
        if (civManager == null) civManager = FindAnyObjectByType<CivilizationManager>();
    }

    private void OnDestroy()
    {
        // Runtime-created sprites/textures are not garbage collected, so destroy them explicitly
        if (_boatSprite != null)
        {
            Destroy(_boatSprite.texture);
            Destroy(_boatSprite);
        }
    }

    private void LateUpdate()
    {
        if (boatSystem == null) return;

        var boats = boatSystem.Boats;
        float t = GameManager.Instance.TickSystem.TickProgress; // 0 -> 1 through the tick

        // Plain for loop over the list (not foreach) so nothing allocates
        for (int i = 0; i < boats.Count; i++)
        {
            var  boat    = boats[i];
            bool hasView = _views.TryGetValue(boat.Id, out var sr);

            if (boat.IsRemoved)
            {
                if (hasView)
                {
                    Destroy(sr.gameObject);
                    _views.Remove(boat.Id);
                }
                continue; // removed boats stay in the list forever, so this runs every frame: keep it cheap
            }

            if (!hasView)
            {
                sr = CreateView(boat);
                _views[boat.Id] = sr;
            }

            // Blend between last tick's position and this tick's (Pos is already in world units)
            Vector2 p = Vector2.Lerp(boat.PrevPos, boat.Pos, t);
            sr.transform.position = new Vector3(p.x, p.y, 0f);

            // Face the direction of travel. When the boat is not moving we leave flipX alone,
            // so it keeps the last heading. The sprite's bow points right when flipX is false.
            float dx = boat.Pos.x - boat.PrevPos.x;
            if      (dx >  FlipThreshold) sr.flipX = false;
            else if (dx < -FlipThreshold) sr.flipX = true;

            // Civ colour, darker when carrying soldiers, see-through while still being built
            var civ = civManager != null ? civManager.GetCiv(boat.CivId) : null;
            Color color = civ != null ? civ.Color : Color.white;
            if (boat.SoldierCount > 0)
            {
                color = new Color(color.r * SoldierDarken, color.g * SoldierDarken, color.b * SoldierDarken, 1f);
            }
            color.a = boat.State == BoatState.Building ? BuildingAlpha : 1f;
            sr.color = color;
        }
    }

    private SpriteRenderer CreateView(Boat boat)
    {
        var go = new GameObject($"Boat_{boat.Id}");
        go.transform.SetParent(transform, false);

        var sr          = go.AddComponent<SpriteRenderer>();
        sr.sprite       = _boatSprite;
        sr.sortingOrder = sortingOrder;
        return sr;
    }

    // 12x6 boat silhouette: a trapezoid hull (rows 0-2) with a mast and a sail on top (rows 3-5).
    // Interior is white so SpriteRenderer.color tints it; the 1-texel outline is black.
    private static Sprite BuildBoatSprite()
    {
        var tex = new Texture2D(TexWidth, TexHeight, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, // crisp pixels, no blur when zoomed in
            wrapMode   = TextureWrapMode.Clamp,
        };

        // Step 1: decide which texels belong to the boat at all
        var filled = new bool[TexWidth * TexHeight];
        for (int y = 0; y < TexHeight; y++)
        for (int x = 0; x < TexWidth; x++)
        {
            bool inside;
            if      (y == 0) inside = x >= 2 && x <= 9;   // narrow keel
            else if (y == 1) inside = x >= 1 && x <= 10;
            else if (y == 2) inside = true;               // deck line, full width
            else if (y == 3) inside = x >= 5 && x <= 8;   // mast (x 5) plus the bottom of the sail
            else if (y == 4) inside = x >= 5 && x <= 7;
            else             inside = x == 5 || x == 6;   // top of the mast
            filled[y * TexWidth + x] = inside;
        }

        // Step 2: a filled texel with an empty (or off-texture) neighbour is outline -> black, else white
        var pixels = new Color32[TexWidth * TexHeight];
        for (int y = 0; y < TexHeight; y++)
        for (int x = 0; x < TexWidth; x++)
        {
            int idx = y * TexWidth + x; // pixels are stored row by row
            if (!filled[idx]) { pixels[idx] = new Color32(0, 0, 0, 0); continue; } // transparent

            bool edge = IsEmpty(filled, x - 1, y) || IsEmpty(filled, x + 1, y)
                     || IsEmpty(filled, x, y - 1) || IsEmpty(filled, x, y + 1);
            pixels[idx] = edge ? new Color32(0, 0, 0, 255) : new Color32(255, 255, 255, 255);
        }
        tex.SetPixels32(pixels);
        tex.Apply();

        // pixelsPerUnit = texture width / desired world width, so the boat is BoatWidth tiles wide
        return Sprite.Create(tex, new Rect(0, 0, TexWidth, TexHeight), new Vector2(0.5f, 0.5f), TexWidth / BoatWidth);
    }

    // True when (x, y) is outside the texture or not part of the boat
    private static bool IsEmpty(bool[] filled, int x, int y)
    {
        if (x < 0 || y < 0 || x >= TexWidth || y >= TexHeight) return true;
        return !filled[y * TexWidth + x];
    }
}

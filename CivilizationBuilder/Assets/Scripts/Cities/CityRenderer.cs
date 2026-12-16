using System.Collections.Generic;
using UnityEngine;

// Draws a marker on the map for every living city: gold for a capital, white for a
// prince's city. Presentation only — it reads CitySystem.Cities and never changes it.
//
// Unlike citizens (thousands → one shared mesh), there are only a handful of cities,
// so one small SpriteRenderer GameObject per city is the simplest thing that works.
// Markers are synced by polling in LateUpdate rather than by events: with so few cities
// the loop is trivial, and polling can never miss a founding, secession, or loss.
//
// War cues: a city whose UnderAttack flag is set pulses red, and a city with capture
// progress shows a thin bar underneath, filled in the besieging kingdom's colour. A bar is
// created the first time its city is besieged, then just hidden and shown after that.
public class CityRenderer : MonoBehaviour
{
    [SerializeField] private CitySystem citySystem;

    [Tooltip("Colours the siege bar in the attacker's colour. Found automatically if left empty.")]
    [SerializeField] private CivilizationManager civManager;

    [Tooltip("Draw order among the map layers: terrain 0, territory 1, hover 2, citizens 3")]
    [SerializeField] private int sortingOrder = 4; // above the citizen dots — underneath, crowds hid the marker completely

    private static readonly Color CapitalColor    = new(1f, 0.85f, 0.2f);    // gold
    private static readonly Color CityColor       = Color.white;
    private static readonly Color AttackColor     = new(0.9f, 0.1f, 0.1f);   // red the marker pulses toward
    private static readonly Color BarBackColor    = new(0f, 0f, 0f, 0.8f);   // dark track behind the fill
    private static readonly Color NoCapturerColor = new(0.6f, 0.6f, 0.6f);   // progress decaying with nobody filling it

    private const float MarkerSize    = 0.9f;  // tiles
    private const float BarWidth      = 1.0f;  // tiles
    private const float BarHeight     = 0.14f; // tiles
    private const float BarGap        = 0.06f; // space between marker bottom and bar top
    private const float PulseSpeed    = 6f;    // radians per second, so roughly one pulse a second
    private const float PulseStrength = 0.75f; // 0 = no tint, 1 = fully red at the peak

    // Everything drawn for one city. A class (not a struct) so the dictionary hands back a
    // reference and edits to its fields stick without writing it back.
    private sealed class CityView
    {
        public SpriteRenderer Marker;
        public GameObject     Bar;             // null until the city is first besieged
        public SpriteRenderer BarFillRenderer; // tinted with the capturing kingdom's colour
        public Transform      BarFill;         // X scale = capture progress
        public GameObject     Harbour;         // null until the city first has a harbour; NOT a child of the marker
    }

    // City.Id → what's drawn for it
    private readonly Dictionary<int, CityView> _views = new();
    private Sprite _markerSprite;
    private Sprite _barSprite;
    private Sprite _harbourSprite;

    private void Awake()
    {
        _markerSprite = BuildMarkerSprite();
        _barSprite    = BuildBarSprite();
        _harbourSprite = BuildHarbourSprite();

        // Fallback so the scene works without wiring; runs once, never per frame
        if (civManager == null) civManager = FindAnyObjectByType<CivilizationManager>();
    }

    private void OnDestroy()
    {
        // Runtime-created sprites/textures are not garbage collected — destroy them explicitly
        if (_markerSprite != null)
        {
            Destroy(_markerSprite.texture);
            Destroy(_markerSprite);
        }
        if (_barSprite != null)
        {
            Destroy(_barSprite.texture);
            Destroy(_barSprite);
        }
        if (_harbourSprite != null)
        {
            Destroy(_harbourSprite.texture);
            Destroy(_harbourSprite);
        }
    }

    private void LateUpdate()
    {
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var  city    = cities[i];
            bool hasView = _views.TryGetValue(city.Id, out var view);

            if (city.IsDestroyed)
            {
                if (hasView)
                {
                    // The siege bar is a child of the marker, so this destroys it too
                    Destroy(view.Marker.gameObject);
                    // The harbour marker sits on a different tile, so it is not a child and must go separately
                    if (view.Harbour != null) Destroy(view.Harbour);
                    _views.Remove(city.Id);
                }
                continue;
            }

            if (!hasView)
            {
                view = CreateView(city);
                _views[city.Id] = view;
            }

            // Re-applied every frame: a city turns gold the moment it secedes and becomes a capital
            Color color = city.IsCapital ? CapitalColor : CityColor;
            if (city.UnderAttack)
            {
                // Sin swings −1…1; remap to 0…1. Plain float math on the clock, so nothing allocates.
                // unscaledTime keeps the pulse going while the game is paused.
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * PulseSpeed);
                color = Color.Lerp(color, AttackColor, pulse * PulseStrength);
            }
            view.Marker.color = color;

            // Also re-applied every frame: a capital moves when its kingdom relocates
            view.Marker.transform.position = new Vector3(city.Tile.x + 0.5f, city.Tile.y + 0.5f, 0f);

            UpdateSiegeBar(view, city);
            UpdateHarbour(view, city);
        }
    }

    private void UpdateSiegeBar(CityView view, City city)
    {
        float progress = city.CaptureProgress; // 0–100, clamped by CitySystem

        if (progress <= 0f)
        {
            // Peacetime path for every city: one compare, and SetActive only when it actually changes
            if (view.Bar != null && view.Bar.activeSelf) view.Bar.SetActive(false);
            return;
        }

        if (view.Bar == null)          CreateBar(view); // first siege of this city: build once
        else if (!view.Bar.activeSelf) view.Bar.SetActive(true);

        // The fill sprite's pivot is its left edge, so scaling X grows it left to right
        view.BarFill.localScale = new Vector3(BarWidth * (progress / 100f), BarHeight, 1f);

        // GetCiv returns null for -1 (progress decaying with no capturer); the fill turns grey then
        var capturer = civManager != null ? civManager.GetCiv(city.CapturingCivId) : null;
        view.BarFillRenderer.color = capturer != null ? capturer.Color : NoCapturerColor;
    }

    private CityView CreateView(City city)
    {
        var go = new GameObject($"City_{city.Name}");
        go.transform.SetParent(transform, false);
        // +0.5 centers the marker on the tile (tile (x, y) spans x…x+1, y…y+1 in world space)
        go.transform.position = new Vector3(city.Tile.x + 0.5f, city.Tile.y + 0.5f, 0f);

        var sr          = go.AddComponent<SpriteRenderer>();
        sr.sprite       = _markerSprite;
        sr.sortingOrder = sortingOrder;
        return new CityView { Marker = sr }; // the bar is added later, only if the city is ever besieged
    }

    private void CreateBar(CityView view)
    {
        var bar = new GameObject("SiegeBar");
        bar.transform.SetParent(view.Marker.transform, false); // child of the marker: moves and dies with it
        // The bar's origin is its left edge (see BuildBarSprite), so shift left by half its width to centre it,
        // and down below the marker's bottom edge
        bar.transform.localPosition = new Vector3(-BarWidth * 0.5f, -(MarkerSize * 0.5f + BarGap + BarHeight * 0.5f), 0f);

        // Above citizens (3) and every city marker (4), so a crowd or a neighbouring marker never hides it
        var back = CreateBarPart(bar.transform, "Back", BarBackColor, sortingOrder + 1);
        back.transform.localScale = new Vector3(BarWidth, BarHeight, 1f);

        view.BarFillRenderer = CreateBarPart(bar.transform, "Fill", Color.white, sortingOrder + 2);
        view.BarFill         = view.BarFillRenderer.transform;
        view.Bar             = bar;
    }

    private SpriteRenderer CreateBarPart(Transform parent, string name, Color color, int order)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false); // false = keep local position (0,0,0) relative to the bar

        var sr          = go.AddComponent<SpriteRenderer>();
        sr.sprite       = _barSprite;
        sr.color        = color;
        sr.sortingOrder = order;
        return sr;
    }

    // Shows a small dark-blue marker on the harbour's coast tile; created the first time the city has a harbour
    private void UpdateHarbour(CityView view, City city)
    {
        if (!city.HasHarbour)
        {
            // Common path for every city without a harbour: one null check, SetActive only on change
            if (view.Harbour != null && view.Harbour.activeSelf) view.Harbour.SetActive(false);
            return;
        }

        if (view.Harbour == null)
        {
            var go = new GameObject($"Harbour_{city.Name}");
            go.transform.SetParent(transform, false); // parent is this renderer, NOT the city marker (different tile)

            var sr          = go.AddComponent<SpriteRenderer>();
            sr.sprite       = _harbourSprite;
            sr.sortingOrder = sortingOrder;
            view.Harbour    = go;
        }
        else if (!view.Harbour.activeSelf)
        {
            view.Harbour.SetActive(true);
        }

        // Re-applied every frame, like the city marker, in case the harbour is rebuilt elsewhere
        view.Harbour.transform.position = new Vector3(city.HarbourTile.x + 0.5f, city.HarbourTile.y + 0.5f, 0f);
    }

    // 6×6 dark-blue square with a 1-texel pale border so it reads against both land and sea.
    private static Sprite BuildHarbourSprite()
    {
        const int size = 6;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode   = TextureWrapMode.Clamp,
        };

        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool border = x == 0 || y == 0 || x == size - 1 || y == size - 1;
            pixels[y * size + x] = border ? new Color32(220, 235, 255, 255)
                                          : new Color32(15, 40, 120, 255);
        }
        tex.SetPixels32(pixels);
        tex.Apply();

        // 0.45 tiles wide
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size / 0.45f);
    }

    // 8×8 white square with a 1-texel black border; SpriteRenderer.color tints the white part.
    private static Sprite BuildMarkerSprite()
    {
        const int size = 8;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode   = TextureWrapMode.Clamp,
        };

        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool border = x == 0 || y == 0 || x == size - 1 || y == size - 1;
            pixels[y * size + x] = border ? new Color32(0, 0, 0, 255)
                                          : new Color32(255, 255, 255, 255);
        }
        tex.SetPixels32(pixels);
        tex.Apply();

        // pixelsPerUnit = texture size / desired world size, so the sprite is MarkerSize tiles wide
        return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), size / MarkerSize);
    }

    // A single white pixel, 1 world unit square, pivoted on its LEFT edge (pivot x = 0).
    // Each bar part sets its size via localScale, and the left pivot makes the fill grow left to right.
    private static Sprite BuildBarSprite()
    {
        var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point,
            wrapMode   = TextureWrapMode.Clamp,
        };
        tex.SetPixel(0, 0, Color.white);
        tex.Apply();

        // pixelsPerUnit = 1, so the 1-pixel sprite is exactly 1 world unit wide before scaling
        return Sprite.Create(tex, new Rect(0, 0, 1, 1), new Vector2(0f, 0.5f), 1f);
    }
}

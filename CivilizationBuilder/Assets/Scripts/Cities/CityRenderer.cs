using System.Collections.Generic;
using UnityEngine;

// Draws a marker on the map for every living city: gold for a capital, white for a
// prince's city. Presentation only — it reads CitySystem.Cities and never changes it.
//
// Unlike citizens (thousands → one shared mesh), there are only a handful of cities,
// so one small SpriteRenderer GameObject per city is the simplest thing that works.
// Markers are synced by polling in LateUpdate rather than by events: with so few cities
// the loop is trivial, and polling can never miss a founding, secession, or loss.
public class CityRenderer : MonoBehaviour
{
    [SerializeField] private CitySystem citySystem;

    [Tooltip("Draw order among the map layers: terrain 0, territory 1, hover 2, citizens 3")]
    [SerializeField] private int sortingOrder = 4; // above the citizen dots — underneath, crowds hid the marker completely

    private static readonly Color CapitalColor = new(1f, 0.85f, 0.2f); // gold
    private static readonly Color CityColor    = Color.white;

    private const float MarkerSize = 0.9f; // tiles

    // City.Id → its marker
    private readonly Dictionary<int, SpriteRenderer> _markers = new();
    private Sprite _markerSprite;

    private void Awake()
    {
        _markerSprite = BuildMarkerSprite();
    }

    private void OnDestroy()
    {
        // Runtime-created sprites/textures are not garbage collected — destroy them explicitly
        if (_markerSprite != null)
        {
            Destroy(_markerSprite.texture);
            Destroy(_markerSprite);
        }
    }

    private void LateUpdate()
    {
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var  city      = cities[i];
            bool hasMarker = _markers.TryGetValue(city.Id, out var marker);

            if (city.IsDestroyed)
            {
                if (hasMarker)
                {
                    Destroy(marker.gameObject);
                    _markers.Remove(city.Id);
                }
                continue;
            }

            if (!hasMarker)
            {
                marker = CreateMarker(city);
                _markers[city.Id] = marker;
            }

            // Re-applied every frame: a city turns gold the moment it secedes and becomes a capital
            marker.color = city.IsCapital ? CapitalColor : CityColor;
            // Also re-applied every frame: a capital moves when its kingdom relocates
            marker.transform.position = new Vector3(city.Tile.x + 0.5f, city.Tile.y + 0.5f, 0f);
        }
    }

    private SpriteRenderer CreateMarker(City city)
    {
        var go = new GameObject($"City_{city.Name}");
        go.transform.SetParent(transform, false);
        // +0.5 centers the marker on the tile (tile (x, y) spans x…x+1, y…y+1 in world space)
        go.transform.position = new Vector3(city.Tile.x + 0.5f, city.Tile.y + 0.5f, 0f);

        var sr          = go.AddComponent<SpriteRenderer>();
        sr.sprite       = _markerSprite;
        sr.sortingOrder = sortingOrder;
        return sr;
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
}

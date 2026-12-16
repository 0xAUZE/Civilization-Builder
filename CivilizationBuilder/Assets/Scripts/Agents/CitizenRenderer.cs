using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Draws every living citizen as a small dot on the map.
//
// All dots live in ONE mesh (one quad = 4 vertices per citizen) drawn by one MeshRenderer.
// A GameObject + SpriteRenderer per citizen would work for a few hundred, but at the
// 10,000-citizen cap the per-object overhead dominates; a single mesh is one draw call.
//
// This is presentation, not simulation, so it runs in LateUpdate (like WorldMapController's
// camera work). It never changes citizen data — it only reads CitizenManager.Slots and
// blends each citizen's Prev → Pos by how far the current tick has progressed.
//
// To swap the dot for real art later: replace BuildDotTexture() with a sprite texture.
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))] // Unity adds these automatically
public class CitizenRenderer : MonoBehaviour
{
    [SerializeField] private CitizenManager      citizenManager;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private GameSettings        settings;

    [Tooltip("Draw order among the map layers: terrain 0, territory 1, hover 2")]
    [SerializeField] private int sortingOrder = 3;

    private Mesh _mesh;

    // Preallocated to the citizen cap so LateUpdate never allocates (no GC spikes)
    private Vector3[] _vertices;
    private Color32[] _colors;
    private Vector2[] _uvs;       // identical for every quad — filled once
    private int[]     _triangles; // identical for every quad — filled once

    // Dot color per civ id (index = civ id), computed once per civ
    private readonly List<Color32> _civDotColors     = new(); // civilians: civ color brightened toward white
    private readonly List<Color32> _civSoldierColors = new(); // soldiers under any army order: deeper civ color

    // Soldiers marching out or returning home draw this much larger than everyone else
    private const float CampaignDotScale = 1.5f;

    private int _lastQuadCount = -1;

    private void Awake()
    {
        int max = settings.MaxCitizens;

        _vertices  = new Vector3[max * 4];
        _colors    = new Color32[max * 4];
        _uvs       = new Vector2[max * 4];
        _triangles = new int[max * 6];

        for (int i = 0; i < max; i++)
        {
            int v = i * 4;
            // Corner order: bottom-left, top-left, top-right, bottom-right
            _uvs[v]     = new Vector2(0f, 0f);
            _uvs[v + 1] = new Vector2(0f, 1f);
            _uvs[v + 2] = new Vector2(1f, 1f);
            _uvs[v + 3] = new Vector2(1f, 0f);

            // Two triangles per quad, wound clockwise so they face the camera
            int t = i * 6;
            _triangles[t]     = v;
            _triangles[t + 1] = v + 1;
            _triangles[t + 2] = v + 2;
            _triangles[t + 3] = v;
            _triangles[t + 4] = v + 2;
            _triangles[t + 5] = v + 3;
        }

        _mesh = new Mesh { name = "CitizenDots" };
        // A mesh defaults to 16-bit indices (max 65,535 vertices). 10k citizens = 40k
        // vertices, which fits — but switch to 32-bit if MaxCitizens is ever raised.
        if (max * 4 > 65535) _mesh.indexFormat = IndexFormat.UInt32;
        _mesh.MarkDynamic(); // hint: this mesh is rewritten every frame

        GetComponent<MeshFilter>().sharedMesh = _mesh;

        var meshRenderer = GetComponent<MeshRenderer>();
        meshRenderer.sharedMaterial = BuildMaterial();
        meshRenderer.sortingOrder   = sortingOrder;
    }

    private void OnDestroy()
    {
        // Meshes/materials/textures created from code are not garbage collected —
        // they must be destroyed explicitly or they leak between play sessions.
        var meshRenderer = GetComponent<MeshRenderer>();
        if (meshRenderer != null && meshRenderer.sharedMaterial != null)
        {
            Destroy(meshRenderer.sharedMaterial.mainTexture);
            Destroy(meshRenderer.sharedMaterial);
        }
        Destroy(_mesh);
    }

    private void LateUpdate()
    {
        ReadOnlySpan<Citizen> slots = citizenManager.Slots;

        float t    = GameManager.Instance.TickSystem.TickProgress; // 0 → 1 through the tick
        float half         = settings.CitizenDotSize * 0.5f;
        float halfCampaign = half * CampaignDotScale; // computed once per frame, not per citizen

        int quads = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            // `ref readonly` reads the struct in place instead of copying all its fields
            ref readonly Citizen c = ref slots[i];
            if (!c.Alive) continue;
            if (c.State == (byte)AgentState.Aboard) continue; // inside a boat: the boat sprite represents them

            float x = Mathf.Lerp(c.PrevX, c.PosX, t);
            float y = Mathf.Lerp(c.PrevY, c.PosY, t);

            // Order is stored as a byte; casting back to the enum is free (same bits)
            var  order      = (ArmyOrder)c.Order;
            bool onCampaign = order == ArmyOrder.March || order == ArmyOrder.Return;
            float h = onCampaign ? halfCampaign : half; // marching/returning armies draw larger

            int v = quads * 4;
            _vertices[v]     = new Vector3(x - h, y - h, 0f);
            _vertices[v + 1] = new Vector3(x - h, y + h, 0f);
            _vertices[v + 2] = new Vector3(x + h, y + h, 0f);
            _vertices[v + 3] = new Vector3(x + h, y - h, 0f);

            // Anyone under an army order (March, Return or Defend) gets the deeper soldier tint
            Color32 color = order != ArmyOrder.None ? GetSoldierColor(c.CivId) : GetDotColor(c.CivId);
            _colors[v]     = color;
            _colors[v + 1] = color;
            _colors[v + 2] = color;
            _colors[v + 3] = color;

            quads++;
        }

        // Nothing to draw and nothing was drawn last frame — skip the upload
        if (quads == 0 && _lastQuadCount == 0) return;
        _lastQuadCount = quads;

        // Clear first: the vertex count changes as citizens are born and die, and Unity
        // rejects triangles that point at vertices which no longer exist.
        _mesh.Clear();
        _mesh.SetVertices(_vertices, 0, quads * 4);
        _mesh.SetUVs(0, _uvs, 0, quads * 4);
        _mesh.SetColors(_colors, 0, quads * 4);
        _mesh.SetTriangles(_triangles, 0, quads * 6, 0, false); // false = skip bounds recalculation

        // Fixed bounds covering the whole map so the mesh is never culled incorrectly
        _mesh.bounds = new Bounds(
            new Vector3(settings.MapWidth * 0.5f, settings.MapHeight * 0.5f, 0f),
            new Vector3(settings.MapWidth + 2f,   settings.MapHeight + 2f,   1f));
    }

    // Brightened civ color so the dot stands out against the civ's own territory tint
    private Color32 GetDotColor(int civId)
    {
        if (civId < 0) return new Color32(255, 255, 255, 255);
        EnsureCivColors(civId);
        return _civDotColors[civId];
    }

    // Full-strength civ color, slightly darkened. Next to the pale civilian dots it reads as
    // "soldier", but it's still clearly the kingdom's own colour, even deep in enemy territory.
    private Color32 GetSoldierColor(int civId)
    {
        if (civId < 0) return new Color32(255, 255, 255, 255);
        EnsureCivColors(civId);
        return _civSoldierColors[civId];
    }

    // Grow both caches up to this civ id (civ ids are sequential list indices). Both lists
    // always grow together, so they're always the same length.
    private void EnsureCivColors(int civId)
    {
        while (_civDotColors.Count <= civId)
        {
            var civ = civManager.GetCiv(_civDotColors.Count);
            Color baseColor = civ != null ? civ.Color : Color.white;
            _civDotColors.Add(Color.Lerp(baseColor, Color.white, 0.45f));    // Color → Color32 converts implicitly
            _civSoldierColors.Add(Color.Lerp(baseColor, Color.black, 0.2f));
        }
    }

    private static Material BuildMaterial()
    {
        // Sprites/Default: unlit, alpha-blended, multiplies the texture by the vertex color
        var shader = Shader.Find("Sprites/Default");
        if (shader == null)
            Debug.LogError("CitizenRenderer: shader 'Sprites/Default' not found — citizens will not render.");

        return new Material(shader) { mainTexture = BuildDotTexture() };
    }

    // 8×8 texture: white interior, 1-texel black border. The vertex color multiplies the
    // texture, so the interior takes the civ color while the border stays black
    // (black × anything = black) — a thin dark outline for free, with no extra geometry.
    // (A 3×3 texture was tried first: its border covered 8/9 of the dot, so crowds of
    // citizens merged into a black blob.)
    private static Texture2D BuildDotTexture()
    {
        const int size = 8;
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Point, // crisp pixels, no blur when zoomed in
            wrapMode   = TextureWrapMode.Clamp,
        };

        var pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool border = x == 0 || y == 0 || x == size - 1 || y == size - 1;
            // Texture pixels are stored row by row, so (x, y) lives at index y * width + x
            pixels[y * size + x] = border ? new Color32(0, 0, 0, 255)
                                          : new Color32(255, 255, 255, 255);
        }
        tex.SetPixels32(pixels);
        tex.Apply();
        return tex;
    }
}

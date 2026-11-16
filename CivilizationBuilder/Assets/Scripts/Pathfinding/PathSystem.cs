using System.Collections.Generic;
using UnityEngine;

// What GetStep tells a walker to do this tick.
public enum PathStep
{
    Step,        // move onto `next`
    Arrived,     // already standing on the destination
    Unreachable, // no walkable route exists (other landmass, water, mountain, off-map)
    Pending      // the route map isn't built yet and this tick's budget is spent; ask again next tick
}

// Shared pathfinding for every walker in the world.
//
// Instead of one A* search per walker, we build one "route map" (a flow field) per DESTINATION
// tile: for every tile on the destination's landmass it stores which way to step to get closer
// by the cheapest route. Thousands of walkers heading to the same few places then cost one
// array read each per step.
//
// A route map stays valid forever because terrain never changes after world generation
// (floods only change ownership) and walkers may cross any passable land whoever owns it.
// If terrain ever does change, call Initialize() again: it rebuilds the grids and drops
// every cached route map.
//
// Movement rules (shared by the landmass labels and the route-map build through CanStep,
// so "same landmass" means exactly "reachable"):
//   • 8 directions.
//   • A diagonal step is allowed only if both tiles it passes between are walkable,
//     so walkers never cut a corner past water or a mountain.
//   • Stepping onto a tile costs its MoveCost: ×10 for an orthogonal step, ×14 for a diagonal
//     one (14/10 ≈ √2, so a diagonal costs its true extra distance).
public class PathSystem : MonoBehaviour
{
    [SerializeField] private GameSettings settings;
    [SerializeField] private WorldMap     worldMap;

    // The 8 directions, ordered so that the opposite of direction d is always 7 - d
    // ((-1,1) ↔ (1,-1), (0,1) ↔ (0,-1), …). Route maps store these indices, not vectors.
    private static readonly Vector2Int[] Offsets =
    {
        new(-1,  1), new(0,  1), new(1,  1),
        new(-1,  0),             new(1,  0),
        new(-1, -1), new(0, -1), new(1, -1)
    };

    private const byte NoStep = 255;          // route-map entry: destination itself, unwalkable, or other landmass
    private const int  OrthogonalFactor = 10; // step cost = tile cost × this…
    private const int  DiagonalFactor   = 14; // …or × this for a diagonal step
    private const int  MaxTileCost      = 10000; // MoveCost 1000; keeps the worst path total far below int.MaxValue

    // One cached route map. A class (not a struct) so the cache array and the built list can
    // share the same object, and evicted ones go back to the pool with their byte[] attached.
    private sealed class RouteMap
    {
        public int    DestIndex;
        public byte[] Dirs;          // per tile: Offsets index to step in, or NoStep
        public int    LastUsedTick;  // for least-recently-used eviction
        public int    ListIndex;     // position in _built, so eviction can swap-remove in O(1)
    }

    // ── World grids (rebuilt by Initialize) ───────────────────────────────────
    private int     _width;
    private int     _height;
    private bool[]  _walkable;  // land && passable
    private int[]   _tileCost;  // round(MoveCost × 10), min 1; only meaningful on walkable tiles
    private float[] _moveCost;  // raw MoveCost for GetMoveCost (walker step timing)
    private int[]   _landmass;  // label per walkable tile; -1 otherwise
    private bool    _initialized;

    // ── Route-map cache ───────────────────────────────────────────────────────
    private RouteMap[]           _mapByDest;              // indexed by destination tile; null = not built
    private readonly List<RouteMap>  _built = new();      // every live map, for eviction scans
    private readonly Stack<RouteMap> _pool  = new();      // evicted maps, reused so builds don't allocate

    // ── Scratch reused by every build (allocated once in Initialize) ───────────
    private int[] _bestCost;  // Dijkstra: cheapest known cost from each tile to the destination
    private int[] _heapCost;  // binary min-heap, parallel arrays: key…
    private int[] _heapTile;  // …and tile index
    private int   _heapCount;
    private int[] _bfsQueue;  // landmass flood fill

    // ── Per-tick budget ───────────────────────────────────────────────────────
    private int _currentTick;
    private int _builtThisTick;

    // ── Diagnostics ───────────────────────────────────────────────────────────
    public int CachedFieldCount   => _built.Count;
    public int FieldsBuiltTotal   { get; private set; } // reset by Initialize
    public int FieldsEvictedTotal { get; private set; } // reset by Initialize
    public int PendingThisTick    { get; private set; } // requests refused for budget this tick

    // ── Setup ─────────────────────────────────────────────────────────────────

    // Call once after WorldGenerator.Generate(); call again to rebuild after any terrain change.
    // GameManager must call this before the systems that call GetStep initialize, so this
    // TickEvent handler runs before theirs (EventBus invokes handlers in subscription order).
    public void Initialize()
    {
        _initialized = false;
        if (settings == null || worldMap == null || worldMap.Width <= 0 || worldMap.Height <= 0)
        {
            Debug.LogError("PathSystem: settings or worldMap is unassigned, or the world hasn't been generated yet.");
            return;
        }

        int width  = worldMap.Width;
        int height = worldMap.Height;
        int count  = width * height;
        bool sameSize = _walkable != null && width == _width && height == _height;

        if (sameSize)
        {
            // Old route maps describe old terrain; their arrays are still the right size, so recycle them
            for (int i = 0; i < _built.Count; i++)
            {
                _mapByDest[_built[i].DestIndex] = null;
                _pool.Push(_built[i]);
            }
        }
        else
        {
            _walkable  = new bool[count];
            _tileCost  = new int[count];
            _moveCost  = new float[count];
            _landmass  = new int[count];
            _mapByDest = new RouteMap[count];
            _bestCost  = new int[count];
            _bfsQueue  = new int[count];

            // Lazy deletion means a tile can sit in the heap more than once. It is pushed only
            // when a settled neighbour improves it, each tile settles once and has at most 8
            // neighbours, so a build makes at most 1 + 8 × count pushes, and the heap can
            // never hold more than that.
            _heapCost = new int[1 + 8 * count];
            _heapTile = new int[1 + 8 * count];
            _pool.Clear(); // pooled byte[]s are the wrong size now
        }
        _built.Clear();

        _width  = width;
        _height = height;

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i    = x + y * width;
            var data = worldMap.GetTile(new Vector2Int(x, y)).Data; // GetTile never returns null in bounds
            _walkable[i] = data != null && data.IsLand && data.IsPassable;
            _moveCost[i] = data != null ? Mathf.Max(0.1f, data.MoveCost) : 1f;
            // Rounded once here so every build uses identical integer costs (no float drift)
            _tileCost[i] = Mathf.Clamp(Mathf.RoundToInt(_moveCost[i] * 10f), 1, MaxTileCost);
        }

        BuildLandmasses();

        FieldsBuiltTotal   = 0;
        FieldsEvictedTotal = 0;
        PendingThisTick    = 0;
        _builtThisTick     = 0;

        // Unsubscribe first so calling Initialize again doesn't register the handler twice.
        // (A repeat call does move this handler to the end of the TickEvent order.)
        EventBus.Unsubscribe<TickEvent>(OnTick);
        EventBus.Subscribe<TickEvent>(OnTick);

        _initialized = true;
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
    }

    private void OnTick(TickEvent e)
    {
        _currentTick    = e.TickCount;
        _builtThisTick  = 0;
        PendingThisTick = 0;
    }

    // ── Queries ───────────────────────────────────────────────────────────────

    public bool IsWalkable(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) && _walkable[tile.x + tile.y * _width];

    public int GetLandmass(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) ? _landmass[tile.x + tile.y * _width] : -1;

    public bool SameLandmass(Vector2Int a, Vector2Int b)
    {
        int la = GetLandmass(a);
        return la >= 0 && la == GetLandmass(b); // -1 (unwalkable) never matches
    }

    // How expensive it is to step onto this tile (1 = open ground). Walkers use it for timing.
    public float GetMoveCost(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) ? _moveCost[tile.x + tile.y * _width] : 1f;

    // The next tile to step onto to head for `dest`. Called by every walker every step, so
    // this path must not allocate.
    public PathStep GetStep(Vector2Int from, Vector2Int dest, out Vector2Int next)
    {
        next = from; // every result except Step leaves the walker where it is
        if (!_initialized) return PathStep.Unreachable;
        if (from == dest)  return PathStep.Arrived;
        if (!InBounds(from.x, from.y) || !InBounds(dest.x, dest.y)) return PathStep.Unreachable;

        int fromIndex = from.x + from.y * _width;
        int destIndex = dest.x + dest.y * _width;

        // Unwalkable tiles are labelled -1, so this one check covers "either tile unwalkable"
        // as well as "different landmass"
        int mass = _landmass[fromIndex];
        if (mass < 0 || mass != _landmass[destIndex]) return PathStep.Unreachable;

        var map = _mapByDest[destIndex];
        if (map == null)
        {
            // Max(1, …) so a zero in the asset can't stall every walker forever
            if (_builtThisTick >= Mathf.Max(1, settings.PathFieldsPerTick))
            {
                PendingThisTick++;
                return PathStep.Pending;
            }
            map = BuildRouteMap(destIndex);
        }

        map.LastUsedTick = _currentTick;

        byte dir = map.Dirs[fromIndex];
        // Can't happen when the landmass labels and the build share CanStep; defensive only
        if (dir == NoStep) return PathStep.Unreachable;

        next = from + Offsets[dir];
        return PathStep.Step;
    }

    // ── Movement rule (single source of truth) ────────────────────────────────

    private bool InBounds(int x, int y) => x >= 0 && x < _width && y >= 0 && y < _height;

    // May a walker on (x, y) step in direction d? Assumes (x, y) itself is walkable.
    private bool CanStep(int x, int y, int d)
    {
        int dx = Offsets[d].x;
        int dy = Offsets[d].y;
        int nx = x + dx;
        int ny = y + dy;
        if (!InBounds(nx, ny) || !_walkable[nx + ny * _width]) return false;

        if (dx != 0 && dy != 0)
        {
            // No corner cutting: both tiles the diagonal squeezes between must be walkable.
            // They are in bounds whenever both ends are, so no extra bounds check is needed.
            if (!_walkable[x + ny * _width] || !_walkable[nx + y * _width]) return false;
        }
        return true;
    }

    // ── Landmass labels ───────────────────────────────────────────────────────

    // Breadth-first flood fill using CanStep, so two tiles share a label exactly when a walker
    // can get from one to the other. TileInfo.IslandId is not reused: WorldGenerator built it
    // 4-way over all land including mountains, so one island can hold several walkable areas
    // a walker cannot travel between.
    private void BuildLandmasses()
    {
        int count = _width * _height;
        for (int i = 0; i < count; i++) _landmass[i] = -1;

        int nextLabel = 0;
        for (int start = 0; start < count; start++)
        {
            if (!_walkable[start] || _landmass[start] >= 0) continue;

            // Each tile is queued at most once per fill, so a queue of `count` slots
            // (reset per landmass) can't overflow
            int head = 0, tail = 0;
            _landmass[start] = nextLabel;
            _bfsQueue[tail++] = start;

            while (head < tail)
            {
                int cur = _bfsQueue[head++];
                int cx  = cur % _width;
                int cy  = cur / _width;
                for (int d = 0; d < Offsets.Length; d++)
                {
                    if (!CanStep(cx, cy, d)) continue;
                    int n = (cx + Offsets[d].x) + (cy + Offsets[d].y) * _width;
                    if (_landmass[n] >= 0) continue;
                    _landmass[n] = nextLabel;
                    _bfsQueue[tail++] = n;
                }
            }
            nextLabel++;
        }
    }

    // ── Route-map build (Dijkstra outward from the destination) ───────────────

    private RouteMap BuildRouteMap(int destIndex)
    {
        int count = _width * _height;
        var map   = _pool.Count > 0 ? _pool.Pop() : new RouteMap { Dirs = new byte[count] };
        var dirs  = map.Dirs;

        for (int i = 0; i < count; i++)
        {
            dirs[i]      = NoStep;
            _bestCost[i] = int.MaxValue;
        }

        // Searching backwards from the destination finds, for every tile at once, the cheapest
        // route TO the destination. That is what makes one map serve every walker.
        _heapCount = 0;
        _bestCost[destIndex] = 0;
        HeapPush(destIndex, 0);

        while (_heapCount > 0)
        {
            int b = HeapPop(out int costB);
            // Lazy deletion: a stale heap entry from before this tile's cost improved; skip it
            if (costB > _bestCost[b]) continue;

            int bx = b % _width;
            int by = b / _width;
            int enterB = _tileCost[b]; // every step costed here enters B

            for (int d = 0; d < Offsets.Length; d++)
            {
                int ax = bx + Offsets[d].x;
                int ay = by + Offsets[d].y;
                if (!InBounds(ax, ay)) continue;
                int a = ax + ay * _width;
                if (!_walkable[a]) continue;

                // The walker moves A → B, which is the opposite of d. Check the rule from A's
                // side. The diagonal corner test looks at the same two tiles from either end,
                // so this matches the landmass fill exactly.
                int towardB = 7 - d;
                if (!CanStep(ax, ay, towardB)) continue;

                bool diagonal = Offsets[d].x != 0 && Offsets[d].y != 0;
                int  cost     = costB + enterB * (diagonal ? DiagonalFactor : OrthogonalFactor);

                // Strictly-less: on a tie the first route found is kept. Either is equally short,
                // and costs are always positive, so following the arrows can never loop.
                if (cost < _bestCost[a])
                {
                    _bestCost[a] = cost;
                    dirs[a]      = (byte)towardB;
                    HeapPush(a, cost);
                }
            }
        }

        map.DestIndex    = destIndex;
        map.LastUsedTick = _currentTick; // stamped before eviction so the new map is protected
        map.ListIndex    = _built.Count;
        _built.Add(map);
        _mapByDest[destIndex] = map;

        _builtThisTick++;
        FieldsBuiltTotal++;
        EvictIfOverLimit();
        return map;
    }

    // ── Cache eviction ────────────────────────────────────────────────────────

    // Drops least-recently-used maps until the cache fits. A map used this tick is never
    // dropped: if every map is in use the cache is allowed to exceed the limit, because
    // throwing away a route a walker needs right now would just get it rebuilt next tick.
    // Linear scan is fine; this only runs after a build, and builds are capped per tick.
    private void EvictIfOverLimit()
    {
        int limit = Mathf.Max(1, settings.PathFieldCacheSize);
        while (_built.Count > limit)
        {
            int oldest = -1;
            for (int i = 0; i < _built.Count; i++)
            {
                var m = _built[i];
                if (m.LastUsedTick == _currentTick) continue;
                if (oldest < 0 || m.LastUsedTick < _built[oldest].LastUsedTick) oldest = i;
            }
            if (oldest < 0) return; // everything is in use this tick

            var victim = _built[oldest];
            // Swap-remove: move the last entry into the gap so removal doesn't shift the list
            int last = _built.Count - 1;
            _built[oldest] = _built[last];
            _built[oldest].ListIndex = oldest;
            _built.RemoveAt(last);

            _mapByDest[victim.DestIndex] = null;
            _pool.Push(victim);
            FieldsEvictedTotal++;
        }
    }

    // ── Binary min-heap (parallel arrays, keyed on cost) ──────────────────────

    private void HeapPush(int tile, int cost)
    {
        int i = _heapCount++;
        // Sift up: pull parents down until the new entry's slot is found
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (_heapCost[parent] <= cost) break;
            _heapCost[i] = _heapCost[parent];
            _heapTile[i] = _heapTile[parent];
            i = parent;
        }
        _heapCost[i] = cost;
        _heapTile[i] = tile;
    }

    private int HeapPop(out int cost)
    {
        int top = _heapTile[0];
        cost    = _heapCost[0];

        _heapCount--;
        int lastCost = _heapCost[_heapCount];
        int lastTile = _heapTile[_heapCount];

        // Sift down: move the former last entry from the root to where it belongs
        int i = 0;
        while (true)
        {
            int child = 2 * i + 1;
            if (child >= _heapCount) break;
            if (child + 1 < _heapCount && _heapCost[child + 1] < _heapCost[child]) child++;
            if (lastCost <= _heapCost[child]) break;
            _heapCost[i] = _heapCost[child];
            _heapTile[i] = _heapTile[child];
            i = child;
        }
        if (_heapCount > 0)
        {
            _heapCost[i] = lastCost;
            _heapTile[i] = lastTile;
        }
        return top;
    }
}

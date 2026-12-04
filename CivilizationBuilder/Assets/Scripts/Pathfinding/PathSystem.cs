using System.Collections.Generic;
using System.Runtime.CompilerServices; // MethodImpl, so the shared step lookup can be inlined
using UnityEngine;

// What GetStep (land) or GetSeaStep (sea) tells a mover to do this tick.
public enum PathStep
{
    Step,        // move onto `next`
    Arrived,     // already standing on the destination
    Unreachable, // no route exists (other landmass or sea body, impassable tile, off-map)
    Pending      // the route map isn't built yet and this tick's budget is spent; ask again next tick
}

// A place where land meets sailable water: walkers board or come ashore on Coast, and boats
// moor on Dock. PathSystem.CoastSpots lists every one. "readonly struct" means no field can
// change after construction, so the copies the list hands out can't be modified by mistake.
public readonly struct CoastSpot
{
    public readonly Vector2Int Coast;    // walkable land tile with a sailable 4-neighbour
    public readonly Vector2Int Dock;     // that sailable 4-neighbour
    public readonly int        Landmass; // GetLandmass(Coast)
    public readonly int        SeaBody;  // GetSeaBody(Dock)

    public CoastSpot(Vector2Int coast, Vector2Int dock, int landmass, int seaBody)
    {
        Coast    = coast;
        Dock     = dock;
        Landmass = landmass;
        SeaBody  = seaBody;
    }
}

// Shared pathfinding for every walker and boat in the world.
//
// Instead of one A* search per walker, we build one "route map" (a flow field) per DESTINATION
// tile: for every tile on the destination's landmass it stores which way to step to get closer
// by the cheapest route. Thousands of walkers heading to the same few places then cost one
// array read each per step.
//
// Two layers share that machinery:
//   • Land (walkers, GetStep): walkable tiles; connected areas are landmasses.
//   • Sea (boats, GetSeaStep): sailable (water) tiles; connected areas are sea bodies, so an
//     enclosed lake is a body of its own. Every sea tile costs the same to enter.
// Each layer keeps its own labels and route-map cache. They share the Dijkstra scratch and one
// per-tick build budget. CoastSpots joins the two: every place a walker can board or land.
//
// A route map stays valid forever because terrain never changes after world generation
// (floods only change ownership) and walkers may cross any passable land whoever owns it.
// If terrain ever does change, call Initialize() again: it rebuilds the grids and drops
// every cached route map.
//
// Movement rules (shared by the labels and the route-map build through CanStep, so
// "same landmass" or "same sea body" means exactly "reachable"):
//   • 8 directions.
//   • A diagonal step is allowed only if both tiles it passes between are passable on that
//     layer, so walkers never cut a corner past water or a mountain, and boats never slip
//     between two land tiles that touch at a corner.
//   • Stepping onto a land tile costs its MoveCost: ×10 for an orthogonal step, ×14 for a
//     diagonal one (14/10 ≈ √2, so a diagonal costs its true extra distance). A sea tile
//     always costs 1, so a sea step costs 10 orthogonal or 14 diagonal.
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

    // The four orthogonal directions as Offsets indices: up, left, right, down. A coast spot's
    // dock is always straight off the shore, never diagonally past a corner.
    private static readonly int[] OrthogonalDirs = { 1, 3, 4, 6 };

    private const byte NoStep = 255;          // route-map entry: destination itself, impassable, or another landmass / sea body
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
        public int    ListIndex;     // position in its layer's Built list, so eviction can swap-remove in O(1)
    }

    // Everything one kind of mover needs: which tiles it may enter, what each costs, which
    // connected area each belongs to, and its own route-map cache. Land and sea each get one
    // instance. The Dijkstra scratch and the per-tick budget live on PathSystem and are shared.
    private sealed class RouteLayer
    {
        public bool[] Passable;   // land: walkable (land && passable); sea: sailable (water)
        public int[]  TileCost;   // cost to enter each tile, min 1; only meaningful on passable tiles
        public int[]  Labels;     // connected-area id per passable tile (landmass or sea body); -1 otherwise
        public int    LabelCount; // labels run 0 … LabelCount - 1

        // Route-map cache, bounded by PathFieldCacheSize for each layer separately
        public RouteMap[]               MapByDest;     // indexed by destination tile; null = not built
        public readonly List<RouteMap>  Built = new(); // every live map, for eviction scans
        public readonly Stack<RouteMap> Pool  = new(); // evicted maps, reused so builds don't allocate

        // New world size: fresh grids. Pooled maps are dropped because their byte[]s are the wrong size now.
        public void Allocate(int count)
        {
            Passable  = new bool[count];
            TileCost  = new int[count];
            Labels    = new int[count];
            MapByDest = new RouteMap[count];
            Built.Clear();
            Pool.Clear();
        }

        // Same world size: old route maps describe old terrain, but their arrays are still the
        // right size, so recycle them
        public void RecycleAllMaps()
        {
            for (int i = 0; i < Built.Count; i++)
            {
                MapByDest[Built[i].DestIndex] = null;
                Pool.Push(Built[i]);
            }
            Built.Clear();
        }
    }

    // ── World grids (rebuilt by Initialize) ───────────────────────────────────
    private int     _width;
    private int     _height;
    private float[] _moveCost;  // raw MoveCost for GetMoveCost (walker step timing)
    private bool    _initialized;

    // ── Movement layers ───────────────────────────────────────────────────────
    // readonly: the layer objects live as long as this component; Initialize refills their contents
    private readonly RouteLayer _land = new(); // walkers: labels are landmasses
    private readonly RouteLayer _sea  = new(); // boats: labels are sea bodies

    // ── Coasts (rebuilt by Initialize) ────────────────────────────────────────
    private readonly List<CoastSpot> _coastSpots = new();
    // Flattened landmass × sea-body table: [landmass * seaBodyCount + seaBody] is true when some
    // coast of that landmass borders that sea body
    private bool[] _coastTouchesSea;

    // ── Scratch reused by every build on either layer (allocated once in Initialize) ──
    private int[] _bestCost;  // Dijkstra: cheapest known cost from each tile to the destination
    private int[] _heapCost;  // binary min-heap, parallel arrays: key…
    private int[] _heapTile;  // …and tile index
    private int   _heapCount;
    private int[] _bfsQueue;  // landmass / sea-body flood fill

    // ── Per-tick budget (one budget shared by both layers) ────────────────────
    private int _currentTick;
    private int _builtThisTick; // land and sea builds together

    // ── Diagnostics (both layers together) ────────────────────────────────────
    public int CachedFieldCount   => _land.Built.Count + _sea.Built.Count;
    public int FieldsBuiltTotal   { get; private set; } // reset by Initialize
    public int FieldsEvictedTotal { get; private set; } // reset by Initialize
    public int PendingThisTick    { get; private set; } // requests refused for budget this tick

    // ── Setup ─────────────────────────────────────────────────────────────────

    // Call once after WorldGenerator.Generate(); call again to rebuild after any terrain change.
    // GameManager must call this before the systems that call GetStep or GetSeaStep initialize,
    // so this TickEvent handler runs before theirs (EventBus invokes handlers in subscription order).
    public void Initialize()
    {
        _initialized = false;
        _coastSpots.Clear(); // a failed Initialize must not leave the old world's coasts listed
        if (settings == null || worldMap == null || worldMap.Width <= 0 || worldMap.Height <= 0)
        {
            Debug.LogError("PathSystem: settings or worldMap is unassigned, or the world hasn't been generated yet.");
            return;
        }

        int width  = worldMap.Width;
        int height = worldMap.Height;
        int count  = width * height;
        bool sameSize = _land.Passable != null && width == _width && height == _height;

        if (sameSize)
        {
            _land.RecycleAllMaps();
            _sea.RecycleAllMaps();
        }
        else
        {
            _land.Allocate(count);
            _sea.Allocate(count);
            _moveCost = new float[count];
            _bestCost = new int[count];
            _bfsQueue = new int[count];

            // Lazy deletion means a tile can sit in the heap more than once. It is pushed only
            // when a settled neighbour improves it, each tile settles once and has at most 8
            // neighbours, so a build makes at most 1 + 8 × count pushes, and the heap can
            // never hold more than that.
            _heapCost = new int[1 + 8 * count];
            _heapTile = new int[1 + 8 * count];
        }

        _width  = width;
        _height = height;

        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i    = x + y * width;
            var data = worldMap.GetTile(new Vector2Int(x, y)).Data; // GetTile never returns null in bounds
            _land.Passable[i] = data != null && data.IsLand && data.IsPassable;
            // Sailable = any water tile. IsPassable isn't checked: it is false on Ocean because it
            // means "walkable", and boats are exactly what crosses it.
            _sea.Passable[i]  = data != null && !data.IsLand;
            _moveCost[i] = data != null ? Mathf.Max(0.1f, data.MoveCost) : 1f;
            // Rounded once here so every build uses identical integer costs (no float drift)
            _land.TileCost[i] = Mathf.Clamp(Mathf.RoundToInt(_moveCost[i] * 10f), 1, MaxTileCost);
            _sea.TileCost[i]  = 1; // open water costs the same everywhere
        }

        BuildLabels(_land); // landmasses
        BuildLabels(_sea);  // sea bodies
        BuildCoasts();      // needs both sets of labels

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

    // ── Land queries (walkers) ────────────────────────────────────────────────

    public bool IsWalkable(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) && _land.Passable[tile.x + tile.y * _width];

    public int GetLandmass(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) ? _land.Labels[tile.x + tile.y * _width] : -1;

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
    public PathStep GetStep(Vector2Int from, Vector2Int dest, out Vector2Int next) =>
        GetStepOn(_land, from, dest, out next);

    // ── Sea queries (boats) ───────────────────────────────────────────────────

    public bool IsSailable(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) && _sea.Passable[tile.x + tile.y * _width];

    // Label of the connected sea area this tile belongs to; -1 if it isn't sailable
    public int GetSeaBody(Vector2Int tile) =>
        _initialized && InBounds(tile.x, tile.y) ? _sea.Labels[tile.x + tile.y * _width] : -1;

    public bool SameSeaBody(Vector2Int a, Vector2Int b)
    {
        int sa = GetSeaBody(a);
        return sa >= 0 && sa == GetSeaBody(b); // -1 (not sailable) never matches
    }

    // GetStep for boats: the same results over sailable tiles. Unreachable when either end isn't
    // sailable or they're in different sea bodies.
    public PathStep GetSeaStep(Vector2Int from, Vector2Int dest, out Vector2Int next) =>
        GetStepOn(_sea, from, dest, out next);

    // True when some sea body touches a coast of both landmasses, so a boat could carry people
    // from one to the other. CanSail(a, a) is true whenever landmass a has any coast.
    // O(number of sea bodies).
    public bool CanSail(int landmassA, int landmassB)
    {
        if (!_initialized) return false;
        int lands = _land.LabelCount;
        if (landmassA < 0 || landmassA >= lands || landmassB < 0 || landmassB >= lands) return false;

        int seas = _sea.LabelCount;
        int rowA = landmassA * seas; // start of landmass A's row in the flattened table
        int rowB = landmassB * seas;
        for (int s = 0; s < seas; s++)
        {
            if (_coastTouchesSea[rowA + s] && _coastTouchesSea[rowB + s]) return true;
        }
        return false;
    }

    // Every (coast, dock) pair, built in Initialize: one entry per walkable shore tile for each
    // sailable 4-neighbour. Loop over it with for and an index: foreach through the
    // IReadOnlyList interface boxes the enumerator, which allocates.
    public IReadOnlyList<CoastSpot> CoastSpots => _coastSpots;

    // ── Shared step lookup ────────────────────────────────────────────────────

    // GetStep and GetSeaStep both run this. AggressiveInlining asks the compiler to paste it into
    // both callers, so the walker hot path costs no extra method call.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private PathStep GetStepOn(RouteLayer layer, Vector2Int from, Vector2Int dest, out Vector2Int next)
    {
        next = from; // every result except Step leaves the mover where it is
        if (!_initialized) return PathStep.Unreachable;
        if (from == dest)  return PathStep.Arrived;
        if (!InBounds(from.x, from.y) || !InBounds(dest.x, dest.y)) return PathStep.Unreachable;

        int fromIndex = from.x + from.y * _width;
        int destIndex = dest.x + dest.y * _width;

        // Impassable tiles are labelled -1, so this one check covers "either tile impassable"
        // as well as "different landmass / sea body"
        int[] labels = layer.Labels;
        int   area   = labels[fromIndex];
        if (area < 0 || area != labels[destIndex]) return PathStep.Unreachable;

        var map = layer.MapByDest[destIndex];
        if (map == null)
        {
            // One budget for both layers: a sea build uses up a land build this tick too.
            // Max(1, …) so a zero in the asset can't stall every mover forever.
            if (_builtThisTick >= Mathf.Max(1, settings.PathFieldsPerTick))
            {
                PendingThisTick++;
                return PathStep.Pending;
            }
            map = BuildRouteMap(layer, destIndex);
        }

        map.LastUsedTick = _currentTick;

        byte dir = map.Dirs[fromIndex];
        // Can't happen when the labels and the build share CanStep; defensive only
        if (dir == NoStep) return PathStep.Unreachable;

        next = from + Offsets[dir];
        return PathStep.Step;
    }

    // ── Movement rule (single source of truth) ────────────────────────────────

    private bool InBounds(int x, int y) => x >= 0 && x < _width && y >= 0 && y < _height;

    // May a mover on (x, y) step in direction d, given which tiles its layer may enter?
    // Assumes (x, y) itself is passable.
    private bool CanStep(bool[] passable, int x, int y, int d)
    {
        int dx = Offsets[d].x;
        int dy = Offsets[d].y;
        int nx = x + dx;
        int ny = y + dy;
        if (!InBounds(nx, ny) || !passable[nx + ny * _width]) return false;

        if (dx != 0 && dy != 0)
        {
            // No corner cutting: both tiles the diagonal squeezes between must be passable.
            // They are in bounds whenever both ends are, so no extra bounds check is needed.
            if (!passable[x + ny * _width] || !passable[nx + y * _width]) return false;
        }
        return true;
    }

    // ── Connected-area labels (landmasses / sea bodies) ───────────────────────

    // Breadth-first flood fill using CanStep, so two tiles share a label exactly when a mover
    // can get from one to the other. On land, TileInfo.IslandId is not reused: WorldGenerator
    // built it 4-way over all land including mountains, so one island can hold several walkable
    // areas a walker cannot travel between. At sea the same fill gives each enclosed lake its
    // own label, separate from the open ocean.
    private void BuildLabels(RouteLayer layer)
    {
        int    count    = _width * _height;
        bool[] passable = layer.Passable;
        int[]  labels   = layer.Labels;
        for (int i = 0; i < count; i++) labels[i] = -1;

        int nextLabel = 0;
        for (int start = 0; start < count; start++)
        {
            if (!passable[start] || labels[start] >= 0) continue;

            // Each tile is queued at most once per fill, so a queue of `count` slots
            // (reset per area) can't overflow
            int head = 0, tail = 0;
            labels[start] = nextLabel;
            _bfsQueue[tail++] = start;

            while (head < tail)
            {
                int cur = _bfsQueue[head++];
                int cx  = cur % _width;
                int cy  = cur / _width;
                for (int d = 0; d < Offsets.Length; d++)
                {
                    if (!CanStep(passable, cx, cy, d)) continue;
                    int n = (cx + Offsets[d].x) + (cy + Offsets[d].y) * _width;
                    if (labels[n] >= 0) continue;
                    labels[n] = nextLabel;
                    _bfsQueue[tail++] = n;
                }
            }
            nextLabel++;
        }
        layer.LabelCount = nextLabel;
    }

    // ── Coasts ────────────────────────────────────────────────────────────────

    // Lists every (walkable shore tile, sailable 4-neighbour) pair, then records which sea
    // bodies each landmass touches so CanSail is a short scan. Runs only in Initialize, so the
    // allocations here never happen during play.
    private void BuildCoasts()
    {
        _coastSpots.Clear();
        for (int y = 0; y < _height; y++)
        for (int x = 0; x < _width; x++)
        {
            int i = x + y * _width;
            if (!_land.Passable[i]) continue; // only a tile a walker can stand on can be boarded from

            for (int k = 0; k < OrthogonalDirs.Length; k++)
            {
                var offset = Offsets[OrthogonalDirs[k]];
                int nx = x + offset.x;
                int ny = y + offset.y;
                if (!InBounds(nx, ny)) continue;
                int n = nx + ny * _width;
                if (!_sea.Passable[n]) continue;

                _coastSpots.Add(new CoastSpot(new Vector2Int(x, y), new Vector2Int(nx, ny),
                                              _land.Labels[i], _sea.Labels[n]));
            }
        }

        int seas = _sea.LabelCount;
        _coastTouchesSea = new bool[_land.LabelCount * seas];
        for (int s = 0; s < _coastSpots.Count; s++)
        {
            var spot = _coastSpots[s];
            _coastTouchesSea[spot.Landmass * seas + spot.SeaBody] = true;
        }
    }

    // ── Route-map build (Dijkstra outward from the destination) ───────────────

    private RouteMap BuildRouteMap(RouteLayer layer, int destIndex)
    {
        int count = _width * _height;
        var map   = layer.Pool.Count > 0 ? layer.Pool.Pop() : new RouteMap { Dirs = new byte[count] };
        var dirs  = map.Dirs;
        // Copied into locals once so the inner loop doesn't re-read them through `layer`
        bool[] passable = layer.Passable;
        int[]  tileCost = layer.TileCost;

        for (int i = 0; i < count; i++)
        {
            dirs[i]      = NoStep;
            _bestCost[i] = int.MaxValue;
        }

        // Searching backwards from the destination finds, for every tile at once, the cheapest
        // route TO the destination. That is what makes one map serve every mover.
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
            int enterB = tileCost[b]; // every step costed here enters B

            for (int d = 0; d < Offsets.Length; d++)
            {
                int ax = bx + Offsets[d].x;
                int ay = by + Offsets[d].y;
                if (!InBounds(ax, ay)) continue;
                int a = ax + ay * _width;
                if (!passable[a]) continue;

                // The mover goes A → B, which is the opposite of d. Check the rule from A's
                // side. The diagonal corner test looks at the same two tiles from either end,
                // so this matches the label fill exactly.
                int towardB = 7 - d;
                if (!CanStep(passable, ax, ay, towardB)) continue;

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
        map.ListIndex    = layer.Built.Count;
        layer.Built.Add(map);
        layer.MapByDest[destIndex] = map;

        _builtThisTick++;
        FieldsBuiltTotal++;
        EvictIfOverLimit(layer);
        return map;
    }

    // ── Cache eviction ────────────────────────────────────────────────────────

    // Drops this layer's least-recently-used maps until its cache fits. Each layer has its own
    // PathFieldCacheSize limit, so a burst of sea routes never pushes out land routes. A map
    // used this tick is never dropped: if every map is in use the cache is allowed to exceed the
    // limit, because throwing away a route a mover needs right now would just get it rebuilt
    // next tick. Linear scan is fine; this only runs after a build, and builds are capped per tick.
    private void EvictIfOverLimit(RouteLayer layer)
    {
        var built = layer.Built;
        int limit = Mathf.Max(1, settings.PathFieldCacheSize);
        while (built.Count > limit)
        {
            int oldest = -1;
            for (int i = 0; i < built.Count; i++)
            {
                var m = built[i];
                if (m.LastUsedTick == _currentTick) continue;
                if (oldest < 0 || m.LastUsedTick < built[oldest].LastUsedTick) oldest = i;
            }
            if (oldest < 0) return; // everything is in use this tick

            var victim = built[oldest];
            // Swap-remove: move the last entry into the gap so removal doesn't shift the list
            int last = built.Count - 1;
            built[oldest] = built[last];
            built[oldest].ListIndex = oldest;
            built.RemoveAt(last);

            layer.MapByDest[victim.DestIndex] = null;
            layer.Pool.Push(victim);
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

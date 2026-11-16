// Throwaway spike — delete Assets/Spike/ after the agent-layer go/no-go decision.
using System;
using System.Diagnostics; // Stopwatch — note: write UnityEngine.Debug explicitly below to avoid name clash
using System.IO;
using System.Text;
using UnityEngine;

namespace CivSpike
{
    /// <summary>
    /// Perf harness: validates 10,000 autonomous agents at up to 5x tick rate.
    /// Attach to any GameObject in an empty scene, press Play for ~2 min, then Stop.
    /// Results are written to CivilizationBuilder/SpikeResults/results.txt.
    /// </summary>
    public class AgentSpike : MonoBehaviour
    {
        [Header("Agent Config")]
        [SerializeField] private int   agentCount    = 10_000;
        [SerializeField] private int   mapSize       = 128;

        [Header("Tick Config")]
        [SerializeField] private float secondsPerTick  = 0.5f; // 2 ticks/sec at 1x
        [SerializeField, Range(1f, 5f)] private float speedMultiplier = 5f; // max 5x

        [Header("Time-Slice Config")]
        [SerializeField, Tooltip("Divide agents into this many buckets; one bucket processes per tick.")]
        private int batchDivisor = 10;

        // --- simulation state (allocated once, never reallocated) ---
        private Citizen[]        _agents;
        private EmergentEvent[]  _eventRing;
        private int              _eventHead, _eventTail;
        private const int        RingSize = 1024; // must be power of 2

        private float  _tickAccumulator;
        private uint   _tickCount;
        private int    _batchCursor;
        private int    _batchSize;

        // --- instrumentation (no per-tick allocation) ---
        private readonly Stopwatch _sw           = new Stopwatch();
        private double             _sumBatchMs;
        private double             _maxBatchMs;
        private int                _batchSamples;
        private int                _gcCountAtStart;
        private long               _memAtStart;
        private float              _soakTimer;
        private const float        LogInterval   = 10f;

        // --- results log (written to file on stop) ---
        private string        _resultsPath;
        private StringBuilder _log = new StringBuilder(8192);

        // --- live OnGUI display ---
        private double _lastAvgMs;
        private int    _lastGcDelta;

        private void Awake()
        {
            // Place results file outside Assets/ so Unity doesn't try to import it.
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            _resultsPath = Path.Combine(projectRoot, "SpikeResults", "results.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(_resultsPath));
        }

        private void Start()
        {
            _batchSize = Mathf.Max(1, agentCount / batchDivisor);

            InitAgents();

            _gcCountAtStart = GC.CollectionCount(0);
            _memAtStart     = GC.GetTotalMemory(false);

            AppendLog($"=== AgentSpike START {DateTime.Now:HH:mm:ss} ===");
            AppendLog($"Agents: {agentCount:N0}  |  BatchDivisor: {batchDivisor}  |  BatchSize: {_batchSize:N0}");
            AppendLog($"TickRate: {(1f / secondsPerTick) * speedMultiplier:F1}/sec  |  SpeedMult: {speedMultiplier}x");
            AppendLog($"Mem at start: {_memAtStart / 1024:N0} KB");
            AppendLog("---");
            UnityEngine.Debug.Log($"[AgentSpike] Running. Results → {_resultsPath}");
        }

        private void InitAgents()
        {
            // Two single allocations — no further allocation expected during the soak.
            _agents    = new Citizen[agentCount];
            _eventRing = new EmergentEvent[RingSize];

            for (int i = 0; i < agentCount; i++)
            {
                // Knuth multiplicative hash spreads sequential indices across the seed space.
                uint seed = (uint)(i * 2654435761u ^ 1234567891u);

                // Derive stable traits from seed — same seed always produces the same agent.
                // This proves deterministic generation without storing a lookup table.
                _agents[i] = new Citizen
                {
                    Seed                  = seed,
                    TileX                 = (short)(Hash(seed)       % mapSize),
                    TileY                 = (short)(Hash(seed ^ 0xF) % mapSize),
                    TraitAggression       = (Hash(seed ^ 1) & 0xFFFF) / 65535f,
                    TraitIndustriousness  = (Hash(seed ^ 2) & 0xFFFF) / 65535f,
                    State                 = (byte)AgentState.Idle,
                    Alive                 = true,
                };
            }
        }

        private void Update()
        {
            float interval = secondsPerTick / speedMultiplier;
            _tickAccumulator += Time.deltaTime;

            // while-loop fires multiple ticks if a frame was slow — same pattern as TickSystem.cs.
            while (_tickAccumulator >= interval)
            {
                _tickAccumulator -= interval;
                Tick();
            }

            _soakTimer += Time.deltaTime;
            if (_soakTimer >= LogInterval)
            {
                _soakTimer = 0f;
                LogReport();
            }
        }

        private void Tick()
        {
            _sw.Restart(); // zero-alloc stopwatch reset (Restart = Stop + Reset + Start)

            // Compute end of this bucket; clamp to array bounds.
            int end = Mathf.Min(_batchCursor + _batchSize, agentCount);
            for (int i = _batchCursor; i < end; i++)
                UpdateAgent(i);

            // Advance cursor; wrap at end of array to begin the next time-slice generation.
            _batchCursor = (end >= agentCount) ? 0 : end;

            _sw.Stop();
            double ms = _sw.Elapsed.TotalMilliseconds;
            _sumBatchMs += ms;
            if (ms > _maxBatchMs) _maxBatchMs = ms;
            _batchSamples++;
            _tickCount++;
        }

        private void UpdateAgent(int i)
        {
            // ref avoids copying the 24-byte struct on every access.
            ref Citizen a = ref _agents[i];
            if (!a.Alive) return;

            // Mix seed with tick counter for per-agent per-tick pseudo-randomness.
            // Multiplying tickCount by a large prime avoids low-bit patterns.
            uint r    = Hash(a.Seed ^ (_tickCount * 2654435761u));
            float roll = (r & 0xFFFF) / 65535f; // normalize to [0, 1)

            if (roll < 0.001f)
            {
                // 0.1% — rare emergent event (feud start, religious conversion, etc.)
                // Event is pushed to a ring buffer; no heap allocation.
                PushEvent(i, r);
                a.State = (byte)AgentState.Feuding;
            }
            else if (roll < 0.02f)
            {
                // 2% — migrate to an adjacent tile
                // Unpack distinct direction bits from r to get independent dx/dy.
                int dx = (int)((r >> 8) & 1) - (int)((r >> 9) & 1);
                int dy = (int)((r >> 10) & 1) - (int)((r >> 11) & 1);
                a.TileX = (short)Mathf.Clamp(a.TileX + dx, 0, mapSize - 1);
                a.TileY = (short)Mathf.Clamp(a.TileY + dy, 0, mapSize - 1);
                a.State = (byte)AgentState.Migrating;
            }
            else
            {
                // Trait-weighted state toggle — aggression biases toward feuding over idle rest.
                a.State = roll < 0.15f + 0.3f * a.TraitAggression
                    ? (byte)AgentState.Working
                    : (byte)AgentState.Idle;
            }
        }

        private void PushEvent(int agentIndex, uint r)
        {
            int next = (_eventHead + 1) & (RingSize - 1); // fast modulo — works because RingSize is power of 2
            _eventRing[_eventHead] = new EmergentEvent(agentIndex, _tickCount, (byte)(r % 3));
            _eventHead = next;

            // If ring is full, advance tail to discard the oldest event rather than blocking.
            if (_eventHead == _eventTail)
                _eventTail = (_eventTail + 1) & (RingSize - 1);
        }

        private void LogReport()
        {
            if (_batchSamples == 0) return;

            _lastAvgMs  = _sumBatchMs / _batchSamples;
            _lastGcDelta = GC.CollectionCount(0) - _gcCountAtStart;
            long memNow = GC.GetTotalMemory(false);

            string passFlag = _lastAvgMs <= 2.0 ? "PASS" : (_lastAvgMs <= 4.0 ? "MARGINAL" : "FAIL");
            string line = $"T+{Time.time:F0}s | Ticks: {_tickCount:N0} | AvgBatch: {_lastAvgMs:F3}ms | MaxBatch: {_maxBatchMs:F3}ms | GC Gen0 delta: +{_lastGcDelta} | Mem: {memNow / 1024:N0} KB | [{passFlag}]";
            AppendLog(line);
            UnityEngine.Debug.Log($"[AgentSpike] {line}");

            // reset rolling window
            _sumBatchMs   = 0;
            _maxBatchMs   = 0;
            _batchSamples = 0;
        }

        private void OnDestroy()
        {
            LogReport(); // flush last partial window

            int gcDelta = GC.CollectionCount(0) - _gcCountAtStart;
            long memFinal = GC.GetTotalMemory(false);

            AppendLog("---");
            AppendLog($"=== AgentSpike END {DateTime.Now:HH:mm:ss} ===");
            AppendLog($"Total ticks: {_tickCount:N0} | GC Gen0 during soak: {gcDelta} | Final mem: {memFinal / 1024:N0} KB");
            AppendLog(gcDelta == 0
                ? "ALLOCATION: CLEAN — zero GC collections. Hot path is allocation-free."
                : $"ALLOCATION: WARNING — {gcDelta} GC collection(s) observed. Investigate hot path.");
            AppendLog("");
            AppendLog("--- HEADROOM GUIDE ---");
            AppendLog("Raise agentCount in Inspector (50k, 100k) until AvgBatch > 4ms to find the safety margin.");

            try
            {
                File.AppendAllText(_resultsPath, _log.ToString());
                UnityEngine.Debug.Log($"[AgentSpike] Results written → {_resultsPath}");
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError($"[AgentSpike] Could not write results: {e.Message}");
            }
        }

        // Live HUD — no UI setup required, uses Unity's legacy IMGUI overlay.
        private void OnGUI()
        {
            string status = _lastAvgMs <= 2.0 ? "PASS" : (_lastAvgMs <= 4.0 ? "MARGINAL" : "FAIL");
            string color  = _lastAvgMs <= 2.0 ? "lime" : (_lastAvgMs <= 4.0 ? "yellow" : "red");

            GUI.Label(new Rect(10, 10, 500, 200),
                $"<b>AgentSpike</b>\n" +
                $"Agents: {agentCount:N0}  |  Speed: {speedMultiplier}x  |  Tick: {_tickCount:N0}\n" +
                $"AvgBatch: {_lastAvgMs:F3}ms  |  GC delta: +{_lastGcDelta}\n" +
                $"<color={color}><b>{status}</b></color>  (pass ≤ 2ms, marginal 2–4ms, fail > 4ms)");
        }

        private void AppendLog(string line) => _log.AppendLine(line);

        // Wang hash: good avalanche, branch-free, zero allocation.
        private static uint Hash(uint x)
        {
            x = (x ^ 61u) ^ (x >> 16);
            x *= 9u;
            x ^= x >> 4;
            x *= 0x27d4eb2du;
            x ^= x >> 15;
            return x;
        }
    }
}

// Throwaway spike data types — delete Assets/Spike/ after the agent-layer go/no-go decision.
namespace CivSpike
{
    // Blittable struct; 20 bytes (+ 4 padding) = 24 bytes per agent.
    // 10,000 agents = ~240 KB — fits comfortably in L2 cache.
    internal struct Citizen
    {
        public uint  Seed;                // deterministic generation key; same seed → same traits every time
        public short TileX;
        public short TileY;
        public float TraitAggression;     // [0,1] derived from Seed at init; biases decision weights
        public float TraitIndustriousness;
        public byte  State;               // AgentState enum
        public bool  Alive;
        // 2 bytes implicit padding
    }

    internal enum AgentState : byte { Idle = 0, Working = 1, Migrating = 2, Feuding = 3 }

    // Written to a fixed ring buffer; no heap allocation after init.
    internal readonly struct EmergentEvent
    {
        public readonly int  AgentIndex;
        public readonly uint Tick;
        public readonly byte EventType;  // 0=Migrate, 1=Feud, 2=Conversion

        public EmergentEvent(int agentIndex, uint tick, byte eventType)
        {
            AgentIndex = agentIndex;
            Tick       = tick;
            EventType  = eventType;
        }
    }
}

// Runtime citizen record. Lives in a flat array inside CitizenManager — never a GameObject.
// Traits are derived deterministically from Seed, so any citizen can be reconstructed
// from its seed alone (the basis for on-demand materialization by god powers).
public struct Citizen
{
    public uint  Seed;                 // deterministic generation key
    public int   CivId;                // owning civ; -1 when slot is free
    public short TileX;
    public short TileY;
    public float TraitAggression;      // [0,1] — influences state decisions and AI hooks
    public float TraitFaith;           // [0,1] — influences conversion events (Step C)
    public float TraitIndustriousness; // [0,1] — influences working/idle ratio
    public byte  State;                // cast to AgentState
    public bool  Alive;
}

public enum AgentState : byte
{
    Idle      = 0,
    Working   = 1,
    Migrating = 2,
    Feuding   = 3,
}

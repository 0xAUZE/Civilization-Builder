// Runtime citizen record. Lives in a flat array inside CitizenManager — never a GameObject.
// CitizenRenderer draws every living citizen as one quad in a single shared mesh.
// Traits are derived deterministically from Seed, so any citizen can be reconstructed
// from its seed alone (the basis for on-demand materialization by god powers).
public struct Citizen
{
    public uint  Seed;                 // deterministic generation key
    public int   CivId;                // owning civ; -1 when slot is free
    public short TileX;                // tile the citizen stands on, or is stepping onto (see StepTicks)
    public short TileY;
    // World-space position in tile units (tile + a sub-tile offset, so several citizens can
    // share one tile without overlapping). Pos is where the citizen is as of the latest tick;
    // Prev is where they were one tick earlier. CitizenRenderer blends Prev → Pos between
    // ticks so movement looks smooth even though the simulation only steps once per tick.
    // During a step that takes several ticks, Tile switches to the destination as soon as the
    // step begins and Pos catches up over the following ticks. Pos can therefore still be in
    // the previous tile. Simulation logic always uses Tile; only drawing uses Pos.
    public float PosX;
    public float PosY;
    public float PrevX;
    public float PrevY;
    public float GoalX;                // where Pos is heading: a spot inside TileX/TileY
    public float GoalY;
    public byte  StepTicks;            // ticks left until Pos reaches Goal; 0 = standing still
    public float TraitAggression;      // [0,1] — influences state decisions and AI hooks
    public float TraitFaith;           // [0,1] — influences conversion events (Step C)
    public float TraitIndustriousness; // [0,1] — influences working/idle ratio
    public byte  Loyalty;              // 0–100 loyalty to the current king; drifts toward the city's LoyaltyTarget
    public CitizenJob Job;             // taken from their city's job board; None = unemployed
    public short WorkX;                // tile they walk to and work around; -1 = no fixed workplace
    public short WorkY;                //   (soldiers patrol freely, the unemployed wander)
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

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
    // Order and ArmyCity sit here on purpose. StepTicks is byte 36, and the next float
    // (TraitAggression) must start on a multiple of 4 (byte 40), so the runtime used to leave
    // bytes 37–39 empty as padding. A byte (37) plus a ushort (38–39; a ushort needs an even
    // address) fill that gap exactly, so the struct stays 60 bytes and 10,000 citizens cost
    // no extra memory. Declared anywhere else they would add padding to every citizen.
    public byte   Order;               // cast to ArmyOrder; None for everyone not under orders
    public ushort ArmyCity;            // soldier's home city as City.Id + 1, so a zeroed struct
                                       //   means "no army" without needing a -1 sentinel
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

// What an army has told a soldier to do. Stored in Citizen.Order as a byte (`: byte` keeps the
// enum one byte wide, like CitizenJob).
public enum ArmyOrder : byte
{
    None   = 0, // ordinary life: garrison, wander, commute
    March  = 1, // walking to the enemy city WarSystem picked for their home city's army
    Return = 2, // walking back into their home city's district
    Defend = 3, // walking to their home city's tile and holding on it while the city is under attack
}

public enum AgentState : byte
{
    Idle      = 0,
    Working   = 1,
    Migrating = 2,
    Feuding   = 3,
    Boarding  = 4, // walking to a boat's pickup tile (BoatSystem assigned them to a boat)
    Aboard    = 5, // on a boat: TileX/TileY is the boat's water tile and Pos is the boat's Pos
}

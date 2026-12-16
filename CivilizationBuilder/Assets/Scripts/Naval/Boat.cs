using System.Collections.Generic;
using UnityEngine;

// What a boat is doing right now. `: byte` keeps the enum one byte wide.
public enum BoatState : byte
{
    Building,        // in its harbour's yard; becomes Docked when the build timer runs out
    Docked,          // moored at its home harbour's dock, free for a mission
    Boarding,        // at the dock, waiting for its passengers to walk to the harbour and get on
    Sailing,         // carrying passengers to DestDock
    WaitingOffshore, // (Stage 3C) an army's boat waiting off an enemy coast to carry it home
    Returning,       // sailing back to its home dock: empty, or turned back with passengers
    Sunk,            // sunk or scrapped; stays in BoatSystem.Boats, flagged IsRemoved
}

// Why a boat is sailing. Missions change what happens on arrival (BoatSystem.HandleArrival).
public enum BoatMission : byte
{
    None,      // no mission: building, docked, or heading home
    Colony,    // (Stage 3B) settlers who found a city where they land
    Transport, // (Stage 3C) an army crossing the sea
}

// One boat. Plain C# class (not a MonoBehaviour), created and changed ONLY by BoatSystem;
// everything else (the renderer, UI, AI) treats it as read-only. `internal set` means only code
// in this project's assembly can write a property; by convention only BoatSystem does.
public sealed class Boat
{
    public int         Id           { get; }               // index into BoatSystem.Boats; never reused
    public int         CivId        { get; internal set; }
    public int         HomeCityId   { get; internal set; } // the harbour city it belongs to
    public BoatState   State        { get; internal set; }
    public BoatMission Mission      { get; internal set; }
    public Vector2Int  Tile         { get; internal set; } // water tile it is on (or sailing onto, mid-step)
    public Vector2     Pos          { get; internal set; } // world position in tile units; a tile's centre is Tile + 0.5
    public Vector2     PrevPos      { get; internal set; } // Pos one tick earlier; the renderer blends PrevPos → Pos
    public int         SoldierCount { get; internal set; } // passengers aboard whose Job is Soldier

    // Passengers currently aboard (not counting those still walking to the harbour)
    public int  PassengerCount => AboardCount;
    // Sunk and scrapped boats stay in the list so ids stay valid; this flags them
    public bool IsRemoved      => State == BoatState.Sunk;

    // ── BoatSystem's working state ────────────────────────────────────────────
    // Citizen slots assigned to this boat: Boarding (walking to the harbour) or Aboard.
    // BoatSystem re-checks every one each tick, so a dead or reassigned slot is dropped.
    internal readonly List<int> Passengers = new();
    internal int        AboardCount;      // how many of Passengers are Aboard
    internal Vector2Int DestDock;         // water tile the voyage ends on
    internal Vector2Int ShoreTile;        // land tile, 4-adjacent to DestDock, where passengers step ashore
    internal Vector2Int PickupTile;       // land tile passengers walk to and board from (home HarbourTile)
    internal int        MinAboard;        // fewest passengers aboard for the boat to sail at the boarding deadline
    internal int        BoardingDeadline; // tick at which boarding stops
    internal CoastSpot  ColonySite;       // Colony mission: where the settlers mean to land
    internal bool       ColonyRepicked;   // Colony mission: the site was taken once already and re-picked
    // ── Transport (convoy) state ──
    internal int        ArmyCityId = -1;  // Transport mission: the home city whose army this boat carries; -1 = none
    internal bool       Reembarking;      // WaitingOffshore: taking the army back aboard at ShoreTile
    internal int        ReembarkDeadline; // tick at which re-embarking stops and the boat sails home
    internal int        LastPickupTick;   // tick of the latest pickup request (or the start of re-embarking)
    internal int        MarchingAboard;   // passengers aboard whose Order is still March
    internal int        PrevSoldierCount; // SoldierCount at the end of last tick, before this tick's deaths
    internal int        BuildTicksLeft;   // ticks of building left while State == Building
    internal int        StepTicksLeft;    // ticks until Pos reaches StepGoal; 0 = not mid-step
    internal Vector2    StepGoal;         // centre of Tile while a step is in progress

    internal Boat(int id, int civId, int homeCityId, Vector2Int tile)
    {
        Id         = id;
        CivId      = civId;
        HomeCityId = homeCityId;
        Tile       = tile;
        Pos        = new Vector2(tile.x + 0.5f, tile.y + 0.5f);
        PrevPos    = Pos; // so a new boat doesn't slide in from (0,0) on its first frame
        StepGoal   = Pos;
    }
}

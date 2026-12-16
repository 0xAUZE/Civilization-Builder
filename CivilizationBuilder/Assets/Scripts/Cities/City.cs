using System.Collections.Generic;
using UnityEngine;

// A settlement inside a kingdom. Plain C# class (not a MonoBehaviour) — created, owned
// and mutated only by CitySystem; everything else treats it as read-only.
//
// Each owned tile of a kingdom is administered by that kingdom's nearest city
// (TileInfo.CityId). The tiles a city administers are its "district"; the citizens
// standing in the district are its residents.
public class City
{
    public int        Id   { get; }   // index into CitySystem.Cities; never reused
    public string     Name { get; }
    public Vector2Int Tile { get; internal set; } // only changes when the kingdom relocates (CitySystem.OnCivRelocated)

    // `internal set` = writable only from this assembly's code; by convention only
    // CitySystem writes these. A city changes CivId when it secedes with its prince or is
    // captured in war, and IsCapital when a captured capital's throne moves to another city.
    public int  CivId       { get; internal set; }
    public bool IsCapital   { get; internal set; }
    public bool IsDestroyed { get; internal set; }

    // The prince who runs the city. Null for a capital — the kingdom's Leader governs
    // it directly (look that up with CitizenManager.GetLeader).
    public Notable Governor { get; internal set; }

    // Refreshed once per loyalty sweep (every CitizenBatchDivisor ticks)
    public int   Population    { get; internal set; }
    public float Loyalty       { get; internal set; } = 60f; // resident average, 0–100
    public float LoyaltyTarget { get; internal set; } = 60f; // where conditions are pulling residents
    public int   UnrestSweeps  { get; internal set; }        // consecutive sweeps below the secession threshold

    // Goodwill toward a new king: set when the city leaves in a rebellion, added to its
    // LoyaltyTarget, and faded each sweep by CitySystem, so a young rebel kingdom isn't torn
    // apart by its own ambitious princes straight away. 0 for every other city.
    public float NewAllegianceBonus { get; internal set; }

    // ── Siege (WarSystem drives it; written only through CitySystem.SetSiegeState / CaptureCity) ──
    // 0–100: how far the besieging kingdom has got. Rises while marching enemy soldiers stand near the
    // city with no defender among them, decays once they leave; at 100 the city is captured.
    public float CaptureProgress { get; internal set; }
    // The kingdom filling CaptureProgress; -1 = nobody
    public int   CapturingCivId  { get; internal set; } = -1;
    // Marching enemy soldiers are within SiegeRadius of the city: its garrison walks to the
    // city tile and holds on it
    public bool  UnderAttack     { get; internal set; }

    // ── Harbour (written only through CitySystem.SetHarbour) ──
    // Lets the city build and launch boats. It belongs to the city, so it changes hands with it.
    // It works only while the city's kingdom owns HarbourTile (BoatSystem.IsHarbourUsable), so a
    // flood that strips that tile leaves it dormant until it is rebuilt.
    public bool       HasHarbour  { get; internal set; }
    public Vector2Int HarbourTile { get; internal set; } // land coast tile where passengers board and step ashore
    public Vector2Int DockTile    { get; internal set; } // the water tile beside it where boats moor

    // ── Job board ─────────────────────────────────────────────────────────────
    // All arrays are indexed by (int)CitizenJob. CitySystem refreshes them each sweep.

    // Most workers each job can usefully employ in this district (from its terrain yields)
    public int[] Capacity { get; } = new int[CitizenJobs.Count];
    // Positions the city is currently offering — its workforce shared out across the jobs
    public int[] Openings { get; } = new int[CitizenJobs.Count];
    // Residents holding each job right now; Occupied[(int)CitizenJob.None] = unemployed
    public int[] Occupied { get; } = new int[CitizenJobs.Count];

    public int Unemployed => Occupied[(int)CitizenJob.None];

    // District yield totals per job, and the district tiles that are good for each job
    internal readonly float[]            DistrictYield = new float[CitizenJobs.Count];
    internal readonly List<Vector2Int>[] WorkTiles     = new List<Vector2Int>[CitizenJobs.Count];

    // Running totals for the sweep in progress; folded into the public stats when it completes
    internal int SampleCount;
    internal int SampleLoyaltySum;
    internal readonly int[] SampleJobs = new int[CitizenJobs.Count];

    public City(int id, string name, Vector2Int tile, int civId, bool isCapital)
    {
        Id        = id;
        Name      = name;
        Tile      = tile;
        CivId     = civId;
        IsCapital = isCapital;

        // An array of lists starts out as an array of nulls — each list must be created
        for (int i = 0; i < WorkTiles.Length; i++)
            WorkTiles[i] = new List<Vector2Int>();
    }
}

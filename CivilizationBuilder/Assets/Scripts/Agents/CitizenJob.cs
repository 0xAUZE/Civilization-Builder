// What a citizen does for a living. Each productive job staffs one kind of yield;
// soldiers make up the kingdom's military strength.
//
// `: byte` stores the enum in one byte instead of the default four — it lives inside the
// Citizen struct, of which there can be 10,000.
public enum CitizenJob : byte
{
    None     = 0, // unemployed
    Farmer   = 1, // food
    Labourer = 2, // production
    Merchant = 3, // gold
    Scholar  = 4, // science
    Soldier  = 5, // military strength
}

public static class CitizenJobs
{
    // Number of enum values, used to size per-job arrays (index an array with (int)job)
    public const int Count = 6;

    // Short labels for UI, indexed by (int)CitizenJob
    public static readonly string[] Labels = { "Idle", "Farm", "Labour", "Trade", "Study", "Army" };
}

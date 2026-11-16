// A citizen that has been promoted to a named, persistent individual.
// Every active civ always has exactly one living Leader Notable at all times.
// Princes govern non-capital cities (one per city, created when the city is founded).
// Other roles (Hero, Priest, Merchant) are created by god powers or emergent events (Step C).
public enum NotableRole { Leader, Hero, Priest, Merchant, Prince }

public class Notable
{
    public string      Name            { get; }
    // CivId and Role are settable because a Prince who secedes becomes the Leader of a
    // new civ — same person, new allegiance and title. Only CitizenManager changes them.
    public int         CivId           { get; set; }
    public NotableRole Role            { get; set; }
    public float       TraitAggression { get; }
    public float       TraitCourage    { get; }
    public float       TraitFaith      { get; }
    // Only meaningful for Princes: Ambition is the urge to rule in his own right, Fealty
    // is his personal loyalty to the king. A city can only secede while Ambition > Fealty.
    public float       TraitAmbition   { get; }
    public float       TraitFealty     { get; }
    // Only meaningful for a Leader: sets the level corruption settles at during their reign
    // (0 = an honest court, 1 = a thoroughly crooked one).
    public float       TraitGreed      { get; }
    public bool        IsAlive         { get; private set; } = true;

    // Tick at which this notable dies of old age; -1 = no lifespan assigned (heroes, priests).
    // Only CitizenManager sets it — once, when the notable first takes office.
    public int         DeathTick       { get; set; } = -1;

    // ambition/fealty/greed are optional parameters: callers that don't care (priests)
    // can omit them and get the neutral 0.5 default.
    public Notable(string name, int civId, NotableRole role,
                   float aggression, float courage, float faith,
                   float ambition = 0.5f, float fealty = 0.5f, float greed = 0.5f)
    {
        Name            = name;
        CivId           = civId;
        Role            = role;
        TraitAggression = aggression;
        TraitCourage    = courage;
        TraitFaith      = faith;
        TraitAmbition   = ambition;
        TraitFealty     = fealty;
        TraitGreed      = greed;
    }

    public void Kill() => IsAlive = false;
}

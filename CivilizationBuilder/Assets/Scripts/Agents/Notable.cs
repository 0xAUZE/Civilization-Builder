// A citizen that has been promoted to a named, persistent individual.
// Every active civ always has exactly one living Leader Notable at all times.
// Other roles (Hero, Priest, Merchant) are created by god powers or emergent events (Step C).
public enum NotableRole { Leader, Hero, Priest, Merchant }

public class Notable
{
    public string      Name            { get; }
    public int         CivId           { get; }
    public NotableRole Role            { get; }
    public float       TraitAggression { get; }
    public float       TraitCourage    { get; }
    public float       TraitFaith      { get; }
    public bool        IsAlive         { get; private set; } = true;

    public Notable(string name, int civId, NotableRole role,
                   float aggression, float courage, float faith)
    {
        Name            = name;
        CivId           = civId;
        Role            = role;
        TraitAggression = aggression;
        TraitCourage    = courage;
        TraitFaith      = faith;
    }

    public void Kill() => IsAlive = false;
}

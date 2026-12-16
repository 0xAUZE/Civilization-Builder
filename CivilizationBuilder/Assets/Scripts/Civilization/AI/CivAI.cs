using UnityEngine;

// Drives per-tick AI decisions for one civilization.
// Tick() is called by CivilizationManager in a staggered pattern so civs don't
// all process on the same tick — spreads CPU cost and makes expansion feel organic.
public class CivAI
{
    public Civilization Civ { get; }

    // Set once CivTrappedEvent has been published, so the log isn't spammed every AI tick
    private bool _trappedReported;

    // After a colony search that finds nothing to do (no site in reach, nobody free to sail),
    // the kingdom doesn't search again for this many ticks. The search scans every coast spot,
    // and a crowded kingdom with nowhere to go would otherwise repeat it every AI turn.
    private const int ColonyRetryTicks = 100;
    private int _nextColonySearchTick;

    public CivAI(Civilization civ) { Civ = civ; }

    // citySystem, boatSystem and pathSystem may be null (an unwired scene): the naval step is
    // then skipped, and relocation works as before.
    public void Tick(int tickCount, WorldMap worldMap, CivilizationManager civManager,
                     WarSystem warSystem, GameSettings settings,
                     CitizenManager citizenManager, CitySystem citySystem,
                     BoatSystem boatSystem, PathSystem pathSystem)
    {
        // 0. Relocate — a kingdom founded on a foodless mountain moves down to lower ground.
        // Checked first: moving is a stranded civ's only real fix, so it beats war and expansion.
        // Only a one-city kingdom can move: relocating releases ALL its land, which would
        // abandon every other city (and any colony overseas) with it.
        bool singleCity = citySystem == null || citySystem.CountCities(Civ.Id) <= 1;
        if (singleCity && RelocationStrategy.IsStranded(Civ, worldMap))
        {
            var site = RelocationStrategy.FindSite(Civ, worldMap, settings.RelocationSearchRadius);
            if (site.HasValue)
            {
                civManager.RelocateCiv(Civ, site.Value);
                return; // relocating uses this tick's action
            }

            if (!_trappedReported)
            {
                _trappedReported = true;
                EventBus.Publish(new CivTrappedEvent(Civ.Id));
            }
            // No site — fall through and carry on as usual
        }

        // No "stop when starving" step: a hungry kingdom keeps expanding to reach more farmland.

        // A kingdom at war still takes its normal turn: the fighting is done by its armies
        // (WarSystem), not here. It won't open a second war, because EvaluateWarDeclaration
        // refuses while the kingdom is already at war.

        // The best expansion tile, worked out once: the naval step needs its score to tell
        // whether the kingdom is crowded, and step 2 needs the tile itself
        var expansionTarget = ExpansionStrategy.BestTarget(Civ, worldMap, out float bestScore);

        // 1. Naval step: harbours, boats and colonies. One action at most; if it acts, the
        // tick is used. Otherwise the kingdom expands on land as usual.
        if (citySystem != null && boatSystem != null && pathSystem != null &&
            NavalStep(tickCount, expansionTarget.HasValue, bestScore, worldMap, settings,
                      citySystem, boatSystem, pathSystem, warSystem))
            return;

        // 2. Expand into unclaimed land
        if (expansionTarget.HasValue)
        {
            worldMap.SetOwner(expansionTarget.Value, Civ.Id);
            Civ.ClaimTile(expansionTarget.Value);
            EventBus.Publish(new CivExpandedEvent(Civ.Id, expansionTarget.Value));
            return; // used the action — skip war evaluation this tick
        }

        // 3. Declare war if expansion is impossible and a weak neighbor exists.
        // No WarSystem (unwired scene) → no wars at all; CivilizationManager logged that once.
        if (warSystem == null) return;

        // Aggressive leaders (TraitAggression → 1) lower the required strength ratio;
        // peaceful leaders (TraitAggression → 0) raise it. Neutral leader (0.5) = base ratio.
        var   leader         = citizenManager?.GetLeader(Civ.Id);
        float leaderAgg      = leader?.TraitAggression ?? 0.5f;
        float effectiveRatio = settings.WarDeclarationRatio * (1.5f - leaderAgg);

        // boatSystem may be null: then only land neighbours are considered
        var warTarget = DiplomacyStrategy.EvaluateWarDeclaration(
            Civ, civManager.AllCivs, worldMap, effectiveRatio, warSystem, boatSystem);
        // WarSystem sets AtWarWith on both sides and publishes WarDeclaredEvent
        if (warTarget != null) warSystem.DeclareWar(Civ, warTarget);
    }

    // ── Naval step ────────────────────────────────────────────────────────────

    // Returns true when it did something (built a harbour, queued a boat, launched a colony).
    private bool NavalStep(int tickCount, bool hasExpansionTarget, float bestScore, WorldMap worldMap,
                           GameSettings settings, CitySystem citySystem, BoatSystem boatSystem,
                           PathSystem pathSystem, WarSystem warSystem)
    {
        // War first: a kingdom fighting an enemy it can only reach by sea needs harbours and transports
        if (warSystem != null && Civ.AtWarWith.Count > 0 &&
            WarNavalAction(settings, citySystem, boatSystem, pathSystem, warSystem))
            return true;

        // Colonise only when crowded at home and populous enough for another city
        if (tickCount >= _nextColonySearchTick &&
            NavalStrategy.IsCrowded(hasExpansionTarget, bestScore, settings) &&
            NavalStrategy.HasPeopleForCity(Civ, citySystem, settings) &&
            ColonyAction(tickCount, worldMap, settings, citySystem, boatSystem, pathSystem))
            return true;

        // In peacetime every harbour keeps a small fleet ready (FleetSizePerHarbour)
        return Civ.AtWarWith.Count == 0 && TopUpFleet(settings, citySystem, boatSystem);
    }

    // For the first sea-only enemy (no land route): (a) without a working harbour that reaches
    // it, build one where one would; (b) otherwise queue transports at a harbour that reaches it,
    // until that harbour has enough boats for the soldiers on its landmass (less the garrison),
    // capped at MaxBoatsPerHarbour. Land wars need nothing here. Returns true if it acted.
    private bool WarNavalAction(GameSettings settings, CitySystem citySystem, BoatSystem boatSystem,
                                PathSystem pathSystem, WarSystem warSystem)
    {
        // foreach over a HashSet<int> uses a struct enumerator, so it doesn't allocate
        foreach (int enemyId in Civ.AtWarWith)
        {
            if (warSystem.HasLandRoute(Civ.Id, enemyId)) continue; // armies can walk

            if (!boatSystem.CanReachBySea(Civ.Id, enemyId))
            {
                if (Civ.Resources[ResourceType.Production] < settings.HarbourProductionCost) return false;
                var city = NavalStrategy.PickWarHarbourCity(Civ, enemyId, citySystem, boatSystem, pathSystem);
                return city != null && boatSystem.TryBuildHarbour(city);
            }

            if (Civ.Resources[ResourceType.Production] < settings.BoatProductionCost) return false;
            var cities = citySystem.Cities;
            for (int i = 0; i < cities.Count; i++)
            {
                var harbour = cities[i];
                if (harbour.IsDestroyed || harbour.CivId != Civ.Id || !boatSystem.HarbourReachesCiv(harbour, enemyId)) continue;

                // Soldiers of this kingdom's cities on the harbour's landmass, less their garrisons
                int land     = pathSystem.GetLandmass(harbour.HarbourTile);
                int soldiers = 0;
                for (int j = 0; j < cities.Count; j++)
                {
                    var c = cities[j];
                    if (c.IsDestroyed || c.CivId != Civ.Id || pathSystem.GetLandmass(c.Tile) != land) continue;
                    soldiers += c.Occupied[(int)CitizenJob.Soldier];
                }
                int army   = soldiers - Mathf.CeilToInt(soldiers * settings.ArmyGarrisonShare);
                int needed = Mathf.Min(settings.MaxBoatsPerHarbour,
                                       Mathf.CeilToInt((float)army / Mathf.Max(1, settings.BoatCapacity)));
                if (boatSystem.CountBoats(harbour) < needed && boatSystem.TryQueueBoat(harbour) != null) return true;
            }
            return false; // the fleet for this war is ready; nothing to do this turn
        }
        return false;
    }

    // One step toward a colony: launch one, or get a boat ready, or build a harbour.
    private bool ColonyAction(int tickCount, WorldMap worldMap, GameSettings settings,
                              CitySystem citySystem, BoatSystem boatSystem, PathSystem pathSystem)
    {
        // At most MaxColonyVoyages settler boats loading or at sea at once
        if (boatSystem.CountColonyVoyages(Civ.Id) >= settings.MaxColonyVoyages) return false;

        var port = NavalStrategy.PickPort(Civ, citySystem, boatSystem, settings.ColonistMin);
        if (port != null)
        {
            // A boat of this harbour that's busy (building, boarding, at sea): wait for it, and
            // skip the site search until a boat is free
            var boat = boatSystem.FindDockedBoat(port);
            if (boat == null && boatSystem.CountBoats(port) > 0) return false;

            if (NavalStrategy.PickColonySite(pathSystem.GetLandmass(port.HarbourTile),
                                             pathSystem.GetSeaBody(port.DockTile), port.DockTile,
                                             worldMap, pathSystem, citySystem, settings, out var site))
            {
                // No boat at all yet: build one (false = can't afford it yet)
                if (boat == null) return boatSystem.TryQueueBoat(port) != null;

                if (boatSystem.TryLaunchColony(port, site)) return true;
                // Not enough residents free to sail right now (soldiers, orders, boarding)
                _nextColonySearchTick = tickCount + ColonyRetryTicks;
                return false;
            }
            // This harbour's sea leads nowhere useful: try a harbour in another city below
        }

        // Check the money before the search, so a kingdom saving up doesn't rescan every turn
        if (Civ.Resources[ResourceType.Production] < settings.HarbourProductionCost) return false;

        var city = NavalStrategy.PickHarbourCity(Civ, settings.ColonistMin, worldMap, pathSystem,
                                                 citySystem, boatSystem, settings);
        if (city == null)
        {
            _nextColonySearchTick = tickCount + ColonyRetryTicks; // nowhere to sail to from anywhere
            return false;
        }
        return boatSystem.TryBuildHarbour(city);
    }

    // Queues a boat at the first harbour of the kingdom with fewer than FleetSizePerHarbour.
    private bool TopUpFleet(GameSettings settings, CitySystem citySystem, BoatSystem boatSystem)
    {
        // Cheap early out before looping over the cities
        if (Civ.Resources[ResourceType.Production] < settings.BoatProductionCost) return false;

        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != Civ.Id || !boatSystem.IsHarbourUsable(city)) continue;
            if (boatSystem.CountBoats(city) >= settings.FleetSizePerHarbour) continue;
            if (boatSystem.TryQueueBoat(city) != null) return true;
        }
        return false;
    }
}

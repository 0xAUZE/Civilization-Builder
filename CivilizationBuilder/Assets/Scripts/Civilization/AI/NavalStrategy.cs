using System.Collections.Generic;
using UnityEngine;

// Decides when, from where and to where a kingdom sends settlers over the sea. Called by CivAI,
// and by BoatSystem to re-check a site when a colony boat arrives. No state of its own: purely
// search and scoring functions, in the same style as ExpansionStrategy and RelocationStrategy.
public static class NavalStrategy
{
    // Score lost per tile of straight-line distance between the port's dock and a colony site.
    // A free tile scores 2.7 (desert) to 5.2 (plains) with ExpansionStrategy.TileScore, and a
    // site needs at least ColonySiteMinFreeTiles of them, so sites score roughly 20–130. At 0.5,
    // a site 20 tiles further away gives up 10 points, about two extra plains tiles: land quality
    // decides, and distance breaks near-ties and keeps voyages short.
    private const float DistanceWeight = 0.5f;

    // Scratch list for PickHarbourCity, kept as a field so repeated searches don't allocate.
    // A static field is safe here because the whole simulation runs on Unity's main thread.
    private static readonly List<City> _candidates = new();

    // Crowded = no unclaimed land left to expand into, or only poor land (the best candidate
    // scores below ColonyPoorLandScore, which with the current terrain means only desert).
    public static bool IsCrowded(bool hasExpansionTarget, float bestExpansionScore, GameSettings settings) =>
        !hasExpansionTarget || bestExpansionScore < settings.ColonyPoorLandScore;

    // Enough people for one more city: the same rule CitySystem uses to found a city on land
    public static bool HasPeopleForCity(Civilization civ, CitySystem citySystem, GameSettings settings) =>
        civ.Population >= settings.CityMinPopulation * citySystem.CountCities(civ.Id);

    // The kingdom's most populous city with a working harbour and at least minResidents people
    // (a party is drawn from its residents). Null if there is none.
    public static City PickPort(Civilization civ, CitySystem citySystem, BoatSystem boatSystem, int minResidents)
    {
        City best   = null;
        var  cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++) // index loop: foreach over an IReadOnlyList allocates
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != civ.Id || city.Population < minResidents) continue;
            if (!boatSystem.IsHarbourUsable(city)) continue;
            if (best == null || city.Population > best.Population) best = city;
        }
        return best;
    }

    // The city to build a harbour in: the most populous city of the kingdom with no working
    // harbour, at least minResidents people, a harbour site (BoatSystem.FindHarbourSite), and a
    // colony site reachable from that harbour's sea. The last test means the AI never pays for a
    // harbour that leads nowhere. Null if no city qualifies.
    public static City PickHarbourCity(Civilization civ, int minResidents, WorldMap worldMap,
                                       PathSystem pathSystem, CitySystem citySystem,
                                       BoatSystem boatSystem, GameSettings settings)
    {
        _candidates.Clear();
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != civ.Id || city.Population < minResidents) continue;
            if (boatSystem.IsHarbourUsable(city)) continue; // PickPort already looked at these
            _candidates.Add(city);
        }

        // Most populous first. The lambda (a => b) is the comparison: b before a when b is bigger.
        _candidates.Sort((a, b) => b.Population.CompareTo(a.Population));

        for (int i = 0; i < _candidates.Count; i++)
        {
            var city = _candidates[i];
            if (!boatSystem.FindHarbourSite(city, out var spot)) continue;
            // The colony must be on another landmass than this harbour's, on the harbour's sea
            if (PickColonySite(spot.Landmass, spot.SeaBody, spot.Dock,
                               worldMap, pathSystem, citySystem, settings, out _))
                return city;
        }
        return null;
    }

    // Wartime counterpart of PickHarbourCity: the most populous city of the kingdom with no
    // working harbour whose harbour site's sea touches a landmass holding a living city of
    // enemyId, so an army could be shipped there. Null if no city qualifies.
    public static City PickWarHarbourCity(Civilization civ, int enemyId, CitySystem citySystem,
                                          BoatSystem boatSystem, PathSystem pathSystem)
    {
        _candidates.Clear();
        var cities = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (city.IsDestroyed || city.CivId != civ.Id || boatSystem.IsHarbourUsable(city)) continue;
            _candidates.Add(city);
        }
        _candidates.Sort((a, b) => b.Population.CompareTo(a.Population)); // most populous first

        for (int i = 0; i < _candidates.Count; i++)
        {
            var city = _candidates[i];
            if (!boatSystem.FindHarbourSite(city, out var spot)) continue;
            for (int j = 0; j < cities.Count; j++)
            {
                var enemy = cities[j];
                if (enemy.IsDestroyed || enemy.CivId != enemyId) continue;
                if (boatSystem.SeaTouchesLandmass(spot.SeaBody, pathSystem.GetLandmass(enemy.Tile))) return city;
            }
        }
        return null;
    }

    // The best place to land settlers: a coast spot on the given sea body, on any landmass
    // except excludeLandmass (the port's own), that passes IsColonySiteValid. Scored by the
    // free land around it minus DistanceWeight × the straight-line distance from `from` (the
    // port's dock, or the boat's position when re-picking). Scans every coast spot: it only
    // runs when a kingdom is crowded and ready to sail, or when a colony boat must re-pick.
    public static bool PickColonySite(int excludeLandmass, int seaBody, Vector2Int from,
                                      WorldMap worldMap, PathSystem pathSystem, CitySystem citySystem,
                                      GameSettings settings, out CoastSpot site)
    {
        site = default;
        if (seaBody < 0) return false;

        bool  found     = false;
        float bestScore = float.MinValue;
        var   spots     = pathSystem.CoastSpots;
        for (int i = 0; i < spots.Count; i++)
        {
            var s = spots[i];
            if (s.SeaBody != seaBody || s.Landmass == excludeLandmass) continue; // cheap tests first
            if (!EvaluateSite(s, worldMap, pathSystem, citySystem, settings, out float landScore)) continue;

            float score = landScore - DistanceWeight * Vector2Int.Distance(from, s.Dock);
            if (score <= bestScore) continue; // strict: a tie keeps the spot found first
            bestScore = score;
            site      = s;
            found     = true;
        }
        return found;
    }

    // Is this still a place a colony can be founded? BoatSystem asks on arrival, because the
    // site may have been claimed, or a city founded near it, while the boat was at sea.
    public static bool IsColonySiteValid(CoastSpot site, WorldMap worldMap, PathSystem pathSystem,
                                         CitySystem citySystem, GameSettings settings) =>
        EvaluateSite(site, worldMap, pathSystem, citySystem, settings, out _);

    // The three site rules, plus the land score of the free tiles:
    //   1. the landing (coast) tile is unowned;
    //   2. it is at least ColonySiteMinCityDistance (straight line) from every living city of
    //      every kingdom;
    //   3. at least ColonySiteMinFreeTiles unowned, walkable land tiles on the site's own
    //      landmass lie within ColonySiteRadius (a square around the landing tile).
    private static bool EvaluateSite(CoastSpot site, WorldMap worldMap, PathSystem pathSystem,
                                     CitySystem citySystem, GameSettings settings, out float landScore)
    {
        landScore = 0f;

        var coast = worldMap.GetTile(site.Coast);
        if (coast == null || coast.OwnerCivId != -1) return false;

        // Squared distances, so no square root per city
        float minDist = settings.ColonySiteMinCityDistance;
        float minSqr  = minDist * minDist;
        var   cities  = citySystem.Cities;
        for (int i = 0; i < cities.Count; i++)
        {
            var city = cities[i];
            if (!city.IsDestroyed && (city.Tile - site.Coast).sqrMagnitude < minSqr) return false;
        }

        int r    = settings.ColonySiteRadius;
        int free = 0;
        for (int dy = -r; dy <= r; dy++)
        for (int dx = -r; dx <= r; dx++)
        {
            var p = new Vector2Int(site.Coast.x + dx, site.Coast.y + dy);
            var t = worldMap.GetTile(p); // null off-map
            if (t == null || t.Data == null || !t.Data.IsLand || !t.Data.IsPassable || t.OwnerCivId != -1) continue;
            // Only land the colony could walk to: same landmass as the landing tile
            if (pathSystem.GetLandmass(p) != site.Landmass) continue;
            free++;
            landScore += ExpansionStrategy.TileScore(t.Data);
        }
        return free >= settings.ColonySiteMinFreeTiles;
    }
}

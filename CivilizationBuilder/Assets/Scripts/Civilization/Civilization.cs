using System.Collections.Generic;
using UnityEngine;

// Plain C# class (not MonoBehaviour) — owned and managed by CivilizationManager.
public class Civilization
{
    public int Id { get; }
    public string Name { get; }
    public Color Color { get; }
    // `private set` = readable everywhere, writable only inside this class (via MoveCapital)
    public Vector2Int Capital { get; private set; }

    public HashSet<Vector2Int> Territory { get; } = new();
    // Phase 4 changes the key type from enum to ScriptableObject ResourceType asset
    public Dictionary<ResourceType, float> Resources { get; } = new();

    public EraDefinition CurrentEra { get; set; } // assigned by EraSystem.Initialize()

    private int _population;
    public int Population
    {
        get => _population;
        set
        {
            _population = value;
            if (_population > PeakPopulation) PeakPopulation = _population;
        }
    }
    public int PeakPopulation { get; private set; }
    public bool IsCollapsed { get; private set; }

    public float Happiness { get; set; } = 50f;
    public float Corruption { get; set; } = 0f;
    // Level (0–100) Corruption drifts toward each tick (ResourceSystem). Set by CitizenManager
    // from the current ruler's greed whenever a new ruler is crowned.
    public float CorruptionTarget { get; set; }
    // Soldiers + StrengthPerCity × living cities. Written by CitySystem once per loyalty sweep.
    public float MilitaryStrength { get; set; } = 0f;

    // Written by ResourceSystem each tick — used by CitizenManager, CitySystem and UI
    public int   FamineTicks     { get; set; }
    public float GrowthBuffer    { get; set; } // fractional population accumulator

    // Multiplicative food yield modifier — 1f normally; lowered by Famine disasters, raised by god powers
    public float FoodModifier { get; set; } = 1f;

    // Per-tick income rates, cached here so UI and god powers don't recalculate
    public float FoodProduction   { get; set; } // gross food grown this tick (after staffing and FoodModifier)
    public float FoodUpkeep       { get; set; } // food eaten this tick (Population × FoodPerCitizen)
    public float FoodIncome       { get; set; } // NET food: FoodProduction − FoodUpkeep; negative = starving
    public float GoldIncome       { get; set; }
    public float ProductionIncome { get; set; }
    public float ScienceIncome    { get; set; }

    // ── Workforce (written by CitySystem each sweep; indexed by (int)CitizenJob) ──
    // How fully each job's capacity is staffed across the kingdom, 0–1. Starts at 1 so a
    // brand-new kingdom earns full yields until its first job census. ResourceSystem scales
    // income by it; the Soldier and None entries are unused.
    public float[] JobStaffing { get; } = { 1f, 1f, 1f, 1f, 1f, 1f };
    // Citizens currently in each job; JobCounts[(int)CitizenJob.None] = unemployed
    public int[]   JobCounts   { get; } = new int[CitizenJobs.Count];

    public CivAI AI { get; }

    public Civilization(int id, string name, Color color, Vector2Int capital, int startingPopulation)
    {
        Id         = id;
        Name       = name;
        Color      = color;
        Capital    = capital;
        Population = startingPopulation;

        // Pre-populate every resource key so callers never need to check ContainsKey
        foreach (ResourceType rt in System.Enum.GetValues(typeof(ResourceType)))
            Resources[rt] = 0f;

        AI = new CivAI(this);
    }

    public HashSet<int> AtWarWith { get; } = new();

    public void DeclareWar(int enemyCivId) => AtWarWith.Add(enemyCivId);
    public void EndWar(int enemyCivId)     => AtWarWith.Remove(enemyCivId);
    public void ClaimTile(Vector2Int pos)  => Territory.Add(pos);
    public void LoseTile(Vector2Int pos)   => Territory.Remove(pos);

    // Pays `amount` of a resource if the kingdom has that much, otherwise changes nothing.
    // Returns whether it paid. Harbours and boats are bought with this (Production).
    public bool TrySpend(ResourceType type, float amount)
    {
        if (amount < 0f) return false; // a negative cost would be income; refuse it
        if (!Resources.TryGetValue(type, out float have) || have < amount) return false;
        Resources[type] = have - amount;
        return true;
    }

    // Called by CivilizationManager.RelocateCiv (a mountain kingdom moves to lower ground) and
    // CitySystem.CaptureCity (a captured capital's throne moves to another city)
    public void MoveCapital(Vector2Int newCapital) => Capital = newCapital;

    public void Collapse()
    {
        IsCollapsed = true;
        Territory.Clear(); // CollapseSystem has already reverted WorldMap ownership for each tile
    }
}

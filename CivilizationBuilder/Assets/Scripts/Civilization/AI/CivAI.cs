using System.Collections.Generic;
using UnityEngine;

// Drives per-tick AI decisions for one civilization.
// Tick() is called by CivilizationManager in a staggered pattern so civs don't
// all process on the same tick — spreads CPU cost and makes expansion feel organic.
public class CivAI
{
    public Civilization Civ { get; }

    // Set once CivTrappedEvent has been published, so the log isn't spammed every AI tick
    private bool _trappedReported;

    public CivAI(Civilization civ) { Civ = civ; }

    public void Tick(int tickCount, WorldMap worldMap, CivilizationManager civManager,
                     CollapseSystem collapseSystem, GameSettings settings,
                     CitizenManager citizenManager)
    {
        // 0. Relocate — a kingdom founded on a foodless mountain moves down to lower ground.
        // Checked before Stabilize: a stranded civ is starving, so it would never get past it.
        if (RelocationStrategy.IsStranded(Civ, worldMap))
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

        // 1. Stabilize — starvation overrides all other priorities
        if (Civ.FoodIncome < 0f) return;

        // 2. War actions — attack current enemies; war consumes the full tick budget
        if (Civ.AtWarWith.Count > 0)
        {
            ExecuteWarActions(worldMap, civManager, collapseSystem);
            return;
        }

        // 3. Expand into unclaimed land
        var expansionTarget = ExpansionStrategy.BestTarget(Civ, worldMap);
        if (expansionTarget.HasValue)
        {
            worldMap.SetOwner(expansionTarget.Value, Civ.Id);
            Civ.ClaimTile(expansionTarget.Value);
            EventBus.Publish(new CivExpandedEvent(Civ.Id, expansionTarget.Value));
            return; // used the action — skip war evaluation this tick
        }

        // 4. Declare war if expansion is impossible and a weak neighbor exists.
        // Aggressive leaders (TraitAggression → 1) lower the required strength ratio;
        // peaceful leaders (TraitAggression → 0) raise it. Neutral leader (0.5) = base ratio.
        var   leader         = citizenManager?.GetLeader(Civ.Id);
        float leaderAgg      = leader?.TraitAggression ?? 0.5f;
        float effectiveRatio = settings.WarDeclarationRatio * (1.5f - leaderAgg);

        var warTarget = DiplomacyStrategy.EvaluateWarDeclaration(
            Civ, civManager.AllCivs, worldMap, effectiveRatio);
        if (warTarget != null)
        {
            Civ.DeclareWar(warTarget.Id);
            warTarget.DeclareWar(Civ.Id); // war is always mutual
            EventBus.Publish(new WarDeclaredEvent(Civ.Id, warTarget.Id));
        }
    }

    // ── War execution ─────────────────────────────────────────────────────────

    private void ExecuteWarActions(WorldMap worldMap, CivilizationManager civManager,
                                   CollapseSystem collapseSystem)
    {
        // Snapshot the set — EndWar() modifies AtWarWith during iteration
        foreach (var enemyId in new List<int>(Civ.AtWarWith))
        {
            var enemy = civManager.GetCiv(enemyId);
            if (enemy == null || enemy.IsCollapsed)
            {
                Civ.EndWar(enemyId);
                continue;
            }
            AttackEnemy(enemy, worldMap, collapseSystem);
        }
    }

    private void AttackEnemy(Civilization enemy, WorldMap worldMap, CollapseSystem collapseSystem)
    {
        var target = DiplomacyStrategy.PickAttackTarget(Civ, enemy, worldMap);
        if (!target.HasValue) return;

        // Win probability scales with military advantage, clamped so neither side is ever hopeless
        float ratio     = Civ.MilitaryStrength / Mathf.Max(1f, enemy.MilitaryStrength);
        float winChance = Mathf.Clamp(ratio / (ratio + 1f), 0.1f, 0.9f);
        if (Random.value >= winChance) return; // defender held the line

        // Transfer the tile
        worldMap.SetOwner(target.Value, Civ.Id);
        enemy.LoseTile(target.Value);
        Civ.ClaimTile(target.Value);
        EventBus.Publish(new CivExpandedEvent(Civ.Id, target.Value));

        // Capital captured → conquest collapse
        if (target.Value == enemy.Capital)
        {
            collapseSystem.TriggerCollapse(enemy, "conquest");
            Civ.EndWar(enemy.Id);
            EventBus.Publish(new WarEndedEvent(Civ.Id, enemy.Id));
        }
    }
}

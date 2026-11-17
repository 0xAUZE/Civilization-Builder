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
                     WarSystem warSystem, GameSettings settings,
                     CitizenManager citizenManager)
    {
        // 0. Relocate — a kingdom founded on a foodless mountain moves down to lower ground.
        // Checked first: moving is a stranded civ's only real fix, so it beats war and expansion.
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

        // No "stop when starving" step: a hungry kingdom keeps expanding to reach more farmland.

        // A kingdom at war still takes its normal turn: the fighting is done by its armies
        // (WarSystem), not here. It won't open a second war, because EvaluateWarDeclaration
        // refuses while the kingdom is already at war.

        // 1. Expand into unclaimed land
        var expansionTarget = ExpansionStrategy.BestTarget(Civ, worldMap);
        if (expansionTarget.HasValue)
        {
            worldMap.SetOwner(expansionTarget.Value, Civ.Id);
            Civ.ClaimTile(expansionTarget.Value);
            EventBus.Publish(new CivExpandedEvent(Civ.Id, expansionTarget.Value));
            return; // used the action — skip war evaluation this tick
        }

        // 2. Declare war if expansion is impossible and a weak neighbor exists.
        // No WarSystem (unwired scene) → no wars at all; CivilizationManager logged that once.
        if (warSystem == null) return;

        // Aggressive leaders (TraitAggression → 1) lower the required strength ratio;
        // peaceful leaders (TraitAggression → 0) raise it. Neutral leader (0.5) = base ratio.
        var   leader         = citizenManager?.GetLeader(Civ.Id);
        float leaderAgg      = leader?.TraitAggression ?? 0.5f;
        float effectiveRatio = settings.WarDeclarationRatio * (1.5f - leaderAgg);

        var warTarget = DiplomacyStrategy.EvaluateWarDeclaration(
            Civ, civManager.AllCivs, worldMap, effectiveRatio, warSystem);
        // WarSystem sets AtWarWith on both sides and publishes WarDeclaredEvent
        if (warTarget != null) warSystem.DeclareWar(Civ, warTarget);
    }
}

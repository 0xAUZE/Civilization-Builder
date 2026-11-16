# CivilizationBuilder — Resume Guide

> Pick up a session by saying: "Read resume.md and continue."

---

## Current State (2026-11-16)

**All original phases (1–10) are complete, and the scene matches the code.** Scene wiring was finished and verified in Play mode; `Docs/scene-wiring-checklist.md` is now a historical record.

Post-MVP features in and working: camera pan/zoom/hover, citizen placement (no auto-spawn), unified UI theme + factory, bottom dock bar, physical citizens drawn as dots, cities / princes / loyalty / secession, citizen jobs, mountain relocation, population food upkeep, and ruler-driven corruption with kings and princes who die of old age.

**Nothing is outstanding.** Open balance questions are listed under "Known balance notes".

---

## What exists

| System | File | Notes |
|---|---|---|
| Game loop | `Core/GameManager.cs` | |
| Tick engine | `Core/TickSystem.cs` | SetSpeed / Pause / Resume |
| Global constants | `Core/GameSettings.cs` | Tune on the asset, not in code |
| Event pub/sub | `Events/EventBus.cs`, `Events/GameEvents.cs` | Event list below |
| World | `World/` — `WorldMap`, `WorldGenerator`, `WorldRenderer`, `TileInfo`, `TerrainData` | Terrain + territory overlay |
| Camera pan/zoom/hover | `World/WorldMapController.cs` | Update-driven, not tick |
| Civ data + lifecycle | `Civilization/Civilization.cs`, `CivilizationManager.cs` | Player-spawned only; also `SpawnSecessionCiv`, `RelocateCiv` |
| AI | `Civilization/AI/` — `CivAI`, `ExpansionStrategy`, `DiplomacyStrategy`, `RelocationStrategy` | Order: relocate → war → expand → declare war |
| Resources | `Resources/ResourceSystem.cs` | Yields × job staffing − food upkeep |
| Eras | `Eras/EraSystem.cs`, `EraDefinition.cs` | Stone Age, Bronze Age assets |
| Collapse | `Collapse/CollapseSystem.cs` | Extinction + conquest only |
| Disasters | `Collapse/DisasterSystem.cs` | Famine / Plague / Flood |
| Citizens | `Agents/` — `Citizen`, `Notable`, `CitizenJob`, `CitizenManager`, `CitizenRenderer` | Movement per tick; jobs + loyalty per sweep |
| Cities | `Cities/` — `City`, `CitySystem`, `CityRenderer` | Founding, districts, job board, loyalty, secession |
| God powers | `GodPowers/GodPowerSystem.cs`, `GodPowerDefinition.cs` | 6 free powers; Spark Rebellion → `CitySystem.ForceSecession` |
| Map input | `GodPowers/MapInputHandler.cs`, `CivPlacementController.cs` | Placement mode owns left-clicks while active |
| UI | `UI/` — `DockController`, `GodPowerUI`, `CivInfoPanel`, `EventLogUI`, `WorldOverviewUI`, `CivPlacementUI`, `UITheme`, `UIFactory` | Dock positions and shows/hides the five panels |

### Events in GameEvents.cs

`TickEvent`, `CivExpandedEvent`, `CivTileLostEvent`, `CivRelocatedEvent`, `CivTrappedEvent`, `WarDeclaredEvent`, `WarEndedEvent`, `CivCollapsedEvent`, `EraAdvancedEvent`, `DisasterEvent`, `RebellionEvent`, `CityFoundedEvent`, `CitySecededEvent`, `CityLostEvent`, `ResourcesTickedEvent`, `CitizenPromotedEvent`, `LeaderDiedEvent`, `PrinceDiedEvent`, `CitizenFeudEvent`, `CitizenConvertedEvent`, `CitizenMigratedEvent`, `PlacementModeChangedEvent`, `CivSelectedEvent`, `NewCivSpawnedEvent`, `GodPowerUsedEvent`

---

## Scene layout (`Assets/Scenes/GameManager.unity`)

```
GameManager         — GameManager + TickSystem
Grid
 ├─ Tilemap          — terrain (Order 0)
 ├─ TerritoryTilemap — civ color overlay (Order 1)
 └─ HoverOverlay     — hover highlight (Order 2)
WorldSystem         — WorldMap, WorldGenerator, WorldRenderer, CivilizationManager,
                      CitizenManager, CitySystem, ResourceSystem, EraSystem,
                      CollapseSystem, DisasterSystem, GodPowerSystem,
                      MapInputHandler, CivPlacementController
WorldMapController  — standalone
CitizenRenderer     — standalone (sorting order 3)
CityRenderer        — standalone (markers at sorting order 4)
Canvas
 ├─ GodPowerUI, EventLogUI, CivInfoPanel, WorldOverview, CivPlacementUI
 └─ Dock             — DockController
```

---

## Key architecture decisions

- **No auto-spawn**: the world starts empty. The player toggles placement mode in CivPlacementUI and clicks land tiles. A kingdom forms on the first click in an area; clicks within `GameSettings.PlacementRadius` of its capital add citizens. The founding citizen becomes leader.
- **Collapse rules**: only **extinction** (zero citizens — `CollapseSystem.CheckExtinction`) or **conquest** (capital captured — `CivAI.AttackEnemy`).
- **Population authority**: `CitizenManager` owns `civ.Population`. ResourceSystem writes `GrowthBuffer`; CitizenManager flushes it into births and applies starvation deaths.
- **God powers are free**: no energy, no cooldowns. `CanActivate` only requires a living selected civ.
- **Click routing**: `MapInputHandler` and `CivPlacementController` both subscribe to `PlacementModeChangedEvent`; placement owns all left-clicks while active.
- **WorldMap.SetOwner() approved callers**: WorldGenerator, CivilizationManager, CivAI, CollapseSystem, DisasterSystem, GodPowerSystem.
- **Dock owns panel visibility and position**: hides panels via **CanvasGroup**, never `SetActive(false)`, so each panel's `Awake()` subscriptions always run.
- **Null-theme fallback**: every theme consumer calls `UITheme.OrDefault(theme)`; an unassigned slot logs a warning and uses built-in dark-stone defaults.
- **Random civ names**: `CivilizationManager.GenerateCivName()`; the next name is pre-rolled so the placement preview matches the actual spawn.

---

## Feature notes

**Physical population:** every citizen has a map position and is drawn as a dot.
- `Citizen` has `PosX/PosY` (latest tick) and `PrevX/PrevY` (one tick earlier); `TileX/TileY` is the tile containing Pos.
- `CitizenManager.MoveCitizen` runs for every living citizen each tick: a `CitizenMoveChance` roll to step onto an adjacent tile their own civ owns; Migrating citizens step toward the capital; citizens on land their civ no longer owns jump to the nearest owned tile.
- `CitizenRenderer` rebuilds one mesh per frame in `LateUpdate`, interpolating Prev → Pos by `TickSystem.TickProgress`. To use real art, replace `BuildDotTexture()`.

**Cities, princes, loyalty, secession:**
- **Cities** (`CitySystem`): the capital is the first city. When the AI claims a tile at least `CityFoundingDistance` from every city, and population ≥ `CityMinPopulation` × city count, the nearest citizen founds a city and becomes its **prince** (`TraitAmbition` / `TraitFealty`). Each owned tile is administered by the nearest city (`TileInfo.CityId`; read through `CitySystem.GetCityAt`).
- **Loyalty**: `Citizen.Loyalty` (0–100) drifts up to `LoyaltyDriftPerSweep` per sweep toward the city's target. `CitySystem.ComputeLoyaltyTarget` = `LoyaltyBase` − corruption − famine − war − distance from capital ± prince; capitals get a bonus. Bless Harvest raises loyalty; Call Drought and Smite lower it.
- **Secession**: a non-capital city below `SecessionLoyaltyThreshold` for `SecessionUnrestSweeps` sweeps, whose prince has ambition > fealty, secedes as a new civ (`CivilizationManager.SpawnSecessionCiv`) with the prince as king. Residents with loyalty < 40 defect; the rest walk home. Parent corruption is halved.

**Jobs:**
- **Job board** (`CitySystem`): once per sweep each city totals its district's yields into capacity per job (yield × `WorkersPerYieldPoint`), calls up soldiers first, then shares the rest across Farmer / Labourer / Merchant / Scholar (farmers weighted ×2, ×4 when hungry).
- **Taking jobs** (`CitySystem.ReviewJob`): keep the job if still wanted, get laid off if over-subscribed, otherwise take the opening most short of hands.
- **Economy** (`ResourceSystem`): each yield × lerp(`UnstaffedYieldShare`, 1, staffing). Military strength = tiles + soldiers × `StrengthPerSoldier`.
- Unemployed citizens' loyalty target is lowered by `UnemployedLoyaltyPenalty`.

**Mountain relocation:**
- Trigger (`RelocationStrategy.IsStranded`): capital tile is impassable and no owned tile has food.
- Search (`FindSite`): breadth-first over same-island land, up to `RelocationSearchRadius` steps, for the nearest unclaimed passable food tile.
- Move (`CivilizationManager.RelocateCiv`): the order of steps matters; see the comment there.
- No site → `CivTrappedEvent` once; the kingdom stays and starves. **Verified in Play mode 2026-11-15**: event fired once, the kingdom died of extinction, console clean.

**Food upkeep (added 2026-11-15):**
- Each citizen eats `FoodPerCitizen` (0.1) per tick. `Civilization.FoodIncome` is now **net** (`FoodProduction` − `FoodUpkeep`) and can be negative.
- Surplus feeds `GrowthBuffer`; a deficit counts `FamineTicks`. Past `FamineTolerance`, `StarvationDeathShare` (0.1) of the citizens the land cannot feed die each tick, minimum one.
- The AI's "do nothing while starving" step is gone — a hungry kingdom keeps expanding.
- The Civ panel shows net food with the grown / eaten breakdown.
- The food bank (`Resources[Food]`) is clamped at zero and does not buffer famine.

**Rulers, old age and corruption (added 2026-11-16):** corruption comes from the king, not from territory or gold.
- Every notable has `TraitGreed` (0–1, from the citizen seed). When a king is crowned, `Civilization.CorruptionTarget` = greed × 100 (`CitizenManager.CrownLeader`, the one place a ruler is recorded).
- `ResourceSystem` moves `Corruption` toward the target by `CorruptionDriftPerTick` (0.2) each tick, so it falls as well as rises.
- Kings and princes get a `Notable.DeathTick` = tick crowned + `RulerLifespanMin`–`RulerLifespanMax` (400–1,200). `CitizenManager.AgeRulers` kills them when it passes. A prince who secedes and becomes king keeps his date.
- A king's death (old age, Smite or Plague) runs `TriggerSuccession`: a **random** living citizen is crowned, loyalty is pulled halfway to 50, and corruption is multiplied by `SuccessionCorruptionKeep` (0.5).
- A dead prince is replaced at the next loyalty sweep by the existing check in `CitySystem.CompleteLoyaltySweep`. `PrinceDiedEvent` is published for old-age deaths only.
- The Civ panel shows the king's character (just / worldly / greedy) and corruption as `now → target`.

---

## Known balance notes

- **Upkeep test (2 one-citizen kingdoms, 1,000 ticks):** both started food-positive; world population levelled near 4,500 instead of hitting the 10,000 cap; unemployment sat at 1–7%.
- **Famine disasters now kill.** One kingdom at carrying capacity fell from 605 to 339 during a single famine (food × 0.3). Soften with `StarvationDeathShare`, `DisasterFoodModifier` or `FamineTolerance`.
- **Ruler-driven corruption test (2 one-citizen kingdoms, 1,900 ticks):** corruption ranged from 7 to the 70s following each king's greed; one secession (tick 1,540, under a king with greed 0.98), against 13 kingdoms by tick 750 under the old formula. This is on the stable side of "occasional".
- **Plague ends most reigns, not old age.** In a 3-kingdom, 880-tick run, 7 kings died of Plague and 1 of old age; most reigns lasted 150–350 ticks. Each Plague therefore also halves corruption and shakes loyalty. Levers: `DisasterChancePerTick`, or the 35% Plague weight in `DisasterSystem`.
- **Tiny secession kingdoms flicker in and out of famine** as their few farmers change jobs.
- `KillOneCitizen` scans the whole citizen array per death and always takes the lowest slot; heavy famines call it many times per tick. Fine at current scale; batch it if it shows in the profiler.
- Dead notables stay in `CitizenManager._notables` and `AgeRulers` scans the whole list each tick; with aging the list grows faster (50 entries after 1,900 ticks). Prune it if games run very long.
- The post-secession corruption halving in `CitySystem` now recovers within a few hundred ticks, since corruption drifts back to the king's level.

---

## Testing through Unity MCP

- Server: `UnityMCP`, local scope, http://127.0.0.1:8080/mcp. Start Claude Code from the repo root with the Editor open and the bridge running.
- Play mode does not advance while the Editor is unfocused; set `Application.runInBackground = true` at runtime first.
- To test with altered settings without touching the asset, swap a system's private `settings` field for an `Instantiate`d clone via reflection.

---

## Reference files

- Architecture overview: `CLAUDE.md`
- Lessons learned: `Docs/lessons-learned.md`
- Scene wiring history: `Docs/scene-wiring-checklist.md` and the four `Docs/scene-wiring-*.md` background docs
- Original design doc: `C:\Users\Drew's PC\.claude\plans\new-project-idea-idle-elegant-pretzel.md`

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
| Pathfinding | `Pathfinding/PathSystem.cs` | Route maps per destination; terrain move costs; landmass labels |
| Camera pan/zoom/hover | `World/WorldMapController.cs` | Update-driven, not tick |
| Civ data + lifecycle | `Civilization/Civilization.cs`, `CivilizationManager.cs` | Player-spawned only; also `SpawnSecessionCiv`, `RelocateCiv` |
| AI | `Civilization/AI/` — `CivAI`, `ExpansionStrategy`, `DiplomacyStrategy`, `RelocationStrategy` | Order: relocate → war → expand → declare war |
| Resources | `Resources/ResourceSystem.cs` | Yields × job staffing − food upkeep |
| Eras | `Eras/EraSystem.cs`, `EraDefinition.cs` | Stone Age, Bronze Age assets |
| Collapse | `Collapse/CollapseSystem.cs` | Extinction + conquest only |
| Disasters | `Collapse/DisasterSystem.cs` | Famine / Plague / Flood, weighted in `GameSettings`; Plague kills a share of citizens and sometimes the ruler |
| Citizens | `Agents/` — `Citizen`, `Notable`, `CitizenJob`, `CitizenManager`, `CitizenRenderer` | Movement per tick; jobs + loyalty per sweep |
| Cities | `Cities/` — `City`, `CitySystem`, `CityRenderer` | Founding, districts, job board, loyalty, secession |
| God powers | `GodPowers/GodPowerSystem.cs`, `GodPowerDefinition.cs` | 6 free powers; Spark Rebellion → `CitySystem.ForceSecession` |
| Map input | `GodPowers/MapInputHandler.cs`, `CivPlacementController.cs` | Placement mode owns left-clicks while active |
| UI | `UI/` — `DockController`, `GodPowerUI`, `CivInfoPanel`, `EventLogUI`, `WorldOverviewUI`, `CivPlacementUI`, `UITheme`, `UIFactory` | Dock positions and shows/hides the five panels |

### Events in GameEvents.cs

`TickEvent`, `CivExpandedEvent`, `CivTileLostEvent`, `CivRelocatedEvent`, `CivTrappedEvent`, `WarDeclaredEvent`, `WarEndedEvent`, `CivCollapsedEvent`, `EraAdvancedEvent`, `DisasterEvent`, `RebellionEvent`, `CityFoundedEvent`, `CitySecededEvent`, `CityJoinedRebellionEvent`, `CityLostEvent`, `ResourcesTickedEvent`, `CitizenPromotedEvent`, `LeaderDiedEvent`, `PrinceDiedEvent`, `CitizenFeudEvent`, `CitizenConvertedEvent`, `CitizenMigratedEvent`, `PlacementModeChangedEvent`, `CivSelectedEvent`, `NewCivSpawnedEvent`, `GodPowerUsedEvent`

---

## Scene layout (`Assets/Scenes/GameManager.unity`)

```
GameManager         — GameManager + TickSystem
Grid
 ├─ Tilemap          — terrain (Order 0)
 ├─ TerritoryTilemap — civ color overlay (Order 1)
 └─ HoverOverlay     — hover highlight (Order 2)
WorldSystem         — WorldMap, WorldGenerator, WorldRenderer, PathSystem, CivilizationManager,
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
- **Secession**: a non-capital city below `SecessionLoyaltyThreshold` for `SecessionUnrestSweeps` sweeps, whose prince has ambition > fealty, secedes as a new civ (`CivilizationManager.SpawnSecessionCiv`), taking every other restless city with an ambitious prince along; the least greedy rebel prince is king (see "Joint secession" under balance notes). Residents with loyalty < 40 defect; the rest are moved home. Parent corruption is halved.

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

**Pathfinding, Stage 1 of 3 (added 2026-11-16):** citizens route around obstacles across any passable land.
- **`Pathfinding/PathSystem.cs`** (on WorldSystem; `GameManager` initializes it right after world generation). One "route map" (flow field) per destination tile, built on demand with Dijkstra, at most `PathFieldsPerTick` (8) per tick, cached up to `PathFieldCacheSize` (1024, about 5 KB each), least recently used dropped first. Terrain never changes, so a map stays valid forever; call `Initialize()` again if that ever stops being true.
- **Rules:** 8-way, no cutting corners past water or mountains. Walkable = land and passable, whoever owns it. `GetStep(from, dest, out next)` returns Step / Arrived / Unreachable / Pending. Landmass labels (`GetLandmass`, `SameLandmass`) give instant "unreachable" answers; they are not the same as `TileInfo.IslandId`.
- **Terrain cost:** `TerrainData.MoveCost` (plains 1, coast 1, desert 1.5, forest 2). It weights routes and sets how many ticks a step takes (diagonals × 1.4).
- **Citizens** (`CitizenManager.MoveCitizen`): `Citizen` gained `GoalX/GoalY/StepTicks`. `TileX/TileY` switch when a step begins and `Pos` slides there over `StepTicks` ticks; a citizen mid-step makes no decisions. Trips (commute, migrate to capital, walk home from foreign land) use route maps; wandering and at-work shuffling stay on own tiles. With no route (other landmass, mountain) a citizen off own land is still placed on the nearest owned tile; on own land they fall back to the old greedy step.
- **Tests (3 kingdoms, 2,500 ticks, up to 5,300 citizens):** 540 route maps, none evicted, no request ever left waiting; about 1.6 ms per frame in the Editor; 25 tracked commuters all arrived or changed job within 120 ticks; after a forced secession the loyal residents walked home in 5 ticks with no jumps. Not yet tested at the full 10,000 citizens.
- **Stage 2 (armies marching to war) and Stage 3 (crossing water) are designed in outline only**; each needs its own design session.

---

## Known balance notes

- **Upkeep test (2 one-citizen kingdoms, 1,000 ticks):** both started food-positive; world population levelled near 4,500 instead of hitting the 10,000 cap; unemployment sat at 1–7%.
- **Famine disasters now kill.** One kingdom at carrying capacity fell from 605 to 339 during a single famine (food × 0.3). Soften with `StarvationDeathShare`, `DisasterFoodModifier` or `FamineTolerance`.
- **Ruler-driven corruption test (2 one-citizen kingdoms, 1,900 ticks):** corruption ranged from 7 to the 70s following each king's greed; one secession (tick 1,540, under a king with greed 0.98), against 13 kingdoms by tick 750 under the old formula. This is on the stable side of "occasional".
- **Plague redesigned (2026-11-16).** It now kills `PlagueDeathShare` (0.15) of a kingdom's citizens at random (`CitizenManager.KillRandomCitizens`, never the last one) and kills the ruler only with `PlagueKingDeathChance` (0.25). The Famine / Plague / Flood split is three weights in `GameSettings` (40 / 35 / 25). Test run, 2 kingdoms, 1,970 ticks: 6 kings died of old age and 3 of Plague (before: 7 Plague to 1 old age). Forced 40 plagues on one kingdom: death counts exact, 7 king deaths, population 1,185 → 1, never extinct.
- **Secession cascade investigated (2026-11-16, no fix applied yet).** Instrumented run, 3 kingdoms, 4,970 ticks: 18 secessions, 11 of them from the largest kingdom. Famine, unemployment and displaced workers played no part (the earlier famine guess was wrong). What drives it:
  - **Distance dominates.** A city 25+ tiles from the capital starts at 70 − 20 = 50. An average king (corruption ~46, −14) puts it at 36, so any mildly ambitious prince takes it under the threshold of 30.
  - **The parent declares war on the rebel within 1–6 ticks of every secession** (`CivAI` sees a weak neighbour it cannot expand past). War costs every remaining city −8, which tips the next one. This is the feedback loop.
  - **Sibling cities queue up.** Several far cities sit below 30 together; one leaves per sweep (10 ticks). The post-secession corruption halving buys the rest 100–150 ticks, then the next goes.
  - **A loyal prince only delays it.** Cities sat in unrest for 60+ sweeps under a loyal prince and seceded the sweep after he died, because the unrest counter survives the change of prince.
- **Joint secession (added 2026-11-16).** The automatic war on rebels was kept by choice; rebels now unite instead.
  - When a city secedes, every other city of that kingdom in unrest (1+ sweeps) with an ambitious prince leaves with it as **one** kingdom (`CitySystem.Secede` → `GatherRebels`). The rebel prince with the lowest greed is crowned and his city is the capital; the others keep their cities (`CitizenManager.TransferNotable`). Each rebellion forms a new kingdom; later rebels do not join an earlier one.
  - Rebel cities get `City.NewAllegianceBonus` (+30 loyalty target, fading 1 per sweep).
  - A newly appointed prince resets his city's unrest counter.
  - New event `CityJoinedRebellionEvent` for the cities that follow the capital.
  - Test, 3 kingdoms, 5,030 ticks: 10 rebellions (18 before), 3 of them multi-city. Rebel lifespans before conquest: 130, 292, 640, 1,346, 450, 321, 346, 149 ticks; one 4-city rebel kingdom survived 2,550+ ticks and grew to 6 cities. Rebel survival was not measured before the change, so there is no baseline.
  - Forced test: 5 of 6 cities left together, the lowest-greed ambitious prince (0.07) was crowned, the loyal prince's city stayed. The parent fell from 182 to 48 tiles — a full rebellion can gut a kingdom.
  - A rebel kingdom can be non-contiguous. Nothing crashes, but citizens migrating toward a capital in another piece stop at the border, and re-districting after a city is founded or lost can assign tiles to a city in another piece.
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

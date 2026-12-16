# CivilizationBuilder — Resume Guide

> Pick up a session by saying: "Read resume.md and continue."

---

## Current State (2026-12-15)

**All original phases (1–10) are complete, and the scene matches the code.** Scene wiring was finished and verified in Play mode; `Docs/scene-wiring-checklist.md` is now a historical record.

Post-MVP features in and working: camera pan/zoom/hover, citizen placement (no auto-spawn), unified UI theme + factory, bottom dock bar, physical citizens drawn as dots, cities / princes / loyalty / secession, citizen jobs, mountain relocation, population food upkeep, ruler-driven corruption with kings and princes who die of old age, pathfinding (Stage 1), physical war with marching armies, battles, city capture and peace offers (Stage 2, complete), and crossing water: harbours, boats, sea colonies, overseas war and sea battles (Stage 3, 3A–3D applied and tested 2026-12-15, **not committed**).

**Next candidates:** commit Stage 3 (ask the user), then economies (the user expects trade between kingdoms to keep peace after a truce, see Stage 2D; it also gives Production a use), the boom-and-bust starvation cycle (own session), and the Stage 3 balance questions below. Open balance questions are listed under "Known balance notes".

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
| War | `War/WarSystem.cs` | Wars, truces, stalemates, peace offers, army orders (land and overseas), battles, sieges, captures |
| Naval | `Naval/` — `Boat`, `BoatSystem`, `BoatRenderer`; `Civilization/AI/NavalStrategy.cs` | Harbours, boats, colony voyages, convoys, sea battles |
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

`TickEvent`, `CivExpandedEvent`, `CivTileLostEvent`, `CivRelocatedEvent`, `CivTrappedEvent`, `WarDeclaredEvent`, `WarEndedEvent`, `PeaceMadeEvent` (with `SuitorCivId`), `PeaceRefusedEvent`, `CivCollapsedEvent`, `EraAdvancedEvent`, `DisasterEvent`, `RebellionEvent`, `CityFoundedEvent`, `CitySecededEvent`, `CityJoinedRebellionEvent`, `CityLostEvent`, `CityCapturedEvent`, `SiegeBegunEvent`, `CapitalMovedEvent`, `ResourcesTickedEvent`, `CitizenPromotedEvent`, `LeaderDiedEvent`, `PrinceDiedEvent`, `CitizenFeudEvent`, `CitizenConvertedEvent`, `CitizenMigratedEvent`, `PlacementModeChangedEvent`, `CivSelectedEvent`, `NewCivSpawnedEvent`, `GodPowerUsedEvent`, `HarbourBuiltEvent`, `ColonyShipSailedEvent`, `ArmySailedEvent`, `ArmyLandedEvent`, `BoatSunkEvent` (`CityFoundedEvent` has `IsColony`)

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
                      WarSystem, BoatSystem, CollapseSystem, DisasterSystem, GodPowerSystem,
                      MapInputHandler, CivPlacementController
WorldMapController  — standalone
CitizenRenderer     — standalone (sorting order 3)
CityRenderer        — standalone (markers at sorting order 4; harbour markers too)
BoatRenderer        — standalone (one SpriteRenderer per boat)
Canvas
 ├─ GodPowerUI, EventLogUI, CivInfoPanel, WorldOverview, CivPlacementUI
 └─ Dock             — DockController
```

---

## Key architecture decisions

- **No auto-spawn**: the world starts empty. The player toggles placement mode in CivPlacementUI and clicks land tiles. A kingdom forms on the first click in an area; clicks within `GameSettings.PlacementRadius` of its capital add citizens. The founding citizen becomes leader.
- **Collapse rules**: only **extinction** (zero citizens — `CollapseSystem.CheckExtinction`) or **conquest** (last city captured — `WarSystem` resolves the capture through `CitySystem.CaptureCity`; losing the capital only moves the throne).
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
- **Stage 3 (crossing water)** is designed in outline only and needs its own design session.

**Pathfinding Stage 2 — physical war (IN PROGRESS, started 2026-11-16; 2A and 2B applied and tested 2026-11-17, nothing committed yet).** The approved plan is saved at `C:\Users\Drew's PC\.claude\plans\distributed-spinning-newt.md`; read it before continuing.
- **Decisions:** cities are captured by presence (land moves with the city, border tiles no longer flip singly); on capture residents choose sides (disloyal join the conqueror, loyal walk home); a kingdom ends when its last city falls (losing the capital moves the throne to its most populous remaining city); wars run until a kingdom is destroyed or a stalemate (no capture progress for `WarStalemateTicks`) ends in a white peace followed by a truce; battles are soldier against soldier and civilians are never attacked; one army per city, later recruits stay home as garrison; kingdoms at war may still expand.
- **Phases:** 2A wars as objects (`War/WarSystem.cs`: declare, peace, truce, stalemate, army orders) and armies that muster at 70% of quota and march to the nearest reachable enemy city, with the dice war removed. 2B battles (3×3 local attrition), capture meter on `City`, `CaptureCity`, throne transfer, last-city collapse. 2C events, Civ panel and map visuals. 2D balance run and docs. Commit after 2B and after 2D.
- **Phase 2A is APPLIED and tested, NOT committed (2026-11-16).** `War/WarSystem.cs` exists and is wired on WorldSystem (GameManager, CitizenManager, CivilizationManager and GodPowerSystem all reference it). What it does now:
  - Wars are records; `DeclareWar` / `MakePeace` are the only writers of `AtWarWith`; peace starts a truce (`TruceTicks`); a war with no progress for `WarStalemateTicks` ends in a white peace (`PeaceMadeEvent`).
  - Strength = soldiers + `StrengthPerCity` × cities, written by `CitySystem.UpdateKingdomWorkforce`.
  - `Citizen.ArmyCity` (home city id + 1) and `Citizen.Order` (`ArmyOrder` None / March / Return) fill the old padding; the struct is still 60 bytes.
  - Every 10 ticks each city of a kingdom at war with ≥ `ArmyMinSize` soldiers and ≥ `ArmyReadyShare` of quota sends its soldiers to the nearest enemy city on the same landmass (`CitizenManager.DeployArmy`); `FollowOrder` walks them and they hold within one tile of the target. Deployed soldiers are counted for their home city. Soldiers hired later stay home.
  - The dice war is gone (`ExecuteWarActions`, `AttackEnemy`, `PickAttackTarget` deleted).
  - Test (2 kingdoms, forced war): armies mustered and reached their targets within 20–40 ticks; home soldier counts held; peace brought every soldier home within about 40 ticks; the truce blocked re-declaration; console clean.
  - Seen in the test, to examine in 2D: each kingdom lost roughly a third of its population in a 20-tick window during the war (2,220 → 1,611 and 1,137 → 684). Cause not confirmed; the likely one is famine from pulling 25% of workers into the army. Every army of a kingdom also piles onto the single nearest enemy city.
- **Phase 2B is APPLIED but NOT YET COMPILED OR TESTED, and not committed (2026-11-16).** Opus proposed it, the main session reviewed every line, one fix went back to Opus (below), and the result was applied. The Unity Editor was closed and UnityMCP was not connected, so nothing has been compiled. **Next step: open Unity, let it compile, fix any errors through the Opus loop, then run the 2B tests.** What 2B does:
  - **Settings (War header, code defaults; not yet on the asset):** `BattleLethality` 0.08, `DefenderAdvantage` 0.7, `SiegeRadius` 2, `CaptureRatePerTick` 2, `CaptureDecayPerTick` 1, `ConqueredLoyalty` 45, `ArmyGarrisonShare` 0.3.
  - **Battle pass (`WarSystem.RunBattlePass`, every tick while any war exists):** soldiers of kingdoms at war are bucketed into per-tile linked lists; each soldier with enemies in his 3×3 block dies with chance `BattleLethality × enemies / (enemies + friends)`, × `DefenderAdvantage` on his own kingdom's land; deaths are applied after the pass through `KillCitizen`. Tiles where fighting happened are stamped (`IsBattleTile`) and soldiers on them hold position (`CitizenManager.MoveCitizen`).
  - **Siege (`UpdateSieges`):** within `SiegeRadius` (a square) of a city, **only enemy soldiers with `ArmyOrder.March` count as attackers**; any soldier of the owner counts as a defender. Attackers and no defenders → `CaptureProgress` rises and `NoteProgress`; both → frozen and `NoteProgress`; no attackers → decays. `City.UnderAttack` turning on calls `RallyGarrison` (new `ArmyOrder.Defend`), turning off calls `StandDownGarrison`; soldiers reviewed in a city under attack also get `Defend`. Siege state is written only through `CitySystem.SetSiegeState` and is cleared when the last war ends.
  - **Defenders hold ON the city tile; attackers hold within one tile of it.** This is deliberate: the first draft had both hold within a tile, which let the two sides sit two tiles apart, never fight, and freeze the siege (and the stalemate timer) forever.
  - **`CitySystem.CaptureCity(city, conqueror)`** returns `CaptureResult` Failed / Captured / CapturedLastCity. A captured capital moves the throne to the loser's most populous remaining city (`MoveThrone`; that city's prince is removed). The district moves through `CivilizationManager.TransferTiles` under the `_secessionInProgress` guard; residents choose sides through `DefectCitizens(..., joinerLoyalty, forceMinimum: false, onlyCityId)`; the city gets no governor until the next sweep; `CityCapturedEvent` is published (one line in the event log). Last city: all land and all citizens go to the conqueror (`CitizenManager.AbsorbCitizens`), then `WarSystem` publishes `WarEndedEvent` and calls `CollapseSystem.TriggerCollapse(loser, "conquest")`.
  - **Armies:** `DeployArmy` leaves a garrison at home (a hash of each soldier's seed against `ArmyGarrisonShare`); a city with a live army sends later recruits once it has `ArmyMinSize` more at home than its garrison; an army whose target falls is retargeted in place at the next review instead of walking home; a city under attack sends nobody.
  - **Scene:** `WarSystem` has two new slots, `worldMap` and `collapseSystem`, wired by hand in `GameManager.unity` (both also fall back to `GetComponent` on WorldSystem). Check them in the Inspector when Unity opens.
  - **Tests still to run:** large vs small kingdom ends in captures and a destroyed kingdom with no mass death; an even match ends in stalemate peace; truce blocks re-declaration; frame time in a big battle; Stage 1 commuter and walk-home regression; clean console.
  - **To watch in 2D:** a contested siege counts as progress, so two kingdoms that keep re-recruiting may never reach the stalemate timer; `TryReinforce` can call `DeployArmy` every review and send nobody when the hash garrison is larger than the computed one; a city's first muster checks `ArmyMinSize` against all soldiers, so a 5-soldier city sends 3–4; the last-city path puts the whole conquered realm under one city; a captured city far from the conqueror's capital starts at loyalty 45 and may secede quickly; two rival cities within 3–4 tiles of each other can stall each other's sieges for a while; a soldier of an uninvolved kingdom standing on a battle tile also holds.
- **UPDATE, later on 2026-11-16 — 2B now COMPILES CLEAN and is partly play-tested; the session stopped mid-testing (usage limit).** The "not yet compiled" wording above is out of date. Three changes were made after play-tests, all through the Opus loop, all applied:
  - **Battle hold is per kingdom.** `WarSystem.IsBattleTile(tile, civId)` (a 64-bit kingdom mask per tile): only soldiers whose own kingdom fought on the tile hold. Before this, 82 soldiers froze for hundreds of ticks on a tile where two other kingdoms were skirmishing.
  - **A city under attack cannot hire soldiers** (`CitySystem.PostJobBoard` caps the quota at the current census). Before this a besieged city refilled its garrison every sweep and the meter never moved. This rule is not in the approved plan; the user was told and has not objected.
  - **Battle odds (user decision, "middle ground", keep the hold rule):** death chance = `BattleLethality × (enemies / friends) ^ BattleOddsExponent`, clamped, then × `DefenderAdvantage`. New setting `BattleOddsExponent` 0.75 (0.5 = equal losses, 1 = numbers win). The old formula gave both sides equal losses whatever the odds.
  - **Test 3 (after all three fixes; secession, disasters and AI wars off via a runtime settings clone; 2 kingdoms, 4 cities each, 1,625 vs 572 citizens at the declaration, 770 ticks of war):** capture meters now move and **one city was captured** (the ordinary `Captured` path: district and about 200 residents changed hands, 0.28 ms per tick average, 2.8 ms worst). **The console showed one `ArgumentOutOfRangeException` during this run; its source and stack trace were NOT read before the session ended. Reproduce and read it with the stack trace first; it may be in the new war code or in the test script.** It was the *smaller* kingdom that took it: it had been cut down with `KillRandomCitizens` and regrew to 1,450 during the war, so this was not a real large-vs-small test.
  - **Open problem seen in test 3:** one city sat `UnderAttack` with its meter frozen at 28 for 500+ ticks (attackers and defenders both present the whole time). Not diagnosed. Start here: dump the soldiers within 3 tiles of that city by kingdom, order and home city, as in the earlier tests.
  - **Not yet tested (as of the end of the 2026-11-16 session):** last-city capture and collapse, throne transfer on a captured capital, stalemate peace, truce, a genuinely lopsided war, the Stage 1 regressions. **All of these were tested on 2026-11-17 — see below.**
- **2026-11-17 session (main session ran on Opus 5.5, not Fable):** 2B is now fully tested. Settings clone for every test: disasters off, secession off, AI war declarations off.
  - **The `ArgumentOutOfRangeException`** came from `CitizenRenderer.LateUpdate` → `CitizenManager.Slots`, not from the war code. Most likely a script recompile while Play mode was running (Unity reloads the domain, the citizen array comes back null while `_slotHighWater` survives). It did not recur in any 2026-11-17 run. Not fixed; a one-line guard in `Slots` would harden it.
  - **Stalled-siege fix (applied, compiled, tested; written by the main session, not through the Opus-proposes / Fable-reviews loop, so Fable has not reviewed it):** the meter used to freeze whenever any owner soldier stood within `SiegeRadius`, even one skirmishing two tiles away while the main besieging army stood idle on the far side of the city (diagnosed: ~200 attackers at offset (1,0), a few defenders fighting at (−1,−2)). Now `WarSystem.FoughtAtWalls` decides: the meter holds only if the owner fought on the city tile or one of its 8 neighbours in this tick's battle pass; `CountAroundCity` became `TallyAttackers` (attackers only).
  - **Lopsided war** (5,900 vs 200 citizens): the single city fell in 92 ticks; all 154 residents and 56 tiles went to the conqueror; `WarEndedEvent` then collapse by conquest with nobody killed; no stale army tags.
  - **Even war after the fix** (5 cities each, 1,933 vs 1,534 citizens): 540 ticks, 7 captures, a city changed hands twice, 3 capitals captured with the throne moving each time, ended in collapse. Longest frozen siege 147 ticks, all of it real fighting at the walls. Worst tick 0.8 ms. An earlier even war before the fix (11 vs 7 cities, 2,800 vs 2,500) also ended in collapse after 747 ticks with 12 captures, but one siege froze 350 ticks.
  - **Stalemate and truce:** a forced war between kingdoms on different landmasses ended in a white peace after 608 ticks; the truce was active and `CanDeclareWar` returned false.
  - **Stage 1 regression after the wars:** 7,374 citizens, none off their own land, no army orders left at peace, commuters all arrived or changed job, clean console.
  - **Still open for 2C/2D:** every war so far ended in total conquest — once one side is ahead it snowballs (captured people and land switch sides). **User decision (2026-11-17): add a peace offer by the losing side, as part of Phase 2D.** The population drop when an army musters (famine from 25% soldiers) is still unexamined.
  - **Test method that works:** pause the TickSystem (`SetSpeed(0)`) and publish `TickEvent`s in a loop from `execute_code` (bump `TickSystem._tickCount` by reflection). Hundreds of ticks run in well under a second and nothing happens between polls. The MCP compiler is C# 6 (no `out var`, no tuples).
- **Committed 2026-11-17:** Phase 2A, 2B and the stalled-siege fix.
- **Phase 2C done and committed 2026-11-17.** Built in team mode: three agents in parallel (Sonnet on events/log and on the Civ panel, Opus on map visuals), each owning separate files, all reviewed by the main session.
  - Events: `SiegeBegunEvent` (WarSystem; at most one per city per 200 ticks) and `CapitalMovedEvent` (CitySystem.MoveThrone). Log: "besieged by", "moves its throne to", "X conquers Y" (WarEndedEvent is only published for a won war), and the city-lost line now reads "{city} of {civ} is destroyed" (CityLostEvent's CivId is the loser; only floods publish it).
  - Civ panel: enemy names, "Army: N soldiers (M on campaign)" (M counts March only), and per city "army out N" plus "BESIEGED by X 40%" or "siege lifting 30%".
  - Map: soldiers on March/Return are drawn 1.5× larger in a deeper civ colour, and Defend soldiers get the deeper colour at normal size. City markers pulse red while UnderAttack and show a capture bar in the besieger's colour.
  - Tested in Play mode: siege, capture, conquest, throne-move log lines, the panel text and an active siege bar were all verified; console clean. Test note: `CivilizationManager.SpawnNewCiv` alone gives a kingdom with no citizens and no king. Test scripts must seed one (as placement does) or use `CitySystem.ForceSecession` to make rivals.
  - Seen, not fixed: two cities named "Porthaven" in one kingdom (city names can repeat).
- **Phase 2D done 2026-11-17. Stage 2 is complete.**
  - **Baseline run** (before peace offers): 5,000 ticks, three kingdoms seeded with 20 citizens each on a 235-tile island.
    - Every war ended in total conquest: the first war started at tick 211, one kingdom fell at 512 and the other at 813, and one kingdom ruled alone after that.
    - Three one-city rebellions (ticks 2730, 3780, 4050) were each retaken within about 80 ticks. No war ever ended in a stalemate.
    - Deaths: about 540 in battle against about 5,300 from starvation (estimate). Plague struck 6 times at about 250 each.
    - Mustering for war took soldiers from 45 to 335 and cut the food surplus from 65 to 19. Worst tick 6 ms, average 0.15 ms.
  - **Peace-offer design (user decisions 2026-11-17):**
    - Offering: the losing side offers when it has lost a city to that enemy in this war, or while its strength is under half the enemy's; one-city rebels can offer at once. At most one offer per war every 200 ticks.
    - Acceptance: the winner accepts on a random roll, with chance = (1 − ruler aggression) × 0.5 + war age / 1,500.
    - Terms: each side keeps what it holds (white peace), then the normal truce. New settings: PeaceOfferStrengthRatio, PeaceOfferCooldownTicks, PeaceAcceptChance, PeaceWearinessTicks.
  - **Deferred to its own session (user decision):** a boom-and-bust population cycle. The population grows until food runs short, then famine cuts it back (one kingdom swung between 960 and 1,940). This is the biggest killer in the game and is not caused by war.
  - **Peace offer implemented** (Opus agent, reviewed): `WarSystem.ReviewPeaceOffers` runs at each review between `EndStalemates` and `ReviewArmyOrders`. War records count cities lost per side. Accepted offers go through `MakePeace(a, b, suitorCivId)`; refusals publish `PeaceRefusedEvent`. The log shows "X sues for peace — Y accepts/refuses". New settings use the code defaults (the asset picks them up on its next save).
  - **Second run** (5,000 ticks, three kingdoms, 216-tile island; random world, so the comparison is directional):
    - Rival kingdoms survived until tick 3184 (baseline 813), and one rebel kingdom lived about 1,150 ticks (baseline about 80). 13 offers were made and 3 accepted: one 500 ticks into a war, one from a one-city rebel at once, and one between two rebels.
    - Battle deaths about 1,050 and starvation about 4,560. Worst tick 7.1 ms, average 0.19 ms. Console clean.
  - **Left as is (user decision 2026-11-17):**
    - **Peace only buys one truce.** Both peaces involving the big kingdom were followed by a new war 2–4 ticks after the 1,000-tick truce expired.
    - **Mustering is all or nothing.** The big kingdom raised 498 soldiers (25%) against a rebel of 64 people with no soldiers, and famine and plague followed.
    - The user plans **economies** (trade) next, which should pacify kingdoms that hold a truce. A longer truce, a smaller war share, or mustering in proportion to the enemy remain options if that is not enough.

### Stage 3: Crossing water (plan approved 2026-11-17; comes before economies)
- **User decisions:**
  - **Harbour first.** A coastal city builds a harbour for a one-time Production cost. Only harbour cities launch boats, each costing Production and build time.
  - A kingdom colonises when its island is **full or crowded** (only poor land left) and it has enough people.
  - **Visible boats** sail tile by tile on sea routes.
  - **Sea battles:** soldiers aboard fight under the land rules. A boat whose soldiers all die sinks with everyone aboard, and an unarmed settler boat caught by an armed enemy boat sinks.
  - **Settlers found a city at once:** a party of about 10% of the port, at least 10 people.
  - **Boats are reused.** An army's boats wait offshore to bring it home.
  - War may be declared on **anyone reachable by sea**. Settlers come first, then armies.
- **Design:**
  - PathSystem gains a sea layer: the same route-map code and cache, with sea-body labels, `GetSeaStep`, `CanSail` and `CoastSpots`.
  - Passengers stay citizen slots: new `AgentState` values `Boarding` and `Aboard`, with no struct growth. Aboard citizens keep their tile on the boat's tile, so the battle pass handles sea battles.
  - A new `Naval/` folder holds `Boat`, `BoatSystem` (the only owner of boats; ticks after WarSystem) and `BoatRenderer`.
  - Harbours are City fields set through `CitySystem.SetHarbour`.
- **Phases:**
  - **3A:** sea routes, harbours and boats, with no AI.
  - **3B:** the colonisation AI (`NavalStrategy`), `CitySystem.FoundColony`, and fixes for kingdoms that span islands (districts prefer the same island, walk-home trips aim at a city on the same landmass, defection when there's no own land on that landmass, relocation only for one-city kingdoms, a `RescueTeleports` counter).
  - **3C:** overseas war: `HasRoute` by land or sea, convoys that board, sail, land, wait offshore and re-embark, sinking, and the AI building transports.
  - **3D:** events, UI, balance soak and docs.
- **3A team split (contract first):**
  - Opus A: `PathSystem` sea layer.
  - Opus B: `Boat`, `BoatSystem` and the passenger API.
  - Sonnet C: `BoatRenderer` and the renderer tweaks.
- **Workflow agreed with the user:** Sonnet sub-agent for lookups; Opus sub-agent proposes code read-only and hands it back; the main session reviews every line, sends errors back to Opus, applies what passes, then compiles and tests in Play mode and stops Play mode when done.
- **Status (2026-12-15): 3A–3D all applied, compiled clean and tested in Play mode. Nothing from Stage 3 is committed yet.** The sea layer itself was committed earlier (e3b98a0).
  - **3A:** harbours (`BoatSystem.TryBuildHarbour`, `CitySystem.SetHarbour`, a coast tile in the city's district within `HarbourMaxDistance`), boats built over `BoatBuildTicks`, `Dispatch` → board → sail → disembark → return → dock. Boats are re-homed or scrapped when their harbour is lost and scrapped when their kingdom collapses. Test: 5 passengers boarded, sailed to another island, landed and the boat docked again, with no passenger/boat tile desync; 500-tick regression clean.
  - **3B:** a crowded kingdom (only poor land left, `ColonyPoorLandScore`) with people to spare builds a harbour where the sea leads to a colony site, then launches a settler boat (`ColonistShare`, `ColonistMin`). `ArriveColony` re-checks the site, re-picks once, or turns back; `CitySystem.FoundColony` makes the city with the party's founder as prince and a `ColonyFoundingLoyaltyBonus`. Cross-island fixes: districts prefer the same island, walk-home and migration aim at a city on the citizen's landmass, defection when the old kingdom holds no land on that island, relocation only for one-city kingdoms, the `RescueTeleports` counter. Peacetime fleet top-up keeps `FleetSizePerHarbour` boats per harbour.
  - **3C:** `WarSystem.HasRoute` (land, or sea from a working harbour of either side). Armies prefer land targets; with none they go overseas from the nearest harbour on their landmass whose sea reaches the target (`FindOverseasTarget`), with no more soldiers than the docked boats carry (`DeployArmy` overload, `BoatSystem.LaunchConvoy`). Transports land March soldiers at the coast spot nearest the target and wait offshore; soldiers heading home with no land route call `RequestPickup`, the boat re-embarks them (quiet for 10 ticks, full, or `ReembarkTimeoutTicks` 80) and sails home. Recall at sea turns a convoy round; a convoy cancelled while loading calls `WarSystem.CancelArmyOrder`. No reinforcements overseas; an army abroad only retargets on the island it stands on. Sea battles (`ResolveSeaBattles`): a boat whose soldiers all died fighting sinks with everyone aboard; an unarmed boat beside an armed enemy boat sinks. AI: sea neighbours count for war when the kingdom has a harbour; `WarNavalAction` builds a harbour that reaches a sea-only enemy, then transports; Incite War tries land neighbours, then anyone across the sea.
  - **3D:** five naval events with event-log lines (colony foundings say "founds the colony"); Civ panel "Fleet: N ships (M at sea, K building)" plus "[harbour]" and "[overseas]" tags on city lines.
  - **Fix found in the soak (main session, not through the Opus loop):** releasing a passenger who was already aboard left them standing on the boat's water tile, so a convoy cancelled while loading (peace) dropped a whole boatload into the sea for the rescue. `BoatSystem.ReleaseOne` now puts aboard passengers ashore on the home harbour tile or the landing beach when the boat lies beside one. Rescues in the first 1,000 ticks went from 33 to 6.
  - **Tests:** two kingdoms on two islands, war declared without force: harbours and transports built, 21 convoys sailed, landings, sieges and 4+ captures, peace, every boat home and docked within 100 ticks, nobody left aboard or on orders. Four-kingdom soak, normal settings, 3,000 ticks: 0.43 → 0.77 ms per tick average, 9.5 ms worst, console clean, 198 convoys, 265 landings, 36 captures, 79 boats sunk (all armed boats lost in landing fights, 0 unarmed), 11 harbours, 9 colony ships.
- **Stage 3 balance questions (open; for the user):**
  - **Churn after tick 1,000:** 69 wars, 20 secessions and 18 collapses by tick 3,000 (24 kingdoms ever). Sea routes make every kingdom with a harbour a possible enemy, and war feeds the secession loop described under "Known balance notes". Options: a longer truce, a harbour required on both sides, or waiting for economies.
  - **Production has no sink:** stockpiles reach 60,000–90,000 by tick 1,000 and 200,000–420,000 by 3,000, so harbour (400) and boat (120) costs never bind. Raising them changes little until Production has other uses.
  - **Landing under fire is costly:** convoys hold on a battle tile beside a defended shore until their soldiers are dead (79 boats lost in one soak), and the AI keeps sending more. A boat could instead push on to its landing dock, or refuse a beach next to enemy soldiers.
  - **Rescues still happen (about 14 per 1,000 ticks late in a churning game):** mostly residents of a captured or seceded overseas city and soldiers on a boat scrapped at sea after its home harbour fell. All legitimate fallbacks, but visible as teleports.
  - From the 3C agent: a convoy passing an enemy harbour can sink its whole docked fleet (rule 2 covers moored boats); `DefectCitizens` and `FindNearestCity` use `TileInfo.IslandId` while movement uses PathSystem landmasses, which can strand a loyal resident on an island split by mountains.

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

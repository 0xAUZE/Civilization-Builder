# CivilizationBuilder — Resume Guide

> Pick up a session by saying: "Read resume.md and continue."

---

## Current State

**All original phases (1–10) complete. Six post-MVP features implemented in code — camera controls, real civil war, citizen placement, unified UI theme, UI factory, and the bottom dock bar (which replaced the old SpeedControlUI).**

**Code is done; the scene is behind the code.** Several components were never attached in the Editor, the UITheme asset has no frame sprites assigned, and the obsolete `SpeedControlUI` GameObject still sits under Canvas. Every outstanding Editor step is consolidated in **`Docs/scene-wiring-checklist.md`** — work through that top to bottom.

The UI panels now tolerate a missing theme (they fall back to built-in dark-stone defaults with a console warning), so the game runs even before wiring is complete.

---

## What exists

| System | File | Status |
|---|---|---|
| Game loop | `Core/GameManager.cs` | Done |
| Tick engine | `Core/TickSystem.cs` | Done — SetSpeed/Pause/Resume |
| Global constants | `Core/GameSettings.cs` | Done |
| Event pub/sub | `Events/EventBus.cs` | Done |
| All event types | `Events/GameEvents.cs` | Done — see full list below |
| Terrain enum | `World/TerrainType.cs` | Done |
| Terrain asset | `World/TerrainData.cs` | Done |
| Grid cell data | `World/TileInfo.cs` | Done |
| Grid state + queries | `World/WorldMap.cs` | Done |
| Procedural generation | `World/WorldGenerator.cs` | Done |
| Tilemap rendering | `World/WorldRenderer.cs` | Done — terrain + territory overlay |
| **Camera pan/zoom/hover** | `World/WorldMapController.cs` | **Done — script not attached in scene** |
| Civilization data model | `Civilization/Civilization.cs` | Done |
| Civ lifecycle | `Civilization/CivilizationManager.cs` | Done — player-spawned only, no auto-spawn |
| AI decisions | `Civilization/AI/CivAI.cs` | Done |
| Expansion scoring | `Civilization/AI/ExpansionStrategy.cs` | Done |
| War logic | `Civilization/AI/DiplomacyStrategy.cs` | Done |
| Resource tick loop | `Resources/ResourceSystem.cs` | Done |
| Era definition | `Eras/EraDefinition.cs` | Done — StoneAge, BronzeAge assets |
| Era advancement | `Eras/EraSystem.cs` | Done — subscribes to NewCivSpawnedEvent |
| Collapse conditions | `Collapse/CollapseSystem.cs` | Done — extinction + conquest; corruption → civil war |
| Disaster events | `Collapse/DisasterSystem.cs` | Done — Famine / Plague / Flood |
| Citizen struct | `Agents/Citizen.cs` | Done |
| Notable class | `Agents/Notable.cs` | Done |
| Citizen + leader system | `Agents/CitizenManager.cs` | Done — AddCitizen / SeedNewCiv exposed |
| God power definitions | `GodPowers/GodPowerDefinition.cs` | Done |
| God power logic | `GodPowers/GodPowerSystem.cs` | Done — 6 free powers (no energy/cooldowns); SparkRebellion delegates to TriggerCivilWar |
| Click → civ selection | `GodPowers/MapInputHandler.cs` | Done — yields to placement mode |
| **Citizen placement** | `GodPowers/CivPlacementController.cs` | **Done — needs scene wiring** |
| World overview UI | `UI/WorldOverviewUI.cs` | Done — in scene as `WorldOverview` |
| God power UI | `UI/GodPowerUI.cs` | Done — in scene |
| Event log UI | `UI/EventLogUI.cs` | Done — in scene |
| Civ info panel | `UI/CivInfoPanel.cs` | Done — in scene |
| **Citizen placement UI** | `UI/CivPlacementUI.cs` | **Done — needs scene wiring** |
| **Dock bar (speed + tabs)** | `UI/DockController.cs` | **Done — needs scene wiring; replaces deleted `SpeedControlUI.cs`** |
| UI theme asset | `UI/UITheme.cs` + `Assets/ScriptableObjects/UITheme.asset` | Asset created — **frame sprites not yet assigned** |
| UI factory helper | `UI/UIFactory.cs` | Done — all 5 panels + dock route through it |

### Events in GameEvents.cs

`TickEvent`, `CivExpandedEvent`, `WarDeclaredEvent`, `WarEndedEvent`, `CivCollapsedEvent`, `EraAdvancedEvent`, `DisasterEvent`, `RebellionEvent`, `ResourcesTickedEvent`, `CitizenPromotedEvent`, `LeaderDiedEvent`, `CitizenFeudEvent`, `CitizenConvertedEvent`, `CitizenMigratedEvent`, `CivSelectedEvent`, `GodPowerUsedEvent`, `NewCivSpawnedEvent`, `PlacementModeChangedEvent`

---

## Scene wiring still needed

**See `Docs/scene-wiring-checklist.md`** — single ordered list of every outstanding Editor step, verified against the saved scene (`Assets/Scenes/GameManager.unity`). Summary of what the scene audit found:

- `WorldMapController` GameObject exists but is an **empty shell** — the script was never attached (it also carries a stray RectTransform, UI layer, and "Player" tag)
- `SpeedControlUI` GameObject is an empty shell whose script no longer exists — **delete it**
- `Dock`, `CivPlacementUI`, and `CivPlacementController` are **not in the scene at all**
- No panel has a **Theme** assigned (the scene was saved before the theme field existed)
- `UITheme.asset` exists but `panelFrame`/`buttonFrame` are empty — the 9-slice step hasn't been done

---

## Target scene layout

```
GameManager         — GameManager + TickSystem
                      Inspector: TickSystem, WorldGenerator, CivManager, CitizenManager,
                                 ResourceSystem, EraSystem, CollapseSystem,
                                 DisasterSystem, GodPowerSystem

Grid
 ├─ Tilemap          — terrain (Order 0)
 ├─ TerritoryTilemap — civ color overlay (Order 1)
 └─ HoverOverlay     — hover highlight (Order 2)        ✓ in scene

WorldSystem         — WorldMap, WorldGenerator, WorldRenderer,
                      CivilizationManager, CitizenManager,
                      ResourceSystem, EraSystem, CollapseSystem,
                      DisasterSystem, GodPowerSystem,
                      MapInputHandler, CivPlacementController  ← CivPlacementController missing

WorldMapController  — standalone GameObject               ← exists; script not attached

Canvas
 ├─ GodPowerUI        ✓ in scene
 ├─ EventLogUI        ✓ in scene
 ├─ CivInfoPanel      ✓ in scene
 ├─ WorldOverview     ✓ in scene (script: WorldOverviewUI)
 ├─ CivPlacementUI    ← missing
 └─ Dock              ← missing (DockController; positions all five panels above it)

(SpeedControlUI      ← obsolete shell, delete)
```

---

## Key architecture decisions

- **No auto-spawn**: `CivilizationManager.Initialize()` no longer auto-spawns kingdoms. The world starts empty. Player uses **CivPlacementUI** to toggle placement mode and clicks land tiles to seed citizens. A kingdom forms on the first click in an area; each subsequent click within 5 tiles of its capital adds one citizen.
- **Proximity radius** is `GameSettings.PlacementRadius` (default 5), read by `CivPlacementController` through its `settings` Inspector slot.
- **Collapse rules**: a civ fully collapses only by **extinction** (zero citizens — `CollapseSystem.CheckExtinction`) or **conquest** (capital captured — `CivAI.AttackEnemy`). Famine no longer collapses directly; starvation kills one citizen per tick until extinction.
- **Civil war**: superseded by city secession — see "Cities, princes, loyalty, secession" under Next task. `NewCivSpawnedEvent` still triggers EraSystem (sets Stone Age) for the new civ.
- **Random civ names**: `CivilizationManager.GenerateCivName()` (syllable root + government type). The next name is pre-rolled and cached so the CivPlacementUI preview matches the actual spawn. Rebellion civs also get generated names.
- **God powers are free**: no Divine Energy, no cooldowns. `CanActivate` only requires a living selected civ.
- **Population authority**: `CitizenManager` owns `civ.Population`. ResourceSystem writes `GrowthBuffer`; CitizenManager flushes it into births.
- **Click routing**: `MapInputHandler` and `CivPlacementController` both subscribe to `PlacementModeChangedEvent`. When active, MapInputHandler skips its logic and CivPlacementController owns all left-clicks.
- **WorldMap.SetOwner() approved callers**: WorldGenerator, CivilizationManager, CollapseSystem, DisasterSystem, GodPowerSystem only.
- **Dock owns panel visibility and position**: `DockController` is the sole positioning authority for the five panels. It hides them via **CanvasGroup** (alpha/interactable/blocksRaycasts), never `SetActive(false)`, so each panel's `Awake()` EventBus subscriptions always run and panels keep accumulating state while hidden. Speed control lives on the dock's left strip.
- **Null-theme fallback**: every theme consumer calls `UITheme.OrDefault(theme)` in `Awake()`. An unassigned Theme slot logs a warning and uses a shared runtime instance with the baked-in dark-stone defaults instead of throwing.

---

## Next task

**Nothing outstanding as of 2026-11-15.** Scene wiring is complete and was verified in Play mode (the "Current State" and "Scene wiring still needed" sections above are historical — the scene now matches the target layout). Fixed the same day: scroll-zoom speed and zoom-out shake (`WorldMapController`), "Collection was modified" tick exceptions (`DisasterSystem`, `GodPowerSystem`), empty World tab (`WorldOverviewUI` now adds rows as civs appear), `PlacementRadius` moved into `GameSettings`.

**Physical population (added 2026-11-15):** every citizen now has a real map position and is drawn as a dot.
- `Citizen` has `PosX/PosY` (position as of the latest tick) and `PrevX/PrevY` (one tick earlier). `TileX/TileY` is always the tile containing Pos.
- `CitizenManager.MoveCitizen` runs for every living citizen each tick: a `GameSettings.CitizenMoveChance` roll to step onto an adjacent tile the citizen's own civ owns (so no water/foreign crossings); Migrating citizens step greedily toward the capital; citizens on a tile their civ no longer owns jump to the nearest owned tile.
- Births spawn on a random owned tile; player-placed citizens spawn on the clicked tile (`AddCitizen(civ, tile)`).
- `CitizenRenderer` (own GameObject) rebuilds one mesh per frame in `LateUpdate`, interpolating Prev → Pos by `TickSystem.TickProgress`. Dot = brightened civ color with a black outline from an 8×8 generated texture, `Sprites/Default` shader, size `GameSettings.CitizenDotSize`. To use real art, replace `BuildDotTexture()`.
- Verified in Play mode at ~9,800 citizens: ~2 ms frames, no citizens off their own territory, clean console.
- Gotcha: the Editor does not advance Play mode while its window is unfocused (`Application.runInBackground` is false). When testing through MCP, set it to true at runtime first.

**Cities, princes, loyalty, secession (added 2026-11-15):** replaces the corruption-timer civil war (`CivilizationManager.TriggerCivilWar`, `CollapseSystem.CheckCivilWar` and `CitizenManager.TransferCitizens` are deleted).
- **Cities** (`Cities/CitySystem.cs`): a kingdom's capital is its first city. When the AI claims a tile at least `CityFoundingDistance` from every city of the kingdom, and population ≥ `CityMinPopulation` × city count, the nearest citizen founds a city there and becomes its **prince** (`NotableRole.Prince`, with `TraitAmbition` / `TraitFealty`). Each owned tile is administered by the kingdom's nearest city (`TileInfo.CityId`; read it through `CitySystem.GetCityAt`, which validates it). A city's residents are whoever is standing in its district.
- **Loyalty**: `Citizen.Loyalty` (0–100). `CitizenManager.UpdateLoyalty` runs in the existing time-sliced sweep (each citizen once per `CitizenBatchDivisor` ticks), moving loyalty up to `LoyaltyDriftPerSweep` toward the city's `LoyaltyTarget` plus a personal bias from the citizen's faith/aggression. `CitySystem.ComputeLoyaltyTarget` = `LoyaltyBase` − corruption − famine − war − distance from capital ± prince (fealty − ambition); capitals get a bonus. Bless Harvest raises loyalty; Call Drought and Smite lower it; a new king pulls everyone halfway back to 50.
- **Secession**: when a sweep completes, `CitySystem.CompleteLoyaltySweep` averages each city. A non-capital city below `SecessionLoyaltyThreshold` for `SecessionUnrestSweeps` sweeps, whose prince has ambition > fealty, secedes: its district becomes a new civ (`CivilizationManager.SpawnSecessionCiv`) with the city as capital and the prince as leader (`CitizenManager.InstallLeader`). Residents with loyalty < 40 defect (`DefectCitizens`); the rest stay with the parent and walk home. Parent corruption is halved. The capital never secedes. Spark Rebellion calls `CitySystem.ForceSecession` (least loyal non-capital city; fizzles if there is none).
- **UI**: city markers on the map (`CityRenderer`), a Cities list in the Civ panel, and founding / secession / city-lost lines in the event log.
- Player-placed kingdoms now get a leader (the founding citizen) — `CivPlacementController` calls `PromoteLeader`.
- Known balance note: corruption saturates at 100 for any large kingdom, so large empires shed their ambitious princes' cities fairly reliably. Tune with the Cities/Loyalty block in `GameSettings` and the constants at the top of `CitySystem`.

**Jobs (added 2026-11-15):** citizens work, and work affects income, military strength and loyalty.
- **Job board** (`CitySystem`): once per sweep each city totals its district's terrain yields into `Capacity` per job (yield × `WorkersPerYieldPoint`), calls up soldiers first (`SoldierSharePeace` / `SoldierShareWar` of residents), then shares the remaining residents across Farmer / Labourer / Merchant / Scholar in proportion to capacity (farmers weighted ×2, ×4 when the kingdom is hungry) → `Openings`.
- **Taking jobs** (`CitySystem.ReviewJob`, called from `CitizenManager.UpdateJob` on each citizen's sweep visit): keep the job if still wanted, get laid off if the job is over-subscribed, otherwise take the opening most short of hands (aggressive citizens lean to soldiering; unindustrious ones dawdle). `City.Occupied` is a live tally, re-counted from the sweep census.
- **Going to work**: a new worker is given a work tile — a random district tile with yield ≥ 1 for that job (scholars and jobs with no good tile work at the city tile; soldiers have none and patrol). `MoveCitizen` walks them there and keeps them within one tile of it.
- **Economy** (`ResourceSystem`): each yield × lerp(`UnstaffedYieldShare`, 1, `Civilization.JobStaffing[job]`). Military strength = tiles + soldiers × `StrengthPerSoldier`.
- **Loyalty**: an unemployed citizen's loyalty target is lowered by `UnemployedLoyaltyPenalty`.
- **UI**: a Jobs head-count line in the Civ panel.
- Balance notes: with `WorkersPerYieldPoint` = 6 a kingdom's staffing climbed from ~0.1 to ~0.85 (farmers) over its first 400 ticks. At 3, everything was fully staffed with ~37% unemployed and secessions spiked. Population has no upkeep and grows until the global `MaxCitizens` cap, so very crowded kingdoms will still end up with unemployment.

**Mountain relocation (added 2026-11-15):** placing a kingdom on a mountain is allowed; the AI moves it down.
- Trigger (`RelocationStrategy.IsStranded`, checked first in `CivAI.Tick`): capital tile is impassable and no owned tile has food yield. A mountain capital that touches lowland is not stranded.
- Search (`RelocationStrategy.FindSite`): breadth-first over land on the same island, up to `GameSettings.RelocationSearchRadius` steps, for the nearest unclaimed passable tile with food.
- Move (`CivilizationManager.RelocateCiv`): release all tiles (`CivTileLostEvent`, which `WorldRenderer` uses to clear the overlay) → `Civilization.MoveCapital` → `CivRelocatedEvent` (`CitySystem` moves the capital city) → claim the new tile and its free passable neighbours. Citizens follow via the existing stranded-citizen move. The order of those steps matters; see the comment in `RelocateCiv`.
- No site in range → `CivTrappedEvent` once; the kingdom stays and starves. This branch has not been exercised in Play mode.

The Unity MCP server (`UnityMCP`, local scope, http://127.0.0.1:8080/mcp) is set up — start Claude Code from the repo root with the Unity Editor open and its bridge running. Visual tweaks happen in the single UITheme asset — no code edits needed.

---

## Reference files

- Architecture overview: `CLAUDE.md`
- Lessons learned: `Docs/lessons-learned.md`
- **Outstanding Editor steps: `Docs/scene-wiring-checklist.md`** ← start here
- Scene wiring background (camera/speed/civil war): `Docs/scene-wiring-camera-speed-civilwar.md` (Phase B obsolete)
- Scene wiring background (citizen placement): `Docs/scene-wiring-citizen-placement.md`
- Scene wiring background (UI theme): `Docs/scene-wiring-ui-theme.md`
- Scene wiring background (dock): `Docs/scene-wiring-dock.md`
- Original design doc: `C:\Users\Drew's PC\.claude\plans\new-project-idea-idle-elegant-pretzel.md`

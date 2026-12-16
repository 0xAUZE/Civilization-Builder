# CivilizationBuilder

## Project Overview

- **What it is:** Idle civilization simulator — multiple AI-controlled civilizations rise and fall on a procedurally generated archipelago world
- **Player role:** Pure god figure. No player-owned civ. God powers (Bless Harvest, Call Drought, Incite War, Spark Rebellion, Broker Peace, Smite) are free and unlimited — no energy or cooldowns
- **Civ lifecycle:** Civs collapse only by extinction (zero citizens) or conquest (last city captured; losing the capital moves the throne). Wars are physical: armies march to enemy cities, fight soldier against soldier, and capture cities by presence (`WarSystem`). A war ends by conquest, by stalemate, or when the losing side sues for peace and the winner's ruler accepts (white peace, then a truce). Kingdoms contain cities, each run by a prince; every citizen has a loyalty value toward the king. A non-capital city in sustained unrest whose prince is more ambitious than loyal secedes as a new AI civ, and every other restless city with an ambitious prince leaves with it as one kingdom; the least greedy rebel prince becomes king — disloyal residents join the rebels, loyal ones return to the parent. The old corruption-timer civil war is gone; corruption now only lowers loyalty, and it is ruler-driven — it drifts toward a level set by the king's greed and is halved when a king dies. Kings and princes die of old age
- **Tech stack:** Unity 6.3 LTS, C#, 2D URP, Unity Tilemap

## Unity Project Location

`CivilizationBuilder/CivilizationBuilder/` — the Unity project is a subfolder; `Docs/` at the root holds project docs and Unity reference documentation. Session state lives in `resume.md` at the root.

## Architecture

### Key Design Decisions

- **Tick-based simulation:** All game logic responds to `TickEvent` via EventBus. Nothing runs in `Update()`. Speed multiplier and pause work automatically because only `TickSystem.Update()` runs each frame.
- **EventBus decoupling:** Systems never hold direct references to each other. They publish typed struct events; other systems and UI subscribe. Always unsubscribe in `OnDestroy()`.
- **ScriptableObjects for data:** `TerrainData`, `GameSettings`, `EraDefinition`, `GodPowerDefinition`, `ResourceType` are ScriptableObject assets. Never write to their fields at runtime — changes persist between Editor play sessions.
- **All civs are AI-controlled:** `Civilization.AI` is always active. There is no player-owned civ. `CivilizationManager` is the only class that creates or destroys `Civilization` instances.
- **Boats own their passengers:** a citizen on a boat trip is `AgentState.Boarding` or `Aboard`; aboard, their tile is the boat's water tile (so the battle pass fights at sea). Only `BoatSystem` starts or ends a trip, and a released passenger who was aboard must be put ashore (`BoatSystem.ReleaseOne`), never left on water.
- **Movement goes through PathSystem:** anything that walks asks `PathSystem.GetStep(from, dest, out next)` for its next tile. Walkers may cross any passable land regardless of owner; mountains and ocean block. Route maps assume terrain never changes after generation. Citizens' logic uses `TileX/TileY`; `PosX/PosY` is for drawing only and lags during a multi-tick step.
- **WorldMap is authoritative:** `TileInfo.OwnerCivId == -1` means unclaimed. Always guard against -1 before using it as a civ lookup. `TileInfo.Data` is null until `WorldGenerator.PopulateMap()` finishes.

### Folder Structure (`Assets/Scripts/`)

```
Core/
  GameManager.cs          ← Singleton; initializes all systems on Start
  TickSystem.cs           ← Publishes TickEvent; supports SetSpeed / Pause / Resume
  GameSettings.cs         ← ScriptableObject; all global numeric constants live here

Events/
  EventBus.cs             ← Static pub/sub; Subscribe in Awake, Unsubscribe in OnDestroy
  GameEvents.cs           ← All event structs: TickEvent, CivExpandedEvent, WarDeclaredEvent, etc.

World/
  TerrainType.cs          ← Enum: Ocean, Coast, Plains, Forest, Mountain, Desert
  TerrainData.cs          ← ScriptableObject: MapColor, resource yields, IsLand, IsPassable
  TileInfo.cs             ← Runtime cell data: Terrain, Data, IslandId, OwnerCivId, HasRuins
  WorldMap.cs             ← Grid state + spatial queries (GetNeighbors, GetExpansionCandidates, etc.)
  WorldGenerator.cs       ← Procedural archipelago: Gaussian island masks + Perlin noise + flood fill
  WorldRenderer.cs        ← Paints WorldMap to Unity Tilemap; one Tile instance per TerrainType

  WorldMapController.cs   ← Camera pan/zoom + tile hover highlight (Update-driven, not tick)

Pathfinding/
  PathSystem.cs           ← Shared routing: one cached route map (flow field) per destination tile; terrain move costs; landmass labels

War/
  WarSystem.cs            ← Wars, truces, stalemates, peace offers, army orders (land or overseas), battle pass, sieges and captures

Naval/
  Boat.cs                 ← Plain data: state, mission, tile, passengers (citizen slots)
  BoatSystem.cs           ← Only owner of boats: harbours, building, boarding, sailing, colony voyages, convoys, sea battles; ticks after WarSystem
  BoatRenderer.cs         ← One SpriteRenderer per boat (LateUpdate, read-only)

Civilization/
  Civilization.cs         ← Data model
  CivilizationManager.cs  ← Only class that creates/destroys civs; no auto-spawn (player seeds via placement)
  ResourceType.cs
  AI/
    CivAI.cs
    ExpansionStrategy.cs
    RelocationStrategy.cs ← Finds lowland for a kingdom stranded on a foodless mountain
    NavalStrategy.cs      ← Where to build harbours and land colonies
    DiplomacyStrategy.cs

Agents/
  Citizen.cs              ← Struct: individual person
  Notable.cs              ← Leaders and named characters (traits incl. greed; DeathTick for old age)
  CitizenJob.cs           ← Enum: None, Farmer, Labourer, Merchant, Scholar, Soldier
  CitizenManager.cs       ← Owns civ.Population; AddCitizen / SeedNewCiv; per-tick movement; per-sweep job + loyalty updates; crowns leaders (sets CorruptionTarget) and ages kings/princes
  CitizenRenderer.cs      ← Draws every citizen as a dot in one shared mesh (LateUpdate, read-only)

Cities/
  City.cs                 ← Plain data class: tile, owning civ, governor (prince), loyalty aggregates
  CitySystem.cs           ← Only class that creates/mutates cities: founding, districts, job board, loyalty targets, secession
  CityRenderer.cs         ← One SpriteRenderer marker per city (gold = capital), polled in LateUpdate

Resources/
  ResourceSystem.cs       ← Per-tick resource income (scaled by job staffing) minus food upkeep; writes GrowthBuffer

Eras/
  EraDefinition.cs        ← ScriptableObject (Stone Age, Bronze Age assets exist)
  EraSystem.cs            ← Advancement + sets Stone Age on NewCivSpawnedEvent

Collapse/
  CollapseSystem.cs       ← Extinction check + TriggerCollapse (conquest calls it); no civil-war logic
  DisasterSystem.cs       ← Famine / Plague / Flood (weights in GameSettings; Plague kills a share of citizens, sometimes the ruler)

GodPowers/
  GodPowerDefinition.cs   ← ScriptableObject (6 power assets)
  GodPowerSystem.cs       ← Power execution; SparkRebellion forces the least loyal non-capital city to secede
  MapInputHandler.cs      ← Click → civ selection; yields while placement mode active
  CivPlacementController.cs ← Citizen placement clicks (radius = GameSettings.PlacementRadius)

UI/
  UITheme.cs              ← ScriptableObject: all colors/fonts/sprites; UITheme.OrDefault() guards null slots
  UIFactory.cs            ← Static builders (ApplyPanel, MakeButton, MakeToggleButton, MakeLabel)
  DockController.cs       ← Bottom dock bar: speed buttons + panel tabs (replaced deleted SpeedControlUI.cs)
  GodPowerUI.cs / CivInfoPanel.cs / EventLogUI.cs / WorldOverviewUI.cs / CivPlacementUI.cs
```

### ScriptableObject Assets (`Assets/ScriptableObjects/`)

```
Tiles/         ← Six TerrainData assets (Ocean, Coast, Plains, Forest, Mountain, Desert)
Resources/     ← ResourceType assets (Food, Gold, Science, Production, Culture)
Eras/          ← EraDefinition assets (one per historical era)
GodPowers/     ← GodPowerDefinition assets
GameSettings   ← Single GameSettings asset
```

### Scene Setup (`Assets/Scenes/GameManager.unity`)

- **GameManager**: `GameManager` + `TickSystem`
- **Grid**: child Tilemaps — **Tilemap** (terrain, order 0), **TerritoryTilemap** (order 1), **HoverOverlay** (order 2)
- **WorldSystem**: all simulation systems (including `PathSystem` and `BoatSystem`) + `MapInputHandler` + `CivPlacementController`
- **WorldMapController**: standalone GameObject for camera/hover
- **CitizenRenderer**: standalone GameObject (MeshFilter + MeshRenderer + `CitizenRenderer`), sorting order 3
- **CityRenderer**: standalone GameObject (`CityRenderer`), markers at sorting order 4 (harbour markers too); `CitySystem` itself lives on WorldSystem
- **BoatRenderer**: standalone GameObject (`BoatRenderer`)
- **Canvas**: five panels + **Dock** (`DockController` hides/shows panels via CanvasGroup and positions them)

The scene matches the code as of 2026-12-15. `Docs/scene-wiring-checklist.md` is kept as a record of how it was wired.

## World Generation Algorithm

1. Place N+1 island center points with minimum separation
2. Build a height map: multi-octave Perlin noise × Gaussian falloff from nearest center
3. BFS flood fill to find distinct land masses above `landThreshold`
4. Discard islands smaller than `MinIslandTileCount`; retry if fewer than `MinIslandCount` remain
5. Classify terrain: coast tiles border ocean; interior tiles classified by a second independent noise pass

## Development Phases

**All 10 original phases are complete.** Post-MVP features added since: camera pan/zoom/hover (`WorldMapController`), real civil war (SparkRebellion spawns an AI civ), citizen placement (player seeds the world; no auto-spawn), unified UI theme (`UITheme` + `UIFactory`), and the bottom dock bar (`DockController`, replacing the old SpeedControlUI).

| Phase | Status | Work |
|---|---|---|
| 1 | Done | Project setup, GameManager, TickSystem, GameSettings, EventBus, GameEvents |
| 2 | Done | WorldGenerator, WorldMap, TileInfo, TerrainData, WorldRenderer |
| 3 | Done | Civilization data model, CivilizationManager, territory color overlay |
| 4 | Done | ResourceSystem tick loop |
| 5 | Done | AI expansion, EraSystem, two EraDefinitions |
| 6 | Done | CollapseSystem — resource depletion first |
| 7 | Done | War mechanic, DiplomacyStrategy |
| 8 | Done | DisasterSystem, remaining collapse paths |
| 9 | Done | GodPowerSystem, 6 MVP god powers, player map interaction |
| 10 | Done | EventLog UI, CivInfo panel, polish, balance |

Current work state and next steps: see `resume.md`.

## Slash Commands

- `/project:unity-review <path/to/File.cs>` — reviews any C# Unity script for Unity API safety, CivilizationBuilder-specific rules, C# quality, and architecture issues

## Known Issues / Gotchas

- **ShaderGraph was missing from the initial manifest** — `com.unity.shadergraph: 17.3.0` was added manually. If a new contributor clones and gets safe mode errors about `UnityEditor.ShaderGraph`, that's the fix.
- **New Input System only** — calling legacy `UnityEngine.Input` throws `InvalidOperationException` at runtime (not compile time). Use `UnityEngine.InputSystem` (`Mouse.current`, `Keyboard.current`). Details in `Docs/lessons-learned.md`.
- **`GameSettings.asset` stores every field explicitly** — changing a default in `GameSettings.cs` does not change the asset. Tune values on the asset (Inspector), not in code.
- **Play mode freezes while the Editor is unfocused** (`Application.runInBackground` is false). When testing through the Unity MCP server, set it to true at runtime first.
- **`Docs/Assembly-CSharp/` is third-party reference source** (git-ignored). Read it for ideas only; never copy code from it into the project.
- **Food income is net** — `Civilization.FoodIncome` is harvest minus upkeep (`GameSettings.FoodPerCitizen` × population) and can be negative. Use `FoodProduction` for the gross figure.

# Scene Wiring — Camera, Speed UI, Civil War

> Current outstanding steps for the whole scene are tracked in `scene-wiring-checklist.md`.

Added in the session after all 10 phases completed. Three features: camera pan/zoom with hover highlight, speed control UI, and real civil war civ spawning from Spark Rebellion.

---

## Phase A — WorldMapController (Camera Pan/Zoom + Hover Highlight)

**Script:** `Assets/Scripts/World/WorldMapController.cs`

### New Tilemap needed

1. In the **Hierarchy**, expand the **Grid** GameObject
2. Right-click Grid → **Create Empty** child → rename it **HoverOverlay**
3. Add component: **Tilemap**
4. Add component: **Tilemap Renderer** → set **Order in Layer** to **2**
   - Terrain layer = 0, Territory overlay = 1, Hover = 2

### WorldMapController GameObject

1. Create a new empty GameObject anywhere in the scene → name it **WorldMapController**
2. Add component: `WorldMapController` script
3. Assign in Inspector:
   - **World Map** → the `WorldMap` component on the **WorldSystem** GameObject
   - **Hover Overlay Tilemap** → the **HoverOverlay** Tilemap created above

### Controls (no setup needed)

| Input | Action |
|---|---|
| Middle mouse drag | Pan camera |
| Scroll wheel | Zoom in/out |
| Mouse hover | Yellow tile highlight on land tiles |

Camera position is clamped to world bounds automatically after every pan and zoom.

---

## Phase B — SpeedControlUI ~~(OBSOLETE)~~

> **Do not follow this section.** `SpeedControlUI.cs` was deleted — speed control now lives on the
> dock bar (`DockController`). See `scene-wiring-dock.md`. If a `SpeedControlUI` GameObject still
> exists under Canvas, delete it.

**Script:** `Assets/Scripts/UI/SpeedControlUI.cs` (deleted)

### UI GameObject

1. In the **Hierarchy**, expand the **Canvas**
2. Right-click Canvas → **Create Empty** child → rename it **SpeedControlUI**
3. Add component: `SpeedControlUI` script
4. **No Inspector fields to assign** — reads `GameManager.Instance.TickSystem` in `Start()`

The panel positions itself top-left automatically. Buttons: `||` (pause), `1×`, `2×`, `5×`. Active speed highlights gold.

---

## Phase C — Civil War Civ Spawning

**No scene wiring needed.** All changes are code-only.

### What changed

| File | Change |
|---|---|
| `GameEvents.cs` | Added `NewCivSpawnedEvent { int CivId }` |
| `CivilizationManager.cs` | Extended color/name arrays to 12 entries; added `SpawnRebellionCiv()` |
| `CitizenManager.cs` | Exposed `SeedNewCiv(civ)` as public wrapper around `SeedCiv()` |
| `EraSystem.cs` | Subscribes to `NewCivSpawnedEvent` — sets `eras[0]` on the new civ |
| `GodPowerSystem.cs` | `SparkRebellion` now calls `SpawnRebellionCiv` + `SeedNewCiv` |

### How it works

When **Spark Rebellion** fires on a selected civ:

1. Civ corruption is set to 100 (weakens parent, may trigger CollapseSystem)
2. The farthest ~25% of tiles from the capital are unclaimed from the parent
3. `CivilizationManager.SpawnRebellionCiv()` creates a new `Civilization` with a unique ID, name (`"Rebel " + parentName`), and color from the extended palette
4. Each rebel tile is claimed for the new civ and a `CivExpandedEvent` is published — WorldRenderer auto-paints the territory in the new color
5. `NewCivSpawnedEvent` fires — EraSystem sets the new civ to Stone Age
6. `CitizenManager.SeedNewCiv()` spawns starting citizens and a leader for the new civ
7. `RebellionEvent` is published with both civ IDs for the EventLog

The new civ immediately enters CivilizationManager's AI tick rotation and behaves like any other civ.

### Known behavior

- The rebel civ starts with `GameSettings.StartingPopulation` citizens (not transferred from the parent)
- The parent keeps its existing citizens but now has fewer tiles — this raises corruption pressure and can cascade into a second collapse
- If you Spark Rebellion twice on the same civ, a second rebel civ spawns with the next available color
- Rebellion civ names are `"Rebel " + parentName` — e.g., `"Rebel Ardent Empire"`

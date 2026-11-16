# Scene Wiring — Citizen Placement System

> Current outstanding steps for the whole scene are tracked in `scene-wiring-checklist.md`.

Implemented after the camera/speed/civil-war session. Citizens are the primitive — the player places individuals, and kingdoms form from clusters.

---

## How it works

1. Player toggles **Place Citizens** in `CivPlacementUI`
2. Each left-click on a land tile places **one citizen**
3. **Click on an owned tile** → citizen joins that kingdom directly
4. **Click on unclaimed tile within 5 tiles of a kingdom's capital** → citizen joins that kingdom
5. **Click on unclaimed tile with no kingdom in range** → a new kingdom forms instantly at that tile; the click's citizen is its first pop
6. Placement mode and normal civ-selection mode are mutually exclusive — `MapInputHandler` yields when placement mode is active

---

## CivPlacementController

**Script:** `Assets/Scripts/GodPowers/CivPlacementController.cs`

Add this component to the same GameObject as **MapInputHandler** (or any active GameObject).

Assign in Inspector:
| Field | Assign to |
|---|---|
| World Map | `WorldMap` component on **WorldSystem** |
| Civ Manager | `CivilizationManager` component |
| Citizen Manager | `CitizenManager` component |

No changes needed to GameManager — `CivPlacementController` is self-contained and subscribes to `PlacementModeChangedEvent` in `Awake()`.

---

## CivPlacementUI

**Script:** `Assets/Scripts/UI/CivPlacementUI.cs`

1. In the **Hierarchy**, expand **Canvas**
2. Right-click Canvas → **Create Empty** → rename **CivPlacementUI**
3. Add component: `CivPlacementUI` script

Assign in Inspector:
| Field | Assign to |
|---|---|
| Civ Manager | `CivilizationManager` component |

The panel positions itself **top-right** automatically. No other setup needed.

### What the panel shows
- **Place Citizens** toggle button (gold when active, dark when inactive)
- **Color swatch + name** — preview of what the *next* new kingdom will look like, based on how many kingdoms currently exist
- **Status text** — brief instructions, visible only when placement mode is active

---

## MapInputHandler (updated — no new wiring)

`MapInputHandler` now subscribes to `PlacementModeChangedEvent` in `Awake()` and skips its normal civ-selection logic while placement mode is active. No Inspector changes needed.

---

## Behavioral notes

- **Proximity radius**: hardcoded at `5f` tiles (distance to capital, not territory edge). Marked with a `// TODO` to move into `GameSettings` after MVP.
- **Territory on spawn**: new kingdoms claim the capital tile plus any unclaimed passable neighbors. Already-owned neighbor tiles are skipped — kingdoms never steal territory from each other during placement.
- **No auto-spawn**: `CivilizationManager.Initialize()` no longer auto-spawns civs. The sim starts with an empty world. The player seeds everything via this tool.
- **Works mid-game**: placement mode can be toggled at any point — before the sim starts or after ticks are running. Newly spawned kingdoms enter the AI tick rotation immediately.
- **New kingdom seeding**: `NewCivSpawnedEvent` triggers `EraSystem` to assign Stone Age. Citizens come only from explicit `AddCitizen` calls (one per click), not from a seeding batch.

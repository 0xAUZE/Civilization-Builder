# Scene Wiring — Consolidated Checklist

Single ordered list of every Editor step still outstanding, **verified against the saved scene**
(`Assets/Scenes/GameManager.unity`) on 2026-06-09. Replaces the need to cross-reference the four
older wiring docs — those remain as background reading on how each feature works.

Work top to bottom. Save the scene (Ctrl+S) when finished, then run Verification.

---

## STATUS UPDATE — all wiring done (2026-11-15), only Play-mode Verification remains

Audited through Unity MCP on 2026-11-15: fix-ups 1–3 below were already applied in the saved
scene/asset. Fix-up 4 was applied by editing the two `tile_0002.png.meta` files directly
(sprite `border` = 5 px on the Thick outline tile, 4 px on the Thin outline tile, measured
from the pixels). Nothing below is outstanding — skip to **Verification**.

Original fix-up list (2026-06-09), kept for history:

1. **UITheme.asset → Font → set to None** — `Unity SDF` (a TMP Examples & Extras demo font)
   was assigned; it renders garbled magenta text. None falls back to LiberationSans SDF.
2. **Dock → Tabs → Label fields** — currently `0`–`4`; the Label is the **text shown on the
   button**. Set: `Powers`, `Place`, `Civ`, `Log`, `World`.
3. **Dock → Tabs → Element 1 → Panel** — empty; drag in the `CivPlacementUI` GameObject.
4. **9-slice borders** — the tiles actually assigned (`Large tiles/Thick outline/tile_0002`
   for Panel Frame, `Large tiles/Thin outline/tile_0002` for Button Frame) have no borders
   set, so they'll stretch instead of slicing. Run Step 4's Sprite Editor procedure on both.

A code bug found in the same session (DockController `??` vs Unity fake-null — see
`lessons-learned.md`) is already fixed; Unity will recompile on focus.

---

## Already done — no action needed

| Item | State |
|---|---|
| `HoverOverlay` under Grid | ✓ Tilemap + Tilemap Renderer, Order in Layer 2 |
| `GodPowerUI`, `EventLogUI`, `CivInfoPanel`, `WorldOverview` under Canvas | ✓ scripts attached (note: the overview GameObject is named `WorldOverview`, script is `WorldOverviewUI`) |
| `WorldMapController` | ✓ recreated, script + both refs assigned |
| `CivPlacementController` on WorldSystem, `CivPlacementUI` under Canvas | ✓ wired |
| `Dock` under Canvas | ✓ created, theme assigned — see fix-ups above |
| Theme slot on all five panels + dock | ✓ assigned |

---

## Step 1 — Delete two dead GameObjects

1. **Canvas → `SpeedControlUI`** — delete it. Its script was removed from the project;
   speed control now lives on the dock (Step 6).
2. **`WorldMapController`** (scene root) — delete it. It's an empty shell: the script was never
   attached, and it carries a stray RectTransform, UI layer, and "Player" tag from however it
   was created. Recreating cleanly in Step 2 is faster than repairing it.

## Step 2 — WorldMapController (camera pan/zoom + hover)

1. Right-click empty Hierarchy space → **Create Empty** → name it `WorldMapController`
2. **Add Component** → `WorldMapController`
3. Inspector:
   - **World Map** → the `WorldMap` component on **WorldSystem**
   - **Hover Overlay Tilemap** → the **HoverOverlay** Tilemap under **Grid**

Controls once wired: middle-mouse drag = pan, scroll = zoom, hover = yellow tile highlight.

## Step 3 — Citizen placement (controller + UI)

1. Select **WorldSystem** → **Add Component** → `CivPlacementController`
   - **World Map** → `WorldMap` on WorldSystem
   - **Civ Manager** → `CivilizationManager` on WorldSystem
   - **Citizen Manager** → `CitizenManager` on WorldSystem
2. Right-click **Canvas** → **Create Empty** → name it `CivPlacementUI` → **Add Component** → `CivPlacementUI`
   - **Civ Manager** → `CivilizationManager` on WorldSystem
   - **Theme** → leave for Step 5

## Step 4 — UITheme frame sprites

1. Project window → `Assets/Art/UI/Tiles/Large tiles/Thick outline/tile_0000.png`
2. Inspector → **Texture Type**: `Sprite (2D and UI)` → **Apply**
3. **Sprite Editor** → drag the four green border handles inward ~10–12 px from each edge
   (just inside the bevel on the 32×32 tile) → **Apply** → close
4. Select `Assets/ScriptableObjects/UITheme.asset`:
   - **Panel Frame** → `tile_0000`
   - **Button Frame** → `tile_0000` (or another sliced tile if preferred)

## Step 5 — Assign the Theme slot on every panel

Drag `UITheme.asset` into the **Theme** Inspector slot on each of:

- `GodPowerUI`
- `CivInfoPanel`
- `EventLogUI`
- `WorldOverview`
- `CivPlacementUI` (created in Step 3)
- `Dock` (created in Step 6 — come back if doing strictly in order)

> Skipping this no longer crashes the game — panels fall back to built-in dark-stone defaults and
> log a console warning — but the tile-framed look needs the asset assigned.

## Step 6 — Dock bar

1. Right-click **Canvas** → **Create Empty** → name it `Dock` → **Add Component** → `DockController`
2. **Theme** → `UITheme.asset`
3. **Tabs** → size **5**:

   | Index | Label  | Panel |
   |---|---|---|
   | 0 | Powers | `GodPowerUI` |
   | 1 | Place  | `CivPlacementUI` |
   | 2 | Civ    | `CivInfoPanel` |
   | 3 | Log    | `EventLogUI` |
   | 4 | World  | `WorldOverview` |

4. **Auto Open On Civ Select** → `CivInfoPanel` (optional; empty = disabled)
5. Leave all five panel GameObjects under Canvas exactly where they are — the dock hides them
   via CanvasGroup at startup and repositions them above the bar at runtime. **Do not reparent.**

## Step 7 — Save the scene

Ctrl+S. (The theme fields only persist once the scene is saved.)

---

## Verification

1. Enter **Play** mode — no compile errors, no NullReference spam, no Safe Mode prompt
2. Console shows **no** "UITheme: no asset assigned" warnings (if it does, a Theme slot was missed)
3. One dock bar at bottom-center; `||` `1×` `2×` `5×` on the left, active speed gold
4. Five tab buttons on the right; clicking a tab opens its panel above the bar (gold button +
   gold top-edge indicator); clicking another swaps; clicking the active tab closes
5. All panels render with the dark-stone tile frame, not flat rectangles
6. Middle-mouse drag pans, scroll zooms, hovering land tiles shows a yellow highlight
7. **Place** tab → toggle Place Citizens → click land tiles: first click spawns a kingdom,
   clicks within 5 tiles of its capital add citizens, distant clicks spawn new kingdoms
8. Click a territory with placement mode off → Civ tab auto-opens with that civ's stats
9. Open the **Log** tab after some events have fired — entries accumulated while hidden are
   present (proves CanvasGroup hiding, not deactivation)
10. God power buttons grey out only when no living civ is selected (powers are free — no energy/cooldowns)
11. Tweak a color on `UITheme.asset` during Play mode — all panels update at once

---

## Background docs (how the features work)

- `scene-wiring-camera-speed-civilwar.md` — camera + civil war internals (Phase B is obsolete)
- `scene-wiring-citizen-placement.md` — placement rules and behavior notes
- `scene-wiring-ui-theme.md` — theme/factory design and 9-slice details
- `scene-wiring-dock.md` — dock design and tab behavior

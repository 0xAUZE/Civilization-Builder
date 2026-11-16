# Scene Wiring — UI Theme

> Current outstanding steps for the whole scene are tracked in `scene-wiring-checklist.md`.

These are the three one-time Editor steps needed after pulling the UITheme/UIFactory update.
The game will compile and run without doing these (panels fall back to flat dark rectangles),
but you won't see the tile-framed dark-stone look until all three are complete.

---

## Step 1 — Set 9-slice border on tile_0000.png

The frame tile needs Unity to know where its corners are so it can resize without stretching.

1. In the **Project** window navigate to:
   `Assets/Art/UI/Tiles/Large tiles/Thick outline/tile_0000.png`
2. Inspector → **Texture Type**: `Sprite (2D and UI)` → **Apply**
3. Click **Sprite Editor**
4. In the Sprite Editor, drag the four **green border handles** inward until each sits just inside the bevel — roughly **10–12 px** from each edge on the 32 × 32 tile
5. Click **Apply** (top-right of Sprite Editor), then close it
6. Repeat for `tile_0001.png` if you want a solid fill variant (optional for now)

> The same steps apply to any tile from the Small tiles or Thin outline sets if you later want to swap variants via the UITheme asset.

---

## Step 2 — Create the UITheme asset

1. In **Project** → `Assets/ScriptableObjects/`, right-click → **Create → CivBuilder → UI Theme**
2. Name it `UITheme`
3. In its **Inspector**:
   - **Panel Frame**: assign `tile_0000` (Large/Thick outline)
   - **Button Frame**: assign the same `tile_0000` (or a different tile if preferred)
   - **Font**: leave empty (uses TMP's default LiberationSans SDF automatically)
   - **Tint values**: the dark-stone defaults are already baked in; tweak freely once you've seen it in play

---

## Step 3 — Assign the theme on every UI panel

In the **Hierarchy**, under **Canvas**, select each of the following GameObjects and drag the `UITheme` asset into the **Theme** Inspector slot:

| GameObject | Component |
|---|---|
| `Dock` | DockController |
| `CivPlacementUI` | CivPlacementUI |
| `GodPowerUI` | GodPowerUI |
| `CivInfoPanel` | CivInfoPanel |
| `EventLogUI` | EventLogUI |
| `WorldOverviewUI` | WorldOverviewUI |

> `SpeedControlUI` has been replaced by the `Dock` GameObject — see `scene-wiring-dock.md`.

---

## Verification

1. Enter **Play** mode
2. All six panels should render with the dark-stone tile frame instead of flat dark rectangles
3. Click speed buttons — the active one turns gold, others stay stone
4. Toggle citizen placement — button turns gold when active, stone when off
5. Select a civ to confirm god power buttons grey out correctly when energy is low
6. Tweak any color in the `UITheme` asset while in Play mode and confirm the change propagates to all panels at once — this proves single-source-of-truth is working

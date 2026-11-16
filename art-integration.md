# Art Integration Guide

Reference for wiring the available UI art into the Phase 10 build.

---

## 1. TextMesh Pro — Setup Tasks

TMP is already installed at `Assets/TextMesh Pro/`. No package work needed.

### One-time setup (do before Phase 10)
- The default font (`LiberationSans SDF`) is already wired as the TMP default — all existing text components use it automatically. No action needed.
- If text looks blurry over the map, apply the **Outline** or **Drop Shadow** material variant instead of the default:
  - Location: `Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF - Outline.mat`
  - Apply via Inspector on the TextMeshProUGUI component → **Font Material** field

### Components to use in Phase 10
| Component | Location | Use for |
|---|---|---|
| `TeleType.cs` | `TextMesh Pro/Examples & Extras/Scripts/TeleType.cs` | Event log entries — typewriter reveal effect |
| `TextMeshProFloatingText.cs` | `TextMesh Pro/Examples & Extras/Scripts/TextMeshProFloatingText.cs` | Phase 9 god power feedback — floating "+Bless" text over territory |
| Text Popup prefab | `TextMesh Pro/Examples & Extras/Prefabs/Text Popup.prefab` | Phase 9 god power confirm dialog |

---

## 2. UI Tilesheets — Import Setup (do before Phase 10)

The tilesheets are individual PNG files in `Assets/Art/UI/Tilesheets/`. They need to be sliced in Unity before they can be used as sprites.

### Step-by-step for each tilemap.png

There are 4 files to process (Large + Small × Thick + Thin outline):

```
Assets/Art/UI/Tilesheets/Large tiles/Thick outline/tilemap.png
Assets/Art/UI/Tilesheets/Large tiles/Thin outline/tilemap.png
Assets/Art/UI/Tilesheets/Small tiles/Thick outline/tilemap.png
Assets/Art/UI/Tilesheets/Small tiles/Thin outline/tilemap.png
```

For each file:
1. Select it in the Project window
2. Inspector → **Texture Type**: `Sprite (2D and UI)`
3. Inspector → **Sprite Mode**: `Multiple`
4. Click **Apply**
5. Click **Sprite Editor** → **Slice** → **Type**: `Grid by Cell Size`
   - Large tiles: Cell size `32 x 32`, Padding `1 x 1`
   - Small tiles: Cell size `16 x 16`, Padding `1 x 1`
6. Click **Slice**, then **Apply** in the Sprite Editor

After slicing, the sprites inside each sheet are addressable individually by name (e.g. `tilemap_0`, `tilemap_1` etc.) in code or via the Inspector.

> **Note:** Pre-sliced individual tiles also exist in `Assets/Art/UI/Tiles/` (tile_0000.png etc.) if you need a specific frame without going through the sheet. Use whichever is more convenient in Phase 10.

---

## 3. Phase 10 UI Art Plan

### Which tiles map to which UI panels

The Large tilesheet (32px) is the primary source for panels. The Small tilesheet (16px) handles indicators and compact elements.

#### CivInfo Panel (bottom-left)
- **Border frame**: Large tile — brown/wood square frame variants (rows 1–3 of the sheet)
- **Era badge**: Small tile — small square frame in matching civ color (tint the sprite in Unity)

#### God Power Panel (right side)
- **Border frame**: Large tile — blue/stone square frame variants (rows 1–3, blue columns)
- **Divine Energy gauge**: Large tile — horizontal rectangular bar element (row 4–5)
  - Fill the bar by masking/scaling a second colored rectangle behind it

#### Event Log (top-left)
- **Container frame**: Large tile — brown/wood frame, taller aspect ratio
- **Entry backgrounds**: Small tile — small rectangular frame per log line
- **Entry text**: TMP with `TeleType.cs` for typewriter reveal on new entries

#### World Overview Panel (already built, top-left)
- Currently pure TMP text — Phase 10 can optionally wrap each civ row in a Small tile frame
- Add a Small colored dot (status indicator) to the left of each civ name for war/famine state

#### God Power Buttons (right panel)
- **Button backgrounds**: Small tile — small square frame, swaps to highlighted variant on hover
- **Power icons**: To be added if icon art is sourced; placeholder = colored square for now

#### Status Indicators (in-panel)
- Small colored dots: war (red), famine (orange), stable (green) — from Small tilesheet rows 2–3
- These go next to civ names in both the World Overview and CivInfo panels

---

## 4. Code Integration Notes for Phase 10

### Loading a sprite from a sliced sheet
```csharp
// Load a specific sliced sprite by name at runtime
Sprite[] sprites = Resources.LoadAll<Sprite>("Art/UI/Tilesheets/Large tiles/Thick outline/tilemap");
// sprites[0] = first tile, sprites[1] = second tile, etc.
```

Or assign directly in the Inspector via the **Image** component's **Source Image** field — click the small circle next to the field and filter by the sheet name.

### 9-slicing for resizable panels
Panel frames should use Unity's **9-slice** feature so they scale to any panel size without stretching the corners:
1. Select the sliced frame sprite in the Project window
2. Open **Sprite Editor** → **Custom Outline** mode → drag the four border handles inward to just inside the corner decorations
3. On the **Image** component in the scene: set **Image Type** to `Sliced`

### Applying civ color tints
The frame sprites are neutral-colored — tint them to match the owning civ at runtime:
```csharp
panelImage.color = new Color(civ.Color.r, civ.Color.g, civ.Color.b, 0.85f);
```

---

## 5. Outstanding Art Gaps

These aren't blocked for any phase but will need sourcing before final polish:

| Gap | Needed for | Notes |
|---|---|---|
| God power icons (6) | Phase 9 / Phase 10 | Bless, Drought, Smite, Incite War, Spark Rebellion, Broker Peace |
| Civ emblem / flag icons | Phase 10 CivInfo panel | Placeholder: colored square with civ initial |
| Resource icons (Food, Gold, Science, Production) | Phase 10 resource bars | Placeholder: colored dot from Small tilesheet |
| Ruins tile sprite | Phase 8+ | Shows on map tiles where a civ collapsed; placeholder: grey terrain tint |

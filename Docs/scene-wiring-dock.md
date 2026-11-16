# Scene Wiring — Dock Controller

> Current outstanding steps for the whole scene are tracked in `scene-wiring-checklist.md`.

These are the one-time Editor steps to wire up the bottom dock bar after pulling the DockController update.
The dock replaces the old `SpeedControlUI` GameObject and becomes the sole positioning authority for all five panels.

---

## Prerequisites

Complete `scene-wiring-ui-theme.md` first (9-slice tile, UITheme asset).

---

## Step 1 — Delete the old SpeedControlUI GameObject

In the **Hierarchy**, under **Canvas**, select the `SpeedControlUI` GameObject and delete it.
Speed control now lives on the dock bar.

---

## Step 2 — Create the Dock GameObject

1. Under **Canvas**, right-click → **Create Empty**, name it `Dock`
2. With `Dock` selected, click **Add Component** → `DockController`
3. In the Inspector, assign the **UITheme** asset to the **Theme** slot

---

## Step 3 — Fill the Tabs array

In the `DockController` Inspector, set **Tabs** size to **5** and fill each entry:

| Index | Label   | Panel GameObject  |
|-------|---------|-------------------|
| 0     | Powers  | `GodPowerUI`      |
| 1     | Place   | `CivPlacementUI`  |
| 2     | Civ     | `CivInfoPanel`    |
| 3     | Log     | `EventLogUI`      |
| 4     | World   | `WorldOverviewUI` |

The labels shown here are suggestions — change them freely.

---

## Step 4 — Assign auto-open (optional)

In the `DockController` Inspector, assign the **Auto Open On Civ Select** slot to the `CivInfoPanel` GameObject.
When the player clicks a territory, the Civ tab will auto-open.
Leave this slot empty to disable the behaviour.

---

## Step 5 — Leave panel GameObjects in place

The five panel GameObjects (`GodPowerUI`, `CivPlacementUI`, etc.) stay under **Canvas** exactly as before.
The dock hides them at startup via CanvasGroup and repositions them above the bar at runtime.
**Do not move or reparent them.**

---

## Verification

1. Enter **Play** mode — no compile errors, no Safe Mode prompt
2. A single dock bar sits at screen bottom-center
3. Left of the bar: `||` `1×` `2×` `5×` speed buttons — active one is gold
4. Right of the bar: five tab buttons separated by a thin line
5. Click a tab → its panel opens above the bar; button turns gold and shows a gold top-edge indicator bar
6. Click another tab → previous panel closes, new one opens (only one at a time)
7. Click the active tab → panel closes
8. Click any territory → Civ tab auto-opens with that civ's stats (if `autoOpenOnCivSelect` assigned)
9. Open the **Log** tab after events fire — entries that accumulated while hidden are present (confirms CanvasGroup hiding, not deactivation)
10. God power buttons still grey out correctly on low energy / cooldown

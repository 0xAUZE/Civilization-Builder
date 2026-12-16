# Lessons Learned — CivilizationBuilder

Running log of design decisions, gotchas, and patterns that aren't obvious from reading the code.

---

## Terminology: "civ" ≠ civilization

**Session:** Citizen placement planning

The word "civ" in conversation means **individual citizen** to the project owner — not a Civilization (kingdom) object. The codebase uses `Civilization` for kingdoms and `Citizen` for individuals, but in spoken/written discussion "civ" always refers to a person.

**Watch for:** Feature requests involving "spawning civs," "placing civs," or "civ behavior" — confirm whether they mean individual citizens or whole kingdoms before designing anything.

---

## Design: primitives → emergent entities

**Session:** Citizen placement planning

The player places individual citizens; kingdoms emerge from clusters. This is the opposite of placing kingdoms directly and then filling them with citizens. The pattern generalizes: always ask whether the player is working with the **primitive** or the **composed entity**.

The proximity radius (5 tiles to capital) is the only parameter controlling when a new cluster forms vs. when a citizen joins an existing one. Simple and tuneable.

---

## Architecture: click mode routing via event

**Session:** Citizen placement implementation

Two MonoBehaviours (`MapInputHandler` and `CivPlacementController`) both listen to left-clicks. Rather than coupling them or using a shared singleton, both subscribe to `PlacementModeChangedEvent`. Each tracks a private `_placementMode` bool and either acts or yields based on its value. Neither knows the other exists.

Pattern: when two systems compete for the same input, route via an event rather than a priority system or method calls.

---

## Architecture: removing auto-spawn to enable player agency

**Session:** Citizen placement implementation

`CivilizationManager.Initialize()` previously auto-spawned N civs on the largest islands. Removing that loop (leaving only the TickEvent subscription) made it trivial to give the player full control. All downstream systems (`ResourceSystem`, `CollapseSystem`, AI, etc.) already guarded against zero civs — `ActiveCivs` returning an empty enumerable is a non-event.

Pattern: before adding a player-facing override for any behavior, check if simply removing the existing automation is cleaner than adding a toggle.

---

## Architecture: don't steal territory during placement

**Session:** Citizen placement implementation

`SpawnNewCiv` claims the capital tile plus passable neighbors. But neighbor tiles might already belong to an adjacent kingdom. The fix: only claim neighbors where `OwnerCivId == -1`. This one guard prevents kingdoms from silently absorbing each other's land during a placement click.

The original `SpawnCiv` helper (now removed) had no such guard because it only ran at startup before any territory existed.

---

## TMP: valid TextAlignmentOptions vertical variants

**Session:** CivPlacementUI compilation error

`TextAlignmentOptions.MidpointLeft` does not exist and will throw `CS0117` at compile time. The correct vertical variants in TextMeshPro are:

| Variant | Meaning |
|---|---|
| `Top` | Aligned to top of text box |
| `Midline` | Vertically centered on the em-square midline |
| `Baseline` | Aligned to the text baseline |
| `Capline` | Aligned to capital letter height |

Each combines with `Left`, `Center`, `Right`, or standalone (e.g. `TextAlignmentOptions.MidlineLeft`, `TextAlignmentOptions.Center`, `TextAlignmentOptions.TopLeft`).

For a label sitting inside a horizontal layout row that should be left-aligned and vertically centered, use `TextAlignmentOptions.MidlineLeft`.

---

## UI: preview helpers on the data owner

**Session:** Citizen placement UI

`CivPlacementUI` needs to show the color and name the *next* new kingdom will receive. Rather than exposing the private `CivColors`/`CivNames` arrays, `CivilizationManager` exposes two one-liners:

```csharp
public Color  GetNextCivColor() => CivColors[_civs.Count % CivColors.Length];
public string GetNextCivName()  => CivNames [_civs.Count % CivNames.Length];
```

The UI subscribes to `NewCivSpawnedEvent` to know when to refresh — it never polls. Pattern: put the "what comes next" logic on the class that owns the sequence, not on the UI.

---

## EventBus: subscription order matters for UI

**Session:** GodPowerSystem / Phase 10 UI

UI MonoBehaviours subscribe in `Awake()`; systems subscribe in `Initialize()` called from `GameManager.Start()`. `Awake()` runs before `Start()`, so UI handlers fire **first** when an event publishes.

If a UI handler reads a system property that is *also* updated by the same event, it will see the stale (pre-event) value. Fix: capture what you need directly from the event struct (`e.CivId`), not from the system property.

---

## Input: New Input System only

**Session:** MapInputHandler bug fix

The project has **New Input System** active in Player Settings. Calling the legacy `UnityEngine.Input` class throws `InvalidOperationException` at runtime (not at compile time).

Always use:
```csharp
using UnityEngine.InputSystem;
Mouse.current.leftButton.wasPressedThisFrame
Mouse.current.position.ReadValue()   // returns Vector2
Mouse.current.scroll.ReadValue().y   // scroll delta
Keyboard.current.spaceKey.wasPressedThisFrame
```

---

## Collapse: double-trigger guard

**Session:** CollapseSystem / Phase 6+8

Two collapse conditions (famine + corruption) can both be true for the same civ in the same tick. Without guards, `TriggerCollapse` fires twice and corrupts territory state.

Always: (1) snapshot `ActiveCivs` into `new List<>` before the loop, (2) add `if (civ.IsCollapsed) return;` at the top of each collapse-check method.

---

## UI: ScriptableObject theme + static factory for shared styling

**Session:** UI theme unification

All six panels were building `Image`, `Button`, and `TextMeshProUGUI` by hand in `Awake()`, each with its own hard-coded color constants. The pattern that fixes this without coupling the panels to each other:

1. **`UITheme` ScriptableObject** — one asset in the project holds every color, font, font size, and sprite reference. One Inspector assignment per panel; all visual tweaks go here.
2. **`UIFactory` static helper** — `ApplyPanel`, `MakeButton`, `MakeToggleButton`, `MakeLabel`. Panels call these in `Awake()` instead of `AddComponent<Image>().color = ...`.

Key design rules that made it work:
- **`MakeToggleButton` uses `Selectable.Transition.None`** so Unity's ColorBlock doesn't fight the caller's manual `img.color` swaps between `buttonNormalTint` and `buttonActiveTint`.
- **`MakeButton` uses `ColorBlock`** (normal/hover/pressed/disabled) for buttons Unity drives — god powers grey out correctly on `interactable = false`.
- **Null-safe fallback in `ApplyPanel`**: if `panelFrame` sprite is unassigned, the panel still runs with a flat colored rectangle. Game never crashes mid-setup.
- **Civ-specific dynamic colors** (`_label.color = civ.Color`) bypass the theme entirely and are set directly on the TMP component — that's intentional.
- **`UITheme` tint × sprite pixels = final color**: the frame tiles are warm brown/parchment. A dark-stone tint value (~0.28–0.30 grey) multiplied against the cream fill produces dark stone. Gold active tint (~0.85, 0.68, 0.18) produces warm stone-gold on click.

---

## C#: never use `??` / `?.` on UnityEngine.Object types

**Session:** Dock wiring debugging

`GetComponent<CanvasGroup>() ?? AddComponent<CanvasGroup>()` broke the dock. In the Editor,
`GetComponent` returns a **"fake null" placeholder** (not a real null reference) when the
component is missing. Unity overloads `==` so `x == null` sees through the placeholder, but
`??` and `?.` are pure C# reference checks and **bypass the overload** — so `??` returned the
placeholder, `AddComponent` never ran, and the first property access threw
`MissingComponentException`, aborting `Awake()` mid-loop. Unity then skips `Start()` for that
component, so the dock never built and no panel was hidden.

Safe idioms:

```csharp
// Component lookup + add:
if (!go.TryGetComponent<CanvasGroup>(out var cg)) cg = go.AddComponent<CanvasGroup>();

// Null checks on any UnityEngine.Object (components, ScriptableObjects, serialized fields):
if (thing == null) ...   // uses Unity's overloaded ==, sees fake null correctly
```

`??`/`?.` are fine on plain C# classes (`TileInfo`, `Civilization`, arrays) — only
UnityEngine.Object descendants have the fake-null behavior. Note: in a built player
`GetComponent` returns real null, so this bug class *works in builds and fails in the Editor*.

---

## TMP: don't use fonts from Examples & Extras

**Session:** Dock wiring debugging

`Unity SDF.asset` (and everything under `Assets/TextMesh Pro/Examples & Extras/`) is demo
content — stylized materials, limited glyph atlases. Assigned as the UITheme font it rendered
garbled magenta text everywhere. Production fonts live in
`Assets/TextMesh Pro/Resources/Fonts & Materials/` (`LiberationSans SDF`), or leave the
UITheme **Font** slot empty — TMP falls back to LiberationSans SDF automatically.

---

## Naval: a released passenger must not be left on water

Citizens aboard a boat stand on the boat's water tile. The first version of `BoatSystem.ReleaseAll` only reset their state to Idle, which was fine for people still walking to the boat but left anyone already aboard standing in the sea. Nothing failed loudly: the walk-home rescue teleported them, and it only showed up as a jump in `CitizenManager.RescueTeleports` (33 in 1,000 ticks, mostly a whole convoy dropped when peace cancelled it while loading). The fix (`BoatSystem.ReleaseOne`) puts aboard passengers ashore beside the boat.

**Lesson:** whenever a state flag is the only thing keeping an entity somewhere it normally can't be (a citizen on water), every exit from that state has to move it as well. A fallback like the rescue can hide this kind of bug, so keep a counter on fallbacks and look into any jump in it.

---

## Testing: the MCP history replay runs the wrong entry

`execute_code` with `action: replay, index: 0` replays history entry 0, which can be a script from an earlier session, not the last one run. It once seeded citizens into a half-built kingdom mid-test. Send the code again rather than replaying it.

---

## WorldMap: approved SetOwner callers

Only these systems may call `WorldMap.SetOwner()`:

| System | Reason |
|---|---|
| `WorldGenerator` | Startup — initial terrain |
| `CivilizationManager` | Civ spawn + territory claim |
| `CollapseSystem` | Tile revert on collapse |
| `DisasterSystem` | Flood damage |
| `GodPowerSystem` | Rebellion tile strip |

Any other system needing to change tile ownership should route through `CivilizationManager` or one of the above.

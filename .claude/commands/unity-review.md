<!--
  HOW TO USE (Claude Code slash command):
    /project:unity-review Assets/Scripts/World/WorldGenerator.cs

  Pass any .cs file path relative to the project root (CivilizationBuilder/).
  Works only inside a Claude Code session opened in this project directory.
-->

Read the file at `$ARGUMENTS` and perform a structured code review. This is C# code for a Unity 6.3 LTS game project (CivilizationBuilder — an idle civilization simulator). Apply all four criteria sections below and return all four sections even if a section has no findings (write "None found" in that case).

---

## Unity API Safety

Check for these patterns — they cause crashes, silent failures, or hard-to-diagnose bugs specific to Unity:

- **Legacy Input class**: Flag any use of `UnityEngine.Input` (e.g. `Input.GetMouseButtonDown`, `Input.mousePosition`, `Input.GetAxis`). This project has the **New Input System** package active in Player Settings — calling the legacy class throws `InvalidOperationException` at runtime. Use `Mouse.current.leftButton.wasPressedThisFrame` and `Mouse.current.position.ReadValue()` instead. Keyboard: `Keyboard.current.spaceKey.wasPressedThisFrame`, etc.
- **Heap allocations in Update / FixedUpdate**: Flag any use of `new`, LINQ methods (`.Where()`, `.Select()`, `.ToList()`, `.Any()`, `.OrderBy()`, etc.), or string concatenation with `+` inside `Update()` or `FixedUpdate()`. These run every frame and create garbage that triggers the GC. Suggest caching results or moving allocation to initialization.
- **GetComponent in Update**: `GetComponent<T>()` called inside `Update()` is expensive. It should be called once in `Awake()` or `Start()` and stored in a field.
- **Missing EventBus unsubscribe**: Any MonoBehaviour that calls `EventBus.Subscribe<T>(...)` in `Awake()`, `Start()`, or `OnEnable()` must call the matching `EventBus.Unsubscribe<T>(...)` in `OnDestroy()` or `OnDisable()`. Missing this causes callbacks to fire on destroyed objects between Editor play sessions, producing null reference exceptions that appear random.
- **Unguarded SerializeField references**: Any `[SerializeField]` field used without a null check will throw `NullReferenceException` if the Inspector slot is left empty. Flag dereferences of serialized fields that have no guard, especially in `Start()` and `Awake()`.
- **FindObjectOfType / FindObjectsOfType**: Extremely expensive — scans every active object. Never call in `Update()`. If called at all, it should be in `Awake()`/`Start()` and the result cached.
- **DontDestroyOnLoad on non-root objects**: `DontDestroyOnLoad(gameObject)` silently does nothing if the GameObject has a parent. It must be called on a root-level object. Flag if called without first checking `transform.parent == null`.
- **ScriptableObject.CreateInstance in hot paths**: Fine at initialization; allocates if called per-frame or per-tick. Flag any `ScriptableObject.CreateInstance<T>()` call inside `Update()`, `FixedUpdate()`, or EventBus tick handlers.
- **Tilemap.SetTile in per-tick or per-frame loops**: Setting tiles every tick on a large map is expensive. Should be batched (flag a dirty set, refresh once per render frame) or limited to changed tiles only.

---

## CivilizationBuilder-Specific Rules

These rules are specific to this project's architecture and patterns:

- **Simulation logic in Update()**: All game simulation (resource calculation, AI decisions, collapse checks) must respond to `TickEvent` via EventBus, not run in `Update()`. Flag any simulation logic that runs in `Update()` — it bypasses the speed multiplier and runs regardless of pause state.
- **TileInfo.Data null risk**: `TileInfo.Data` is null until `WorldGenerator.PopulateMap()` completes. Any system that reads `TileInfo.Data` before the world is generated will null-ref. Flag early access patterns.
- **OwnerCivId == -1 handling**: `-1` means unclaimed. Flag any code that uses `OwnerCivId` as an array index or civ lookup without first checking `!= -1`.
- **GameSettings access**: Magic numeric thresholds (tick counts, ratios, population values) should read from `GameSettings`, not be hardcoded literals. Flag any hardcoded simulation constants that duplicate a `GameSettings` field.
- **CivId consistency**: Civ IDs are assigned by `CivilizationManager` and must be unique. Flag any code that generates or assumes civ IDs outside of `CivilizationManager`.
- **EventBus subscription order**: UI MonoBehaviours subscribe in `Awake()`; game systems subscribe in `Initialize()` called from `GameManager.Start()`. Because `Awake()` runs before `Start()`, UI event handlers fire *before* the corresponding system handler for the same event. A UI `On<Event>` that immediately reads a system property also updated by that event will see the stale (pre-event) value. Fix: track the value locally from the event struct itself, not from the system property. Flag any UI handler that reads a system field set by the same event type.
- **IsCollapsed double-trigger guard**: Any tick loop that calls `TriggerCollapse()` must (1) snapshot `ActiveCivs` into a `new List<>` before the loop, and (2) add `if (civ.IsCollapsed) return;` at the top of each collapse-check method. Two conditions (e.g. famine + corruption) can both be true for the same civ in the same tick — without guards, `TriggerCollapse` fires twice and corrupts territory state.

---

## C# Code Quality

- **Magic numbers**: Literal numeric values used as thresholds, durations, or multipliers that aren't named should be constants or GameSettings fields. Flag them with a suggested name.
- **Method length**: Methods over ~40 lines are candidates for decomposition. Flag any that exceed this and suggest a name for the extracted piece.
- **Repeated logic**: The same operation appearing in two or more places without extraction. Flag it and suggest a helper method name.
- **Mutability**: Data classes (like `TileInfo`, `Civilization`) should not expose setters they don't need. Flag public setters that allow mutation from outside the owning system.
- **Null propagation**: Prefer `?.` and `??` over nested null checks where it improves readability. Flag verbose null guard chains that can be simplified.
- **Readonly correctness**: Fields that are set once (in `Awake`/`Initialize`) and never changed again should be `readonly`. Flag mutable fields that are written only once.

---

## Architecture

- **System coupling**: Systems should communicate via `EventBus`, not direct field references to each other. Flag any MonoBehaviour that holds a direct reference to another system MonoBehaviour and calls methods on it instead of publishing an event.
- **Data vs. behavior**: `WorldMap`, `TileInfo`, and `Civilization` are data containers. Flag any game logic (resource calculation, AI decisions) placed inside these classes — it belongs in the system classes (`ResourceSystem`, `CivAI`, etc.).
- **WorldMap write access**: `WorldMap.SetOwner()` is approved only for: `WorldGenerator` (startup), `CivilizationManager` (civ spawn), `CollapseSystem` (tile revert), `DisasterSystem` (flood damage), and `GodPowerSystem` (rebellion). Flag any other system calling `SetOwner()` directly — new systems should route tile ownership changes through `CivilizationManager` or one of these approved callers.
- **ScriptableObject mutation**: ScriptableObjects (`TerrainData`, `GameSettings`, `EraDefinition`) are shared assets. Flag any runtime code that writes to their fields — changes persist between play sessions in the Editor.

---

## Output Format

Return exactly these four sections:

### Summary
One paragraph. Overall code quality, what the script does well, and the single most important issue to address first.

### Issues
Numbered list. For each issue:
- **Severity**: High / Medium / Low
- **Location**: method name or approximate line
- **Problem**: what is wrong and why it matters in Unity
- **Fix**: concrete corrective action

### Refactoring Opportunities
Suggested extractions, renames, or structural improvements that aren't bugs but would improve clarity or maintainability. Keep each item to one or two sentences.

### Unity Warnings
Any usage that could cause a crash, GC spike, or incorrect behavior specifically in Unity's runtime or Editor. If none, write "None found."

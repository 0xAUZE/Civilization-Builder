<!--
  HOW TO USE (Claude Code slash command):
    /project:new-system ResourceSystem
    /project:new-system MyNewSystem

  Pass the name of the new system class (PascalCase, no .cs extension).
  Claude will generate a complete, wired MonoBehaviour following this project's patterns.
-->

Generate a new MonoBehaviour system class for the CivilizationBuilder project named `$ARGUMENTS`. Follow every convention below exactly — do not add anything not listed, do not omit anything that is listed.

---

## Required structure

```csharp
using UnityEngine;

// One-line summary of what this system does and which tick event(s) it responds to.
public class $ARGUMENTS : MonoBehaviour
{
    // ── Inspector references ──────────────────────────────────────────────────
    [SerializeField] private GameSettings        settings;
    [SerializeField] private CivilizationManager civManager;
    // Add only the additional SerializeFields this system actually needs.
    // Do NOT include references to systems this class doesn't call.

    // ── Private state ─────────────────────────────────────────────────────────
    // Declare fields here. No public mutable state unless queried by UI.

    // ── Lifecycle ─────────────────────────────────────────────────────────────

    public void Initialize()
    {
        EventBus.Subscribe<TickEvent>(OnTick);
        // Add other subscriptions here.
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<TickEvent>(OnTick);
        // Mirror every Subscribe with an Unsubscribe.
    }

    // ── Tick handler ──────────────────────────────────────────────────────────

    private void OnTick(TickEvent e)
    {
        // Snapshot ActiveCivs — never iterate the live collection if this loop
        // could trigger a collapse or modify civ membership mid-iteration.
        foreach (var civ in new List<Civilization>(civManager.ActiveCivs))
            ProcessCiv(civ);
    }

    private void ProcessCiv(Civilization civ)
    {
        // Per-civ logic here.
    }
}
```

## Rules to follow

- `Initialize()` is public and called by `GameManager.Start()` — never use `Start()` or `Awake()` for subscription.
- Every `Subscribe` in `Initialize()` has a matching `Unsubscribe` in `OnDestroy()`.
- Iterate `civManager.ActiveCivs` only via a `new List<>` snapshot when the loop body could collapse a civ.
- Guard any collapse-triggering check with `if (civ.IsCollapsed) return;` at the top.
- Read per-tick totals from `civ.FoodIncome`, `civ.GoldIncome` etc. — never re-sum tile yields (ResourceSystem already did it).
- Never call `UnityEngine.Input` — use `UnityEngine.InputSystem` if input is needed.
- Never write to `ScriptableObject` fields at runtime.
- Publish events via `EventBus.Publish(new SomeEvent(...))` rather than calling other systems directly.
- Add the new system to `GameManager`'s `[Header("Systems")]` block and call `Initialize()` in `Start()` after `collapseSystem.Initialize()`.

## Output format

Return:
1. The complete `.cs` file content, ready to paste into `Assets/Scripts/<Folder>/$ARGUMENTS.cs`
2. The exact two lines to add to `GameManager.cs` (field declaration + Initialize call)
3. A one-sentence description of any Inspector fields the user must assign in Unity

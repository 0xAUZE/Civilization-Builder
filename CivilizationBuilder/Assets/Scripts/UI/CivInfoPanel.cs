using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Top-right panel showing detailed stats for the currently selected civilization.
// Updates on every ResourcesTickedEvent so numbers stay live without per-frame polling.
public class CivInfoPanel : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private CitizenManager      citizenManager;
    [SerializeField] private CitySystem          citySystem;
    [SerializeField] private UITheme             theme;

    private TextMeshProUGUI _label;
    private int _selectedCivId = -1;
    private int[] _deployed = new int[16]; // soldiers on the march per home city id; reused every refresh
    private int _campaignTotal;            // sum of _deployed over the selected civ's cities
    private BoatSystem _boats;             // fetched lazily from GameManager (it may not exist yet in Awake)
    private PathSystem _paths;

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot
        BuildUI();
        EventBus.Subscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Subscribe<ResourcesTickedEvent>(OnResourcesTicked);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Unsubscribe<ResourcesTickedEvent>(OnResourcesTicked);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void BuildUI()
    {
        UIFactory.ApplyPanel(gameObject, theme);

        var vlg = gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.padding               = new RectOffset(10, 10, 8, 8);
        vlg.childControlWidth     = true;
        vlg.childControlHeight    = true;
        vlg.childForceExpandWidth = false;

        var csf = gameObject.AddComponent<ContentSizeFitter>();
        csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        csf.verticalFit   = ContentSizeFitter.FitMode.PreferredSize;

        _label = UIFactory.MakeLabel(transform, "Click a territory\nto inspect a civ.",
                     theme.bodyFontSize, theme.textColor, theme, TextAlignmentOptions.TopLeft);
        _label.textWrappingMode = TextWrappingModes.NoWrap; // replaces obsolete enableWordWrapping
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnCivSelected(CivSelectedEvent e)
    {
        _selectedCivId = e.CivId;
        Refresh();
    }

    private void OnResourcesTicked(ResourcesTickedEvent e) => Refresh();

    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        Refresh(); // update panel if the selected civ just fell
    }

    // ── Display ───────────────────────────────────────────────────────────────

    private void Refresh()
    {
        if (_selectedCivId < 0)
        {
            _label.color = Color.white;
            _label.text  = "Click a territory\nto inspect a civ.";
            return;
        }

        var civ = civManager.GetCiv(_selectedCivId);
        if (civ == null) return;

        if (civ.IsCollapsed)
        {
            _label.color = new Color(civ.Color.r, civ.Color.g, civ.Color.b, 0.5f);
            _label.text  = $"<b>{civ.Name}</b>\n[Collapsed]\nPeak pop: {civ.PeakPopulation:N0}";
            return;
        }

        var    leader      = citizenManager.GetLeader(_selectedCivId);
        string leaderName  = leader?.Name ?? "—";
        // The ruler's character, which sets where corruption is heading; nothing shown without a leader
        string leaderLine  = leader != null ? $"{leaderName} ({GreedWord(leader.TraitGreed)})" : leaderName;
        CountDeployed(civ);
        string warLine     = BuildWarLine(civ);
        string armyLine    = BuildArmyLine(civ);

        // Current corruption and the level it is drifting toward, e.g. "42% → 90%".
        // Once they round to the same whole number the arrow adds nothing, so show one figure.
        int    corruptNow  = Mathf.RoundToInt(civ.Corruption);
        int    corruptGoal = Mathf.RoundToInt(civ.CorruptionTarget);
        string corruption  = corruptNow == corruptGoal ? $"{corruptNow}%" : $"{corruptNow}% → {corruptGoal}%";
        if (civ.Corruption >= 60f) corruption += "  (!)";

        _label.color = civ.Color;
        _label.text  =
            $"<b>{civ.Name}</b>\n" +
            $"Era:         {civ.CurrentEra?.EraName ?? "?"}\n" +
            $"Leader:      {leaderLine}\n" +
            $"Pop:         {civ.Population:N0}  (peak {civ.PeakPopulation:N0})\n" +
            // Net food with an explicit sign ("+0.0;-0.0" = positive format;negative format),
            // followed by the grown/eaten breakdown that produces it
            $"Food:        {civ.FoodIncome:+0.0;-0.0}  (grown {civ.FoodProduction:F1}, eaten {civ.FoodUpkeep:F1})\n" +
            $"Gold:        +{civ.GoldIncome:F1}\n" +
            $"Science:     +{civ.ScienceIncome:F1}  Prod: +{civ.ProductionIncome:F1}\n" +
            $"Corruption:  {corruption}\n" +
            $"{warLine}\n" +
            armyLine +
            BuildFleetLine(civ) +
            BuildJobLine(civ) +
            BuildCityLines(civ, leaderName);
    }

    // Fills _deployed (marching soldiers per home city) and _campaignTotal for this civ.
    private void CountDeployed(Civilization civ)
    {
        _campaignTotal = 0;
        if (citySystem == null || citizenManager == null) return;

        int needed = citySystem.Cities.Count; // city ids are indexes into Cities, so this is big enough
        if (_deployed.Length < needed)
            _deployed = new int[needed * 2];  // grow with headroom; rare, so the allocation is fine
        else
            System.Array.Clear(_deployed, 0, _deployed.Length); // CountDeployedByCity does not clear

        citizenManager.CountDeployedByCity(_deployed);

        foreach (var city in citySystem.Cities)
            if (!city.IsDestroyed && city.CivId == civ.Id)
                _campaignTotal += _deployed[city.Id];
    }

    // "At war with: Avaria, Tolmen", or "At peace"
    private string BuildWarLine(Civilization civ)
    {
        if (civ.AtWarWith.Count == 0) return "At peace";

        var sb = new StringBuilder("At war with: ");
        bool first = true;
        foreach (int enemyId in civ.AtWarWith)
        {
            if (!first) sb.Append(", ");
            first = false;
            sb.Append(civManager.GetCiv(enemyId)?.Name ?? "?"); // ?. guards a civ that no longer exists
        }
        return sb.ToString();
    }

    // "Army:        42 soldiers  (18 on campaign)". No trailing newline: BuildJobLine starts with one.
    private string BuildArmyLine(Civilization civ)
    {
        int soldiers = civ.JobCounts[(int)CitizenJob.Soldier];
        string campaign = (civ.AtWarWith.Count > 0 || _campaignTotal > 0)
            ? $"  ({_campaignTotal:N0} on campaign)" : "";
        return $"Army:        {soldiers:N0} soldiers{campaign}";
    }

    // "\nFleet:       4 ships  (2 at sea, 1 building)". Empty (no line at all) when the kingdom
    // has no boats and no harbour. Starts with "\n" like BuildJobLine, so the army line needs no trailing newline.
    private string BuildFleetLine(Civilization civ)
    {
        if (_boats == null && GameManager.Instance != null) _boats = GameManager.Instance.BoatSystem;
        if (_boats == null) return ""; // naval system not wired: show nothing

        int ships = 0, atSea = 0, building = 0;
        var boats = _boats.Boats;
        for (int i = 0; i < boats.Count; i++) // index loop: foreach over an IReadOnlyList allocates
        {
            var boat = boats[i];
            if (boat.IsRemoved || boat.CivId != civ.Id) continue;
            ships++;
            if (boat.State == BoatState.Sailing || boat.State == BoatState.Returning ||
                boat.State == BoatState.WaitingOffshore) atSea++;
            else if (boat.State == BoatState.Building) building++;
        }

        // A harbour with no boats yet still earns the line ("0 ships")
        bool hasHarbour = false;
        if (citySystem != null)
            foreach (var city in citySystem.Cities)
                if (!city.IsDestroyed && city.CivId == civ.Id && city.HasHarbour) { hasHarbour = true; break; }

        if (ships == 0 && !hasHarbour) return "";

        string detail = "";
        if (atSea > 0 || building > 0)
        {
            detail = "  (";
            if (atSea > 0) detail += $"{atSea} at sea";
            if (atSea > 0 && building > 0) detail += ", ";
            if (building > 0) detail += $"{building} building";
            detail += ")";
        }
        return $"\nFleet:       {ships:N0} {(ships == 1 ? "ship" : "ships")}{detail}";
    }

    // One word for a ruler's greed (0–1), split into rough thirds
    private static string GreedWord(float greed) =>
        greed < 0.34f ? "just" : greed < 0.67f ? "worldly" : "greedy";

    // Head-count per job across the kingdom, e.g. "Farm 120  Labour 300 … Idle 45"
    private static string BuildJobLine(Civilization civ)
    {
        var sb = new StringBuilder("\nJobs:  ");
        // Start at 1 to list the real jobs first; index 0 (Idle = unemployed) goes last
        for (int j = 1; j < CitizenJobs.Count; j++)
            sb.Append($"{CitizenJobs.Labels[j]} {civ.JobCounts[j]:N0}   ");
        sb.Append($"{CitizenJobs.Labels[0]} {civ.JobCounts[0]:N0}");
        return sb.ToString();
    }

    // One line per city: governor, residents, and average loyalty. "(!)" marks a city
    // in unrest — below the secession threshold, so its prince may break away.
    private string BuildCityLines(Civilization civ, string leaderName)
    {
        if (citySystem == null) return "";

        if (_paths == null && GameManager.Instance != null) _paths = GameManager.Instance.PathSystem;
        // Landmass of the capital; a city on a different one is overseas. -1 = unknown, so tag nothing.
        int homeLand = _paths != null ? _paths.GetLandmass(civ.Capital) : -1;

        var sb = new StringBuilder("\nCities:");
        foreach (var city in citySystem.Cities)
        {
            if (city.IsDestroyed || city.CivId != civ.Id) continue;

            string governor = city.IsCapital
                ? $"King {leaderName}"
                : $"Prince {city.Governor?.Name ?? "—"}";
            string unrest = city.UnrestSweeps > 0 ? "  (!)" : "";

            // Soldiers from this city currently marching (guard: id could outrun the cached array)
            int deployedHere = city.Id < _deployed.Length ? _deployed[city.Id] : 0;
            string army = deployedHere > 0 ? $"  army out {deployedHere}" : "";

            // Red TMP rich-text tag; </color> restores the civ colour set on the whole label
            string siege = "";
            if (city.UnderAttack)
            {
                // Live siege: name the capturer and show the meter once one is known
                string attacker = city.CapturingCivId != -1
                    ? civManager.GetCiv(city.CapturingCivId)?.Name
                    : null;
                siege = attacker != null
                    ? $"  <color=#FF4444>BESIEGED by {attacker} {city.CaptureProgress:F0}%</color>"
                    : "  <color=#FF4444>BESIEGED</color>";
            }
            else if (city.CaptureProgress > 0f)
            {
                // Besiegers have left, so the meter is draining back down
                siege = $"  <color=#FFAA44>siege lifting {city.CaptureProgress:F0}%</color>";
            }

            // Plain-text tags (no glyphs, so any font works)
            string harbour  = city.HasHarbour ? " [harbour]" : "";
            int    land     = _paths != null ? _paths.GetLandmass(city.Tile) : -1;
            string overseas = (homeLand >= 0 && land >= 0 && land != homeLand) ? " [overseas]" : "";

            sb.Append($"\n {(city.IsCapital ? "*" : "-")} {city.Name}{harbour}{overseas} — {governor}" +
                      $"   pop {city.Population:N0}   loyalty {city.Loyalty:F0}%{unrest}{army}{siege}");
        }
        return sb.ToString();
    }
}

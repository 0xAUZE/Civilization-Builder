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
        string warLine     = civ.AtWarWith.Count > 0 ? $"At war  ({civ.AtWarWith.Count})" : "At peace";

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
            $"{warLine}" +
            BuildJobLine(civ) +
            BuildCityLines(civ, leaderName);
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

        var sb = new StringBuilder("\nCities:");
        foreach (var city in citySystem.Cities)
        {
            if (city.IsDestroyed || city.CivId != civ.Id) continue;

            string governor = city.IsCapital
                ? $"King {leaderName}"
                : $"Prince {city.Governor?.Name ?? "—"}";
            string unrest = city.UnrestSweeps > 0 ? "  (!)" : "";

            sb.Append($"\n {(city.IsCapital ? "*" : "-")} {city.Name} — {governor}" +
                      $"   pop {city.Population:N0}   loyalty {city.Loyalty:F0}%{unrest}");
        }
        return sb.ToString();
    }
}

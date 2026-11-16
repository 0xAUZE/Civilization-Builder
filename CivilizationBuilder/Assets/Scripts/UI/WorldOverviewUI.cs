using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Dock panel showing each civ's population and per-tick resource income.
// Adds one TMP row per civ as civs appear (the world starts empty; civs are created
// by player placement and civil wars), refreshing on every ResourcesTickedEvent.
public class WorldOverviewUI : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private UITheme             theme;

    // List<T> (not an array) because the number of civs changes during play
    private readonly List<TextMeshProUGUI> _labels = new();
    private TextMeshProUGUI _emptyLabel; // shown until the first civ exists

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot

        // Auto-add layout components so the panel self-sizes to its text content
        UIFactory.ApplyPanel(gameObject, theme);

        if (!TryGetComponent<VerticalLayoutGroup>(out var vlg))
            vlg = gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.childAlignment         = TextAnchor.UpperLeft;
        vlg.spacing                = 4f;
        vlg.padding                = new RectOffset(8, 8, 8, 8);
        vlg.childForceExpandWidth  = false;
        vlg.childForceExpandHeight = false;
        vlg.childControlWidth      = true;
        vlg.childControlHeight     = true;

        if (!TryGetComponent<ContentSizeFitter>(out var csf))
            csf = gameObject.AddComponent<ContentSizeFitter>();
        csf.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        csf.verticalFit   = ContentSizeFitter.FitMode.PreferredSize;

        // Built up front so the panel has content (and a sensible size) before any civ exists
        _emptyLabel = UIFactory.MakeLabel(transform, "No civilizations yet — use the Place tab to seed one.",
                          theme.bodyFontSize, theme.mutedTextColor, theme, TextAlignmentOptions.TopLeft);

        EventBus.Subscribe<ResourcesTickedEvent>(OnResourcesTicked);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<ResourcesTickedEvent>(OnResourcesTicked);
    }

    private void OnResourcesTicked(ResourcesTickedEvent e) => Refresh();

    private void Refresh()
    {
        // Civs are created at any time now (player placement, civil wars), so grow the
        // row list whenever AllCivs has more entries than we have labels. Civs are never
        // removed from AllCivs (only flagged collapsed), so indices stay aligned.
        while (_labels.Count < civManager.AllCivs.Count)
        {
            _labels.Add(UIFactory.MakeLabel(transform, "", theme.bodyFontSize, theme.textColor, theme,
                            TextAlignmentOptions.TopLeft));
        }

        // The placeholder row is only visible while the world is empty
        _emptyLabel.gameObject.SetActive(_labels.Count == 0);

        for (int i = 0; i < _labels.Count; i++)
        {
            var civ = civManager.AllCivs[i];
            if (civ.IsCollapsed)
            {
                // Dim the color so collapsed civs visually recede
                _labels[i].color = new Color(civ.Color.r, civ.Color.g, civ.Color.b, 0.35f);
                _labels[i].text  = $"{civ.Name} [Collapsed]   Peak pop {civ.PeakPopulation:N0}";
            }
            else
            {
                _labels[i].color = civ.Color;
                // Food is net income and can be negative: "+0.0;-0.0" is a custom format with a
                // positive section and a negative section, so the sign is always shown correctly
                _labels[i].text  =
                    $"{civ.Name} [{civ.CurrentEra?.EraName ?? "?"}]   Pop {civ.Population:N0}" +
                    $"   Food {civ.FoodIncome:+0.0;-0.0}   Gold +{civ.GoldIncome:F1}" +
                    $"   Sci +{civ.ScienceIncome:F1}";
            }
        }
    }
}

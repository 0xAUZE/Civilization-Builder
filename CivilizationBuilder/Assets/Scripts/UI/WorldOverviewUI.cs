using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Corner panel showing each civ's population and per-tick resource income.
// Lazy-builds one TMP row per civ on the first ResourcesTickedEvent so civs
// are guaranteed to exist (GameManager.Start runs before the first tick fires).
public class WorldOverviewUI : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private UITheme             theme;

    private TextMeshProUGUI[] _labels;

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

        EventBus.Subscribe<ResourcesTickedEvent>(OnResourcesTicked);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<ResourcesTickedEvent>(OnResourcesTicked);
    }

    private void OnResourcesTicked(ResourcesTickedEvent e)
    {
        if (_labels == null) BuildLabels();
        Refresh();
    }

    private void BuildLabels()
    {
        int count = civManager.AllCivs.Count;
        _labels   = new TextMeshProUGUI[count];

        for (int i = 0; i < count; i++)
        {
            _labels[i] = UIFactory.MakeLabel(transform, "", theme.bodyFontSize, theme.textColor, theme,
                             TextAlignmentOptions.TopLeft);
        }
    }

    private void Refresh()
    {
        for (int i = 0; i < _labels.Length; i++)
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
                _labels[i].text  =
                    $"{civ.Name} [{civ.CurrentEra?.EraName ?? "?"}]   Pop {civ.Population:N0}" +
                    $"   Food +{civ.FoodIncome:F1}   Gold +{civ.GoldIncome:F1}" +
                    $"   Sci +{civ.ScienceIncome:F1}";
            }
        }
    }
}

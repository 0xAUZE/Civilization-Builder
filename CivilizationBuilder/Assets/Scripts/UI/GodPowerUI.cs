using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Bottom-center panel: selected civ name, Divine Energy, and one button per god power.
// Buttons grey out when energy is insufficient or the power is on cooldown.
public class GodPowerUI : MonoBehaviour
{
    [SerializeField] private GodPowerSystem      godPowerSystem;
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private UITheme             theme;

    private TextMeshProUGUI _civLabel;
    private Button[]        _buttons;

    // Track selected civ locally to avoid EventBus subscription-order dependency.
    private int _selectedCivId = -1;

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot
        BuildUI();
        EventBus.Subscribe<ResourcesTickedEvent>(OnTicked);
        EventBus.Subscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<ResourcesTickedEvent>(OnTicked);
        EventBus.Unsubscribe<CivSelectedEvent>(OnCivSelected);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
    }

    private void BuildUI()
    {
        UIFactory.ApplyPanel(gameObject, theme);

        var vlg                    = gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.childAlignment         = TextAnchor.UpperCenter;
        vlg.spacing                = 4f;
        vlg.padding                = new RectOffset(10, 10, 6, 8);
        vlg.childForceExpandWidth  = false;
        vlg.childForceExpandHeight = false;
        vlg.childControlWidth      = true;
        vlg.childControlHeight     = true;

        var csf               = gameObject.AddComponent<ContentSizeFitter>();
        csf.horizontalFit     = ContentSizeFitter.FitMode.PreferredSize;
        csf.verticalFit       = ContentSizeFitter.FitMode.PreferredSize;

        _civLabel = UIFactory.MakeLabel(transform, "Click a territory to select a civ",
                        theme.bodyFontSize, theme.textColor, theme);

        // Horizontal row of power buttons
        var row = new GameObject("Buttons");
        row.transform.SetParent(transform, false);
        var hlg                    = row.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing                = 6f;
        hlg.childForceExpandWidth  = false;
        hlg.childForceExpandHeight = false;
        hlg.childControlWidth      = false;
        hlg.childControlHeight     = false;

        int count = godPowerSystem.PowerCount;
        _buttons  = new Button[count];

        for (int i = 0; i < count; i++)
        {
            int idx = i;
            var (btn, _) = UIFactory.MakeButton(row.transform, godPowerSystem.GetDefinition(i).PowerName,
                               theme, new Vector2(112f, 58f));
            btn.onClick.AddListener(() => godPowerSystem.TryActivate(idx));
            _buttons[i] = btn;
        }
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnTicked(ResourcesTickedEvent e)  => Refresh();
    private void OnCivSelected(CivSelectedEvent e)
    {
        _selectedCivId = e.CivId;
        Refresh();
    }
    private void OnCivCollapsed(CivCollapsedEvent e)
    {
        if (_selectedCivId == e.CivId) _selectedCivId = -1;
        Refresh();
    }

    private void Refresh()
    {
        if (_selectedCivId >= 0)
        {
            var civ = civManager.GetCiv(_selectedCivId);
            _civLabel.text  = civ != null && !civ.IsCollapsed ? civ.Name : "No civ selected";
            _civLabel.color = civ != null ? civ.Color : theme.textColor;
        }
        else
        {
            _civLabel.text  = "Click a territory to select a civ";
            _civLabel.color = theme.textColor;
        }

        // Powers are free and uncapped — buttons grey out only when no living civ is selected
        for (int i = 0; i < _buttons.Length; i++)
            _buttons[i].interactable = godPowerSystem.CanActivate(i);
    }
}

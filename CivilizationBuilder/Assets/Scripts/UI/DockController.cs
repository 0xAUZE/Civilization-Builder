using UnityEngine;
using UnityEngine.UI;

// Class (not struct) so Unity reliably serializes the GameObject reference in the Inspector.
[System.Serializable]
public class DockTab
{
    public string     label;
    public GameObject panel;
}

// Single persistent bottom bar. Left strip = speed control. Right strip = panel tabs.
// Panels are shown/hidden via CanvasGroup so their Awake EventBus subscriptions always run.
public class DockController : MonoBehaviour
{
    [SerializeField] private UITheme    theme;
    [SerializeField] private DockTab[]  tabs;
    [SerializeField] private GameObject autoOpenOnCivSelect; // optional; assign CivInfo panel

    private static readonly float[]  SpeedValues = { 0f, 1f, 2f, 5f };
    private static readonly string[] SpeedLabels = { "||", "1×", "2×", "5×" };

    private const float BarHeight = 48f; // 36px buttons + 6px padding top and bottom

    private TickSystem    _tickSystem;
    private Image[]       _speedImages;
    private int           _speedIndex = 1;   // default: 1×

    private CanvasGroup[] _panelGroups;
    private Image[]       _tabImages;
    private GameObject[]  _tabBars;          // thin gold indicator bars, one per tab button
    private int           _activeTab = -1;

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot

        // Hide all managed panels before anything renders. GameObjects stay active so
        // their own Awake EventBus subscriptions fire and they keep updating while hidden.
        _panelGroups = new CanvasGroup[tabs.Length];
        for (int i = 0; i < tabs.Length; i++)
        {
            if (tabs[i].panel == null) continue;
            // TryGetComponent, NOT `GetComponent() ?? AddComponent()`. In the Editor,
            // GetComponent returns a "fake null" placeholder when the component is missing;
            // `??` only checks reference-null, so it returned the placeholder and the
            // AddComponent never ran — then `cg.alpha` threw MissingComponentException,
            // aborting Awake before any panel was hidden.
            if (!tabs[i].panel.TryGetComponent<CanvasGroup>(out var cg))
                cg = tabs[i].panel.AddComponent<CanvasGroup>();
            cg.alpha          = 0f;
            cg.interactable   = false;
            cg.blocksRaycasts = false;
            _panelGroups[i]   = cg;
        }
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<CivSelectedEvent>(OnCivSelected);
    }

    private void Start()
    {
        _tickSystem = GameManager.Instance.TickSystem;
        BuildBar();
        PositionPanels();
        // Subscribe after BuildBar() so _tabImages/_tabBars are ready before any event fires
        EventBus.Subscribe<CivSelectedEvent>(OnCivSelected);
    }

    // ── UI construction ───────────────────────────────────────────────────────

    private void BuildBar()
    {
        // Anchors at x 0→1 stretch the bar across the full canvas width; sizeDelta.x = 0
        // means "no offset from the anchors", so only the height is fixed.
        var rt              = GetComponent<RectTransform>();
        rt.anchorMin        = new Vector2(0f, 0f);
        rt.anchorMax        = new Vector2(1f, 0f);
        rt.pivot            = new Vector2(0.5f, 0f);
        rt.anchoredPosition = Vector2.zero;
        rt.sizeDelta        = new Vector2(0f, BarHeight);

        UIFactory.ApplyPanel(gameObject, theme);

        var hlg                    = gameObject.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing                = 6f;
        hlg.padding                = new RectOffset(8, 8, 6, 6);
        hlg.childControlWidth      = true;  // size children from their LayoutElements
        hlg.childControlHeight     = true;
        hlg.childForceExpandWidth  = false;
        hlg.childForceExpandHeight = true;
        hlg.childAlignment         = TextAnchor.MiddleCenter;

        BuildSpeedStrip();
        BuildSeparator();
        BuildSpacer();      // flexible gap — pins speed controls left, tabs right
        BuildTabButtons();
    }

    private void BuildSpacer()
    {
        var spacer = new GameObject("Spacer");
        spacer.transform.SetParent(transform, false);
        // flexibleWidth = 1 soaks up all width the fixed-size children don't claim
        spacer.AddComponent<LayoutElement>().flexibleWidth = 1f;
    }

    private void BuildSpeedStrip()
    {
        var strip = new GameObject("SpeedStrip");
        strip.transform.SetParent(transform, false);

        var hlg                    = strip.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing                = 4f;
        hlg.childForceExpandWidth  = false;
        hlg.childForceExpandHeight = true;
        hlg.childAlignment         = TextAnchor.MiddleCenter;

        // LayoutElement with flexibleWidth=0 so the parent HLG respects the strip's intrinsic width
        strip.AddComponent<LayoutElement>().flexibleWidth = 0f;

        _speedImages = new Image[SpeedLabels.Length];
        for (int i = 0; i < SpeedLabels.Length; i++)
        {
            int captured = i;
            var (btn, img, _) = UIFactory.MakeToggleButton(strip.transform, SpeedLabels[i], theme,
                                    new Vector2(44f, 36f));
            btn.onClick.AddListener(() => OnSpeedClicked(captured));
            _speedImages[i] = img;
        }

        RefreshSpeedHighlight();
    }

    private void BuildSeparator()
    {
        var sep = new GameObject("Separator");
        sep.transform.SetParent(transform, false);

        var img   = sep.AddComponent<Image>();
        img.color = new Color(1f, 1f, 1f, 0.15f);

        var le             = sep.AddComponent<LayoutElement>();
        le.preferredWidth  = 2f;
        le.preferredHeight = 36f;
        le.flexibleWidth   = 0f;
    }

    private void BuildTabButtons()
    {
        _tabImages = new Image[tabs.Length];
        _tabBars   = new GameObject[tabs.Length];

        for (int i = 0; i < tabs.Length; i++)
        {
            int captured = i;
            var (btn, img, _) = UIFactory.MakeToggleButton(transform, tabs[i].label, theme,
                                    new Vector2(72f, 36f));
            btn.onClick.AddListener(() => OnTabClicked(captured));
            _tabImages[i] = img;

            // Thin gold bar pinned to the top edge of its button; indicates the active tab
            var bar         = new GameObject("ActiveBar");
            bar.transform.SetParent(btn.transform, false);
            var barRt       = bar.AddComponent<RectTransform>();
            barRt.anchorMin = new Vector2(0f, 1f);
            barRt.anchorMax = new Vector2(1f, 1f);
            barRt.pivot     = new Vector2(0.5f, 1f);
            barRt.offsetMin = new Vector2(4f,  -4f);
            barRt.offsetMax = new Vector2(-4f,  0f);
            bar.AddComponent<Image>().color = theme.buttonActiveTint;
            bar.SetActive(false);
            _tabBars[i] = bar;
        }
    }

    private void PositionPanels()
    {
        // Force layout so rect.height is the real bar height before we offset panels above it
        LayoutRebuilder.ForceRebuildLayoutImmediate(GetComponent<RectTransform>());
        float barH      = GetComponent<RectTransform>().rect.height;
        const float gap = 6f;

        for (int i = 0; i < tabs.Length; i++)
        {
            if (tabs[i].panel == null) continue;
            var rt              = tabs[i].panel.GetComponent<RectTransform>();
            rt.anchorMin        = new Vector2(0.5f, 0f);
            rt.anchorMax        = new Vector2(0.5f, 0f);
            rt.pivot            = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, barH + gap);
        }
    }

    // ── Speed control ─────────────────────────────────────────────────────────

    private void OnSpeedClicked(int index)
    {
        _speedIndex = index;
        _tickSystem.SetSpeed(SpeedValues[index]);
        RefreshSpeedHighlight();
    }

    private void RefreshSpeedHighlight()
    {
        for (int i = 0; i < _speedImages.Length; i++)
            _speedImages[i].color = i == _speedIndex ? theme.buttonActiveTint : theme.buttonNormalTint;
    }

    // ── Tab state machine ─────────────────────────────────────────────────────

    private void OnTabClicked(int index)
    {
        if (_activeTab == index) CloseAll();
        else                     OpenTab(index);
    }

    private void OpenTab(int index)
    {
        for (int i = 0; i < tabs.Length; i++)
            SetTabState(i, i == index);
        _activeTab = index;
    }

    private void CloseAll()
    {
        for (int i = 0; i < tabs.Length; i++)
            SetTabState(i, false);
        _activeTab = -1;
    }

    private void SetTabState(int i, bool open)
    {
        if (_panelGroups[i] != null)
        {
            _panelGroups[i].alpha          = open ? 1f : 0f;
            _panelGroups[i].interactable   = open;
            _panelGroups[i].blocksRaycasts = open;
        }
        _tabImages[i].color = open ? theme.buttonActiveTint : theme.buttonNormalTint;
        _tabBars[i].SetActive(open);
    }

    // ── Auto-open on civ selection ────────────────────────────────────────────

    private void OnCivSelected(CivSelectedEvent e)
    {
        if (autoOpenOnCivSelect == null) return;
        for (int i = 0; i < tabs.Length; i++)
        {
            if (tabs[i].panel == autoOpenOnCivSelect)
            {
                OpenTab(i);
                return;
            }
        }
    }
}

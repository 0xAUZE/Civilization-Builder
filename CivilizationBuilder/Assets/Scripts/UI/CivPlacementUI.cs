using UnityEngine;
using UnityEngine.UI;
using TMPro;

// Small panel anchored top-right. Toggles citizen placement mode and previews
// the color and name the next new kingdom will receive when it forms.
public class CivPlacementUI : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private UITheme             theme;

    private bool            _active;
    private Image           _toggleBtnImage;
    private Image           _swatchImage;
    private TextMeshProUGUI _nameLabel;
    private TextMeshProUGUI _statusLabel;

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot
        EventBus.Subscribe<NewCivSpawnedEvent>(OnNewCivSpawned);
        BuildUI();
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<NewCivSpawnedEvent>(OnNewCivSpawned);
    }

    // ── UI construction ───────────────────────────────────────────────────────

    private void BuildUI()
    {
        GetComponent<RectTransform>().sizeDelta = new Vector2(180f, 116f);

        UIFactory.ApplyPanel(gameObject, theme);

        var vlg                    = gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.spacing                = 4f;
        vlg.padding                = new RectOffset(6, 6, 6, 6);
        vlg.childForceExpandWidth  = true;
        vlg.childForceExpandHeight = false;
        vlg.childAlignment         = TextAnchor.UpperCenter;

        BuildToggleButton();
        BuildPreviewRow();
        BuildStatusLabel();

        RefreshPreview();
        RefreshStatus();
    }

    private void BuildToggleButton()
    {
        var (btn, img, _) = UIFactory.MakeToggleButton(
            transform, "Place Citizens", theme, new Vector2(0f, 32f));
        btn.onClick.AddListener(OnToggle);
        _toggleBtnImage = img;
    }

    private void BuildPreviewRow()
    {
        var row = new GameObject("Preview");
        row.transform.SetParent(transform, false);

        var rt       = row.AddComponent<RectTransform>();
        rt.sizeDelta = new Vector2(0f, 28f);

        var hlg                    = row.AddComponent<HorizontalLayoutGroup>();
        hlg.spacing                = 6f;
        hlg.padding                = new RectOffset(2, 2, 2, 2);
        hlg.childForceExpandWidth  = false;
        hlg.childForceExpandHeight = true;
        hlg.childAlignment         = TextAnchor.MiddleLeft;

        // Color swatch — shows the raw civ color, no theme tint
        var swatchGo         = new GameObject("Swatch");
        swatchGo.transform.SetParent(row.transform, false);
        var swatchLe         = swatchGo.AddComponent<LayoutElement>();
        swatchLe.preferredWidth  = 22f;
        swatchLe.preferredHeight = 22f;
        swatchLe.flexibleWidth   = 0f;
        _swatchImage = swatchGo.AddComponent<Image>();

        // Kingdom name — themed label with flex width
        _nameLabel = UIFactory.MakeLabel(
            row.transform, "", theme.smallFontSize, theme.mutedTextColor, theme,
            TextAlignmentOptions.MidlineLeft);
        _nameLabel.gameObject.AddComponent<LayoutElement>().flexibleWidth = 1f;
    }

    private void BuildStatusLabel()
    {
        _statusLabel = UIFactory.MakeLabel(
            transform, string.Empty, theme.smallFontSize, theme.mutedTextColor, theme,
            TextAlignmentOptions.TopLeft);
        _statusLabel.textWrappingMode = TextWrappingModes.Normal; // replaces obsolete enableWordWrapping
        _statusLabel.GetComponent<RectTransform>().sizeDelta = new Vector2(0f, 42f);
    }

    // ── Toggle ────────────────────────────────────────────────────────────────

    private void OnToggle()
    {
        _active             = !_active;
        _toggleBtnImage.color = _active ? theme.buttonActiveTint : theme.buttonNormalTint;
        EventBus.Publish(new PlacementModeChangedEvent(_active));
        RefreshStatus();
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    // A new kingdom formed — update the color/name preview for the next one
    private void OnNewCivSpawned(NewCivSpawnedEvent e) => RefreshPreview();

    // ── Refresh ───────────────────────────────────────────────────────────────

    private void RefreshPreview()
    {
        _swatchImage.color = civManager.GetNextCivColor();
        _nameLabel.text    = civManager.GetNextCivName();
    }

    private void RefreshStatus()
    {
        _statusLabel.text = _active
            ? "Click land tiles.\nNearby kingdoms\nabsorb citizens."
            : string.Empty;
    }
}

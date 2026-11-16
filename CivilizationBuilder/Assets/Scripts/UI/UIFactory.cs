using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Static helpers that construct styled UI elements from a UITheme.
// All panel Awake() builders call these instead of building Image/Button/TMP by hand.
public static class UIFactory
{
    // Adds an Image to host styled as a panel background. If panelFrame is unassigned,
    // falls back to a flat colored rect so the game runs before the Editor setup is complete.
    public static Image ApplyPanel(GameObject host, UITheme t)
    {
        var img   = host.AddComponent<Image>();
        img.color = t.panelTint;
        if (t.panelFrame != null)
        {
            img.sprite = t.panelFrame;
            img.type   = Image.Type.Sliced;
        }
        return img;
    }

    // A button managed by Unity's ColorBlock: hover, press, and disabled states are automatic.
    // Use for buttons whose active/inactive state Unity drives (GodPowerUI power buttons).
    public static (Button btn, TextMeshProUGUI label) MakeButton(
        Transform parent, string text, UITheme t, Vector2 size)
    {
        var go = new GameObject(text);
        go.transform.SetParent(parent, false);

        var rt       = go.AddComponent<RectTransform>();
        rt.sizeDelta = size;

        var img   = go.AddComponent<Image>();
        img.color = t.buttonNormalTint;
        if (t.buttonFrame != null)
        {
            img.sprite = t.buttonFrame;
            img.type   = Image.Type.Sliced;
        }

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        var cb = btn.colors;
        cb.normalColor      = t.buttonNormalTint;
        cb.highlightedColor = t.buttonHoverTint;
        cb.pressedColor     = t.buttonPressedTint;
        cb.disabledColor    = t.buttonDisabledTint;
        btn.colors = cb;

        ApplySizeAsLayout(go, size);
        return (btn, MakeBtnLabel(go.transform, text, t));
    }

    // A toggle button with Transition.None so the caller swaps image.color freely
    // between theme.buttonNormalTint and theme.buttonActiveTint on state changes.
    public static (Button btn, Image image, TextMeshProUGUI label) MakeToggleButton(
        Transform parent, string text, UITheme t, Vector2 size)
    {
        var go = new GameObject(text);
        go.transform.SetParent(parent, false);

        var rt       = go.AddComponent<RectTransform>();
        rt.sizeDelta = size;

        var img   = go.AddComponent<Image>();
        img.color = t.buttonNormalTint;
        if (t.buttonFrame != null)
        {
            img.sprite = t.buttonFrame;
            img.type   = Image.Type.Sliced;
        }

        var btn = go.AddComponent<Button>();
        btn.targetGraphic = img;
        btn.transition    = Selectable.Transition.None; // caller manages color manually

        ApplySizeAsLayout(go, size);
        return (btn, img, MakeBtnLabel(go.transform, text, t));
    }

    // A standalone text label for use inside layout groups.
    // RT sizing is left to the layout group; callers can configure it further if needed.
    public static TextMeshProUGUI MakeLabel(
        Transform parent, string text, float size, Color color, UITheme t,
        TextAlignmentOptions alignment = TextAlignmentOptions.Center)
    {
        var go = new GameObject("Label");
        go.transform.SetParent(parent, false);
        var tmp       = go.AddComponent<TextMeshProUGUI>();
        tmp.text      = text;
        tmp.fontSize  = size;
        tmp.color     = color;
        tmp.alignment = alignment;
        if (t?.font != null) tmp.font = t.font;
        return tmp;
    }

    // ── Private ───────────────────────────────────────────────────────────────

    // Layout groups that control child sizes ignore RectTransform.sizeDelta — they only
    // read LayoutElement. Mirror the requested size there so buttons hold their size both
    // standalone and inside any layout group. 0 on an axis = let the group decide.
    private static void ApplySizeAsLayout(GameObject go, Vector2 size)
    {
        var le = go.AddComponent<LayoutElement>();
        if (size.x > 0f) { le.preferredWidth  = size.x; le.flexibleWidth  = 0f; }
        if (size.y > 0f) { le.preferredHeight = size.y; le.flexibleHeight = 0f; }
    }

    // Button-specific label: anchored to fill the button rect with a small inset.
    private static TextMeshProUGUI MakeBtnLabel(Transform parent, string text, UITheme t)
    {
        var go = new GameObject("Label");
        go.transform.SetParent(parent, false);

        var rt       = go.AddComponent<RectTransform>();
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = new Vector2(4f, 4f);
        rt.offsetMax = new Vector2(-4f, -4f);

        var tmp              = go.AddComponent<TextMeshProUGUI>();
        tmp.text             = text;
        tmp.fontSize         = t.buttonFontSize;
        tmp.color            = t.textColor;
        tmp.alignment        = TextAlignmentOptions.Center;
        tmp.textWrappingMode = TextWrappingModes.Normal; // replaces obsolete enableWordWrapping
        if (t.font != null) tmp.font = t.font;
        return tmp;
    }
}

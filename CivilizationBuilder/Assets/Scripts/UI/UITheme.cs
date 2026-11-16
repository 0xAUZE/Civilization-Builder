using TMPro;
using UnityEngine;

// Single source of truth for UI visuals. Assign one instance in every panel's Inspector.
// Dark-stone defaults are baked in; tweak from the asset in Project → ScriptableObjects/UITheme.
[CreateAssetMenu(menuName = "CivBuilder/UI Theme")]
public class UITheme : ScriptableObject
{
    [Header("Sprites")]
    public Sprite panelFrame;   // 9-sliced frame for panel backgrounds
    public Sprite buttonFrame;  // 9-sliced frame for button backgrounds

    [Header("Font")]
    public TMP_FontAsset font;  // null → TMP default (LiberationSans SDF)

    [Header("Panel")]
    public Color panelTint = new Color(0.22f, 0.23f, 0.26f, 0.92f);

    [Header("Buttons")]
    public Color buttonNormalTint   = new Color(0.30f, 0.31f, 0.35f, 1f);
    public Color buttonHoverTint    = new Color(0.42f, 0.43f, 0.50f, 1f);
    public Color buttonPressedTint  = new Color(0.18f, 0.19f, 0.22f, 1f);
    public Color buttonDisabledTint = new Color(0.18f, 0.18f, 0.20f, 0.50f);
    public Color buttonActiveTint   = new Color(0.85f, 0.68f, 0.18f, 1f); // gold for active/selected state

    [Header("Text")]
    public Color textColor      = Color.white;
    public Color mutedTextColor = new Color(0.70f, 0.70f, 0.72f, 1f);
    public Color accentColor    = new Color(0.90f, 0.85f, 0.30f, 1f); // gold for energy labels, headers

    [Header("Font Sizes")]
    public float bodyFontSize   = 13f;
    public float smallFontSize  = 11f;
    public float buttonFontSize = 12f;

    // Shared fallback instance, created lazily on first use. `static` means one copy
    // for the whole app domain, so all panels with an empty slot share the same object.
    private static UITheme _runtimeDefault;

    // Returns the assigned theme, or a default-valued instance when the Inspector slot
    // was left empty. Lets the game run before scene wiring is complete instead of
    // throwing NullReferenceException in every panel's Awake().
    public static UITheme OrDefault(UITheme assigned)
    {
        if (assigned != null) return assigned;
        if (_runtimeDefault == null)
        {
            // CreateInstance (not `new`) — ScriptableObjects must be created through
            // Unity so engine-side bookkeeping happens; field initializers above
            // give it the baked-in dark-stone values.
            _runtimeDefault = CreateInstance<UITheme>();
            Debug.LogWarning("UITheme: no asset assigned in the Inspector — using built-in defaults. " +
                             "Assign Assets/ScriptableObjects/UITheme.asset for the framed look.");
        }
        return _runtimeDefault;
    }
}

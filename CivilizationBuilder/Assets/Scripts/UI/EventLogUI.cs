using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Bottom-right panel showing the last 25 notable game events, newest on top.
// Subscribes to all narrative-level events; ignores high-frequency tile events.
public class EventLogUI : MonoBehaviour
{
    [SerializeField] private CivilizationManager civManager;
    [SerializeField] private UITheme             theme;

    private const int MaxEntries = 25;

    private readonly Queue<string> _entries = new();
    private TextMeshProUGUI _label;

    private void Awake()
    {
        theme = UITheme.OrDefault(theme); // tolerate an unassigned Inspector slot
        BuildUI();
        EventBus.Subscribe<WarDeclaredEvent>(OnWarDeclared);
        EventBus.Subscribe<WarEndedEvent>(OnWarEnded);
        EventBus.Subscribe<PeaceMadeEvent>(OnPeaceMade);
        EventBus.Subscribe<PeaceRefusedEvent>(OnPeaceRefused);
        EventBus.Subscribe<CivCollapsedEvent>(OnCivCollapsed);
        EventBus.Subscribe<EraAdvancedEvent>(OnEraAdvanced);
        EventBus.Subscribe<DisasterEvent>(OnDisaster);
        EventBus.Subscribe<LeaderDiedEvent>(OnLeaderDied);
        EventBus.Subscribe<PrinceDiedEvent>(OnPrinceDied);
        EventBus.Subscribe<CitizenPromotedEvent>(OnCitizenPromoted);
        EventBus.Subscribe<GodPowerUsedEvent>(OnGodPowerUsed);
        EventBus.Subscribe<CityFoundedEvent>(OnCityFounded);
        EventBus.Subscribe<CitySecededEvent>(OnCitySeceded);
        EventBus.Subscribe<CityJoinedRebellionEvent>(OnCityJoinedRebellion);
        EventBus.Subscribe<CityLostEvent>(OnCityLost);
        EventBus.Subscribe<CityCapturedEvent>(OnCityCaptured);
        EventBus.Subscribe<CivRelocatedEvent>(OnCivRelocated);
        EventBus.Subscribe<CivTrappedEvent>(OnCivTrapped);
        EventBus.Subscribe<SiegeBegunEvent>(OnSiegeBegun);
        EventBus.Subscribe<CapitalMovedEvent>(OnCapitalMoved);
        EventBus.Subscribe<HarbourBuiltEvent>(OnHarbourBuilt);
        EventBus.Subscribe<ColonyShipSailedEvent>(OnColonyShipSailed);
        EventBus.Subscribe<ArmySailedEvent>(OnArmySailed);
        EventBus.Subscribe<ArmyLandedEvent>(OnArmyLanded);
        EventBus.Subscribe<BoatSunkEvent>(OnBoatSunk);
    }

    private void OnDestroy()
    {
        EventBus.Unsubscribe<WarDeclaredEvent>(OnWarDeclared);
        EventBus.Unsubscribe<WarEndedEvent>(OnWarEnded);
        EventBus.Unsubscribe<PeaceMadeEvent>(OnPeaceMade);
        EventBus.Unsubscribe<PeaceRefusedEvent>(OnPeaceRefused);
        EventBus.Unsubscribe<CivCollapsedEvent>(OnCivCollapsed);
        EventBus.Unsubscribe<EraAdvancedEvent>(OnEraAdvanced);
        EventBus.Unsubscribe<DisasterEvent>(OnDisaster);
        EventBus.Unsubscribe<LeaderDiedEvent>(OnLeaderDied);
        EventBus.Unsubscribe<PrinceDiedEvent>(OnPrinceDied);
        EventBus.Unsubscribe<CitizenPromotedEvent>(OnCitizenPromoted);
        EventBus.Unsubscribe<GodPowerUsedEvent>(OnGodPowerUsed);
        EventBus.Unsubscribe<CityFoundedEvent>(OnCityFounded);
        EventBus.Unsubscribe<CitySecededEvent>(OnCitySeceded);
        EventBus.Unsubscribe<CityJoinedRebellionEvent>(OnCityJoinedRebellion);
        EventBus.Unsubscribe<CityLostEvent>(OnCityLost);
        EventBus.Unsubscribe<CityCapturedEvent>(OnCityCaptured);
        EventBus.Unsubscribe<CivRelocatedEvent>(OnCivRelocated);
        EventBus.Unsubscribe<CivTrappedEvent>(OnCivTrapped);
        EventBus.Unsubscribe<SiegeBegunEvent>(OnSiegeBegun);
        EventBus.Unsubscribe<CapitalMovedEvent>(OnCapitalMoved);
        EventBus.Unsubscribe<HarbourBuiltEvent>(OnHarbourBuilt);
        EventBus.Unsubscribe<ColonyShipSailedEvent>(OnColonyShipSailed);
        EventBus.Unsubscribe<ArmySailedEvent>(OnArmySailed);
        EventBus.Unsubscribe<ArmyLandedEvent>(OnArmyLanded);
        EventBus.Unsubscribe<BoatSunkEvent>(OnBoatSunk);
    }

    private void BuildUI()
    {
        GetComponent<RectTransform>().sizeDelta = new Vector2(280f, 200f);

        UIFactory.ApplyPanel(gameObject, theme);

        _label = UIFactory.MakeLabel(transform, "", theme.smallFontSize, theme.textColor, theme,
                     TextAlignmentOptions.TopLeft);
        var labelRt       = _label.GetComponent<RectTransform>();
        labelRt.anchorMin = Vector2.zero;
        labelRt.anchorMax = Vector2.one;
        labelRt.offsetMin = new Vector2(8f,  6f);
        labelRt.offsetMax = new Vector2(-8f, -6f);
        _label.overflowMode       = TextOverflowModes.Truncate;
        _label.textWrappingMode = TextWrappingModes.Normal; // replaces obsolete enableWordWrapping
    }

    // ── Entry helpers ─────────────────────────────────────────────────────────

    private void Log(string text)
    {
        _entries.Enqueue(text);
        while (_entries.Count > MaxEntries) _entries.Dequeue();
        RebuildText();
    }

    private void RebuildText()
    {
        var arr = _entries.ToArray();
        var sb  = new StringBuilder();
        for (int i = arr.Length - 1; i >= 0; i--)
        {
            if (i < arr.Length - 1) sb.Append('\n');
            sb.Append(arr[i]);
        }
        _label.text = sb.ToString();
    }

    private string CivName(int civId)
    {
        var civ = civManager.GetCiv(civId);
        return civ?.Name ?? $"Civ {civId}";
    }

    // ── Event handlers ────────────────────────────────────────────────────────

    private void OnWarDeclared(WarDeclaredEvent e) =>
        Log($"<color=#FF6666>{CivName(e.AttackerCivId)}</color> declares war on <color=#FF6666>{CivName(e.DefenderCivId)}</color>");

    private void OnWarEnded(WarEndedEvent e) =>
        Log($"<color=#FF6666>{CivName(e.WinnerCivId)}</color> conquers {CivName(e.LoserCivId)}");

    // A sued-for peace names who asked; a stalemate or Broker Peace (SuitorCivId -1) keeps the plain line
    private void OnPeaceMade(PeaceMadeEvent e)
    {
        if (e.SuitorCivId >= 0)
        {
            int other = e.SuitorCivId == e.CivAId ? e.CivBId : e.CivAId; // whoever didn't sue accepted
            Log($"<color=#88DD88>{CivName(e.SuitorCivId)}</color> sues for peace — " +
                $"<color=#88DD88>{CivName(other)}</color> accepts");
        }
        else
        {
            Log($"<color=#88DD88>{CivName(e.CivAId)}</color> and <color=#88DD88>{CivName(e.CivBId)}</color> make peace");
        }
    }

    private void OnPeaceRefused(PeaceRefusedEvent e) =>
        Log($"<color=#FF9944>{CivName(e.SuitorCivId)}</color> sues for peace — " +
            $"<color=#FF6666>{CivName(e.RefuserCivId)}</color> refuses");

    private void OnCivCollapsed(CivCollapsedEvent e) =>
        Log($"<color=#888888>{CivName(e.CivId)}</color> collapses <color=#888888>({e.Reason})</color>");

    private void OnEraAdvanced(EraAdvancedEvent e) =>
        Log($"<color=#AADDFF>{CivName(e.CivId)}</color> enters the <color=#AADDFF>{e.NewEraName}</color>");

    // IsNullOrEmpty (not just == "") because a default(DisasterEvent) would carry a null Detail
    private void OnDisaster(DisasterEvent e) =>
        Log(string.IsNullOrEmpty(e.Detail)
            ? $"<color=#FF9944>{e.DisasterName}</color> strikes {CivName(e.CivId)}"
            : $"<color=#FF9944>{e.DisasterName}</color> strikes {CivName(e.CivId)} — {e.Detail}");

    private void OnLeaderDied(LeaderDiedEvent e)
    {
        if (string.IsNullOrEmpty(e.SuccessorName))
            Log($"{e.LeaderName} dies — {CivName(e.CivId)} has no successor");
        else
            Log($"{e.LeaderName} dies — {e.SuccessorName} leads {CivName(e.CivId)}");
    }

    private void OnPrinceDied(PrinceDiedEvent e) =>
        Log($"Prince {e.PrinceName} of {CivName(e.CivId)} has died of old age");

    // Only log Priest promotions — Leader promotions are redundant with LeaderDiedEvent.
    private void OnCitizenPromoted(CitizenPromotedEvent e)
    {
        if (e.Role == "Priest")
            Log($"{e.NotableName} becomes Priest of {CivName(e.CivId)}");
    }

    private void OnGodPowerUsed(GodPowerUsedEvent e)
    {
        string target = e.TargetCivId >= 0 ? CivName(e.TargetCivId) : "the world";
        Log($"<color=#DDAAFF>God: {e.PowerName}</color> upon {target}");
    }

    // Settlers who came by sea get the "colony" wording
    private void OnCityFounded(CityFoundedEvent e) =>
        Log(e.IsColony
            ? $"{e.FounderName} founds the colony <color=#AADDFF>{e.CityName}</color> for {CivName(e.CivId)}"
            : $"{e.FounderName} founds <color=#AADDFF>{e.CityName}</color> for {CivName(e.CivId)}");

    // Replaces the old RebellionEvent line — a secession always publishes both events,
    // and this one carries the city and prince names.
    private void OnCitySeceded(CitySecededEvent e)
    {
        string who = string.IsNullOrEmpty(e.PrinceName) ? "The people" : $"Prince {e.PrinceName}";
        Log($"<color=#FFCC44>{who} of {e.CityName}</color> breaks from {CivName(e.ParentCivId)} — " +
            $"<color=#FFCC44>{CivName(e.NewCivId)}</color> is born");
    }

    // A further city leaving in the same rebellion. Published after CitySecededEvent, so in
    // this newest-on-top log these lines sit just above the "is born" line.
    private void OnCityJoinedRebellion(CityJoinedRebellionEvent e) =>
        Log($"<color=#FFCC44>{e.CityName}</color> breaks from {CivName(e.ParentCivId)} to join " +
            $"<color=#FFCC44>{CivName(e.NewCivId)}</color>");

    private void OnCityLost(CityLostEvent e) =>
        Log($"<color=#888888>{e.CityName}</color> of {CivName(e.CivId)} is destroyed");

    private void OnCityCaptured(CityCapturedEvent e) =>
        Log($"<color=#FF6666>{CivName(e.ConquerorCivId)}</color> captures " +
            $"{(e.WasCapital ? "the capital " : "")}{e.CityName} from {CivName(e.LoserCivId)}");

    private void OnSiegeBegun(SiegeBegunEvent e) =>
        Log($"<color=#FF9944>{e.CityName}</color> of {CivName(e.CivId)} is besieged by {CivName(e.BesiegerCivId)}");

    private void OnCapitalMoved(CapitalMovedEvent e) =>
        Log($"{CivName(e.CivId)} moves its throne to <color=#AADDFF>{e.CityName}</color>");

    private void OnCivRelocated(CivRelocatedEvent e) =>
        Log($"<color=#AADDFF>{CivName(e.CivId)}</color> descends from the mountains");

    private void OnCivTrapped(CivTrappedEvent e) =>
        Log($"<color=#FF9944>{CivName(e.CivId)}</color> is trapped in the mountains");

    // ── Naval ─────────────────────────────────────────────────────────────────

    private void OnHarbourBuilt(HarbourBuiltEvent e) =>
        Log($"<color=#66CCFF>{CivName(e.CivId)}</color> builds a harbour at {e.CityName}");

    private void OnColonyShipSailed(ColonyShipSailedEvent e) =>
        Log($"<color=#66CCFF>{CivName(e.CivId)}</color> sends {e.Settlers:N0} settlers to sea from {e.PortName}");

    private void OnArmySailed(ArmySailedEvent e) =>
        Log($"<color=#FF9944>{CivName(e.CivId)}</color>'s army sails from {e.HomeCityName} for " +
            $"{e.TargetCityName} of {CivName(e.TargetCivId)} ({e.Soldiers:N0} soldiers)");

    private void OnArmyLanded(ArmyLandedEvent e) =>
        Log($"<color=#FF6666>{CivName(e.CivId)}</color> lands {e.Soldiers:N0} soldiers near " +
            $"{e.TargetCityName} of {CivName(e.TargetCivId)}");

    // Armed ship: warship wording. Unarmed: settlers lost, or an empty hull. " by X" is dropped when the sinker is unknown.
    private void OnBoatSunk(BoatSunkEvent e)
    {
        string by = e.SunkByCivId >= 0 ? $" by {CivName(e.SunkByCivId)}" : "";
        string civ = CivName(e.CivId);
        if (e.WasArmed)
            Log($"<color=#888888>A warship of {civ} is sunk{by} — {e.PassengersLost:N0} drowned</color>");
        else if (e.PassengersLost > 0)
            Log($"<color=#888888>A {civ} ship is sunk{by} — {e.PassengersLost:N0} settlers lost</color>");
        else
            Log($"<color=#888888>An empty {civ} ship is sunk{by}</color>");
    }
}

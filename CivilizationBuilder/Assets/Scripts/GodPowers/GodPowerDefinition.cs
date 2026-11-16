using UnityEngine;

// Designer-facing data for one god power. Logic lives in GodPowerSystem;
// this asset only stores the tunable numbers shown in the Inspector.
[CreateAssetMenu(fileName = "GodPowerDefinition", menuName = "CivilizationBuilder/GodPowerDefinition")]
public class GodPowerDefinition : ScriptableObject
{
    public string PowerName;
    public string Description;
    public int    EffectDurationTicks; // 0 = instant; >0 = timed (e.g. Bless Harvest duration)
}

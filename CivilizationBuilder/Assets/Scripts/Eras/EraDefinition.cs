using UnityEngine;

// Defines one historical era. Create assets via:
// Assets > Create > CivilizationBuilder > EraDefinition
// Assign to EraSystem in order of advancement (Stone Age first).
[CreateAssetMenu(fileName = "EraDefinition", menuName = "CivilizationBuilder/EraDefinition")]
public class EraDefinition : ScriptableObject
{
    public string EraName = "Stone Age";

    [Tooltip("Accumulated science required to advance TO this era. 0 for the starting era.")]
    public int ScienceCost = 0;
}

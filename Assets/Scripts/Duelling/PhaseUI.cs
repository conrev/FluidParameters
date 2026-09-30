using UnityEngine;

public class PhaseUI : MonoBehaviour
{
    [SerializeField]
    private TMPro.TMP_Text iterationText;

    [SerializeField]
    private TMPro.TMP_Text phaseText;

    public void UpdatePhaseUI(Progress progress, string phase)
    {
        iterationText.text = $"{progress.current}/{progress.total}";
        phaseText.text = $"{phase.ToUpper()}";
    }

}

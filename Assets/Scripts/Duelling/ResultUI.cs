using UnityEngine;

public class ResultUI : MonoBehaviour
{
    [SerializeField]
    private TMPro.TMP_Text resultText;

    public void SetResultText(string text)
    {
        resultText.text = text;
    }
}

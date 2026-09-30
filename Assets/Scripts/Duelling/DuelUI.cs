using UnityEngine;
using UnityEngine.UI;
using System;
using System.Linq;
using Parex;

public class DuelUI : MonoBehaviour
{
    public event Action<String> onChoiceSelected;
    public event Action<String> onChoiceCommitted;

    [SerializeField] private Button commitButton;
    [SerializeField] private ToggleGroup toggleGroup;
    [SerializeField] private Toggle choiceA;
    [SerializeField] private Toggle choiceB;


    void Awake()
    {
        choiceA.onValueChanged.AddListener((isOn) => { if (isOn) onChoiceSelected?.Invoke("A"); });
        choiceB.onValueChanged.AddListener((isOn) => { if (isOn) onChoiceSelected?.Invoke("B"); });
        commitButton.onClick.AddListener(CommitChoice);

        onChoiceSelected += (choice) => Debug.Log($"Choice selected: {choice}");
        onChoiceCommitted += (choice) => Debug.Log($"Choice committed: {choice}");
    }

    public void DisableChoices()
    {
        choiceA.interactable = false;
        choiceB.interactable = false;
        commitButton.interactable = false;
    }

    public void EnableChoices()
    {
        choiceA.interactable = true;
        choiceB.interactable = true;
        commitButton.interactable = true;
    }

    public void UpdateChoices(DuelRequest duelData)
    {
        // for now, no need to do anything here, but this method can be used to update the UI with new duel data if needed in the future
        toggleGroup.SetAllTogglesOff();
    }

    public void UpdateChoices(ParexDuelRequest duelData)
    {
        // for now, no need to do anything here, but this method can be used to update the UI with new duel data if needed in the future
        toggleGroup.SetAllTogglesOff();
    }

    private void CommitChoice()
    {
        var selectedToggle = toggleGroup.ActiveToggles().FirstOrDefault();
        if (selectedToggle != null)
        {
            string choice = selectedToggle == choiceA ? "A" : "B";
            onChoiceCommitted?.Invoke(choice);
        }

        Debug.Log("Choice committed: " + (selectedToggle == choiceA ? "A" : "B"));
    }



}

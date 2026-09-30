using System.Collections.Generic;
using Parex;
using UnityEngine;

// Browses a folder of recorded runs: a dropdown picks one, and the inherited scrubber plays and scrubs it.
//
// All of the scrubbing, playback and readout behaviour lives in ParexScrubber, which the duelling timeline
// shares. What is particular to the preview is only this: it owns a run list and a picker.
public class ParexRunPreview : ParexScrubber
{
    [Header("Run source")]
    [SerializeField]
    private string runSourceDirectory;

    [SerializeField]
    private TMPro.TMP_Dropdown dropdown;

    private List<ParexRunHeader> parexRuns;

    private void Start()
    {
        LoadAllRuns();
    }

    private void LoadAllRuns()
    {
        parexRuns = ParexRunLibrary.LoadCatalogue(runSourceDirectory);

        var dropdownNames = new List<string>();

        foreach (var runHeader in parexRuns)
        {
            dropdownNames.Add(runHeader.RunName);
        }

        if (dropdown != null)
        {
            dropdown.ClearOptions();
            dropdown.AddOptions(dropdownNames);
            dropdown.onValueChanged.AddListener(index => OpenRun(dropdown.options[index].text));
        }

        // Open the first run so there is something to preview immediately.
        if (parexRuns.Count > 0)
        {
            OpenRun(parexRuns[0].RunName);
        }
    }

    // Opening fires the player's OnRunOpened, which the base class listens to -- so the slider re-ranges, the
    // readout refreshes and playback resets without anything being done here.
    private void OpenRun(string runName)
    {
        if (player != null)
        {
            player.Open(runName);
        }
    }
}

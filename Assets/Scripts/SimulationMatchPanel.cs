using System.Text.RegularExpressions;
using UnityEngine;

public class SimulationMatchPanel : MonoBehaviour
{
    [SerializeField]
    private TMPro.TMP_Text matchText;

    public void SetSimulationMatch(SearchResult result)
    {
        // Example variables from your simulation
        string closestMatch = "Steady State";
        float matchScore = result.Loss;

        string parameterName = "Constant Inflow";
        float inflowValue = result.Run.Parameter.q * 3; // m^3/s

        float depth = result.Run.SimulationData.fluidDepth;     // m
        float velocity = result.Run.SimulationData.fluidVelocity.x;  // m/s

        float lossFunction = 0.03f;

        // Construct RTL TextMeshPro string
        string rtlText = $"" + // Start RTL embedding
        $"Closest Match: {result.Run.Name} \n\n" +
        $"Parameters: {parameterName}, {inflowValue} m<sup>3</sup>/s\n\n" +
        "Simulated Result:\n" +
        $"\tDepth = {depth} m\n" +
        $"\tVelocity = {velocity} m/s\n\n" +
        $"Loss Function: {lossFunction}" +
        ""; // End RTL embedding

        matchText.text = rtlText;
    }
}

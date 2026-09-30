using System.Collections.Generic;
using Newtonsoft.Json;

// Deserialised form of the backend's "result" message: the calibration posterior expressed as a set of
// competing reconstructions (scenarios), each with a posterior share and a per-parameter credible band, plus
// convergence diagnostics and epistemic caveats.
//
// Parsed with Newtonsoft rather than JsonUtility because the `params` objects have dynamic parameter-name
// keys. Dimension-agnostic by construction: every per-parameter field is a dictionary keyed by parameter
// name, so this handles two search axes or six without any change.

[System.Serializable]
public class ParexResult
{
    public string type;

    /// <summary>The single best (MAP) point. Kept for the simple "load the winner" path and for backward
    /// compatibility with the earlier point-only result.</summary>
    public Dictionary<string, float> optimalParameter;

    public int totalComparison;

    public ParexBest best;

    /// <summary>Competing reconstructions, ordered by share (highest first).</summary>
    public List<ParexScenario> scenarios;

    public ParexConvergence convergence;

    public ParexResultMeta meta;

    /// <summary>Human-readable epistemic caveats. These must be shown with the result, never dropped.</summary>
    public string[] notes;
}

[System.Serializable]
public class ParexBest
{
    // 'params' is a C# keyword, so the JSON key is mapped explicitly onto a legal identifier.
    [JsonProperty("params")] public Dictionary<string, float> parameters;

    public string scenarioId;
}

[System.Serializable]
public class ParexScenario
{
    public string id;

    /// <summary>Posterior mass this scenario captures (Monte-Carlo estimate). Shares sum to roughly
    /// 1 - meta.droppedShare.</summary>
    public float share;

    /// <summary>Probability this scenario is within tolerance of the best.</summary>
    public float probNearBest;

    /// <summary>Per-parameter mode and credible band, keyed by parameter name.</summary>
    [JsonProperty("params")] public Dictionary<string, ParexParamBand> parameters;

    /// <summary>The scenario's mode as a plain parameter vector -- the query shape ParexRunLibrary.FindRun
    /// accepts, so a scenario resolves to a run in one call regardless of how many parameters there are.</summary>
    public Dictionary<string, float> Mode()
    {
        var mode = new Dictionary<string, float>();

        if (parameters != null)
        {
            foreach (var pair in parameters)
            {
                mode[pair.Key] = pair.Value.value;
            }
        }

        return mode;
    }
}

[System.Serializable]
public class ParexParamBand
{
    public float value;
    public float lo;
    public float hi;

    /// <summary>True when the band has collapsed to a point -- the parameter is pinned with no spread
    /// (e.g. amplitude fixed at 0). Worth rendering differently from a real interval.</summary>
    [JsonIgnore] public bool IsPoint => lo == hi;
}

[System.Serializable]
public class ParexConvergence
{
    public int distinctScenarios;
    public float topShare;
    public float entropy;

    /// <summary>"competing", "converged", etc. Drives the headline framing.</summary>
    public string status;
}

[System.Serializable]
public class ParexResultMeta
{
    public int posteriorSamples;

    /// <summary>Grid resolution the backend reported on, keyed by parameter name (e.g. baseStage: 11).</summary>
    public Dictionary<string, int> reportGrid;

    public float toleranceFraction;
    public float shareFloor;
    public float droppedShare;

    /// <summary>When true, the credible bands are a floor -- the Laplace approximation understates the
    /// spread, so widen or annotate them rather than presenting them as tight.</summary>
    public bool laplaceOverconfident;
}

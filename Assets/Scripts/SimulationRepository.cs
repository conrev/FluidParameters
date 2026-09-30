using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

public class SimulationRepository : MonoBehaviour
{
    private Dictionary<SimulationParameter, SimulationRun> simulationRuns = new Dictionary<SimulationParameter, SimulationRun>();

    [ContextMenu("Load Simulation Runs from Disk")]
    public void LoadAllRuns()
    {
        simulationRuns.Clear();

        string runsFolder = Path.Combine(Application.streamingAssetsPath, "Runs");

        if (!Directory.Exists(runsFolder))
        {
            Debug.LogError($"Runs folder not found: {runsFolder}");
            return;
        }

        var jsonFiles = Directory.GetFiles(runsFolder, "*.json");

        foreach (var file in jsonFiles)
        {
            try
            {
                string runName = Path.GetFileNameWithoutExtension(file);

                var run = SimulationRun.LoadFromStreamingAssets(runName);

                if (run != null)
                {
                    // Debug.Log($"Loaded simulation run: {run.Name}, Parameter: q={run.Parameter.q}, Depth={run.SimulationData.fluidDepth}, Velocity={run.SimulationData.fluidVelocity}");
                    simulationRuns.Add(SimulationParameter.ConstructCanonicalParameter(run.Parameter), run);
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"Failed loading run from {file}: {e.Message}");
            }
        }

        Debug.Log($"Loaded {simulationRuns.Count} simulation runs.");
    }


    public List<SearchResult> SearchTopK(SimulationData userObservation, int topK, Func<SimulationData, SimulationData, float> lossFunc = null)
    {
        if (lossFunc == null)
        {
            lossFunc = AbsoluteLoss;
        }

        if (simulationRuns.Count == 0)
            return new List<SearchResult>();

        // Store results with their computed loss
        float[] losses = new float[simulationRuns.Count];

        // Parallel computation
        Parallel.For(0, simulationRuns.Count, i =>
        {
            // For now assume we take the first SimulationData in the run
            var runData = simulationRuns.Values.ElementAt(i).SimulationData;
            losses[i] = lossFunc(runData, userObservation);
        });

        // Select top-K
        var topIndices = Enumerable.Range(0, simulationRuns.Count)
                                   .OrderBy(i => losses[i])
                                   .Take(topK);

        List<SearchResult> results = new List<SearchResult>();
        foreach (var i in topIndices)
        {
            results.Add(new SearchResult(simulationRuns.Values.ElementAt(i), losses[i]));
        }

        return results;
    }

    public SimulationRun RetrieveSimulationRun(SimulationParameter parameter)
    {
        if (simulationRuns.TryGetValue(parameter, out SimulationRun run))
        {
            return run;
        }

        return null;
    }

    void Awake()
    {
        LoadAllRuns();
    }

    float DepthEuclidLossFunc(SimulationData runData, SimulationData obs)
    {
        float depthDiff = Mathf.Abs(runData.fluidDepth - obs.fluidDepth);
        return depthDiff;
    }

    float EuclidLoss(SimulationData runData, SimulationData obs)
    {
        float depthDiff = runData.fluidDepth - obs.fluidDepth;
        Vector3 velDiff = runData.fluidVelocity - obs.fluidVelocity;

        float loss =
            depthDiff * depthDiff +
            velDiff.sqrMagnitude;

        return Mathf.Sqrt(loss);
    }

    float AbsoluteLoss(SimulationData runData, SimulationData obs)
    {
        float depthDiff = Mathf.Abs(runData.fluidDepth - obs.fluidDepth);

        float runSpeed = runData.fluidVelocity.magnitude;
        float obsSpeed = obs.fluidVelocity.magnitude;

        float velLoss = Mathf.Abs(runSpeed - obsSpeed);

        return depthDiff + (0.25f * velLoss);
    }
}


public class SearchResult
{
    public SimulationRun Run;
    public float Loss;

    public SearchResult(SimulationRun run, float loss)
    {
        Run = run;
        Loss = loss;
    }

    public override string ToString()
    {
        string depth = Run.SimulationData.fluidDepth.ToString("F2");
        string velocity = Run.SimulationData.fluidVelocity.ToString("F2");
        return $"Run: {Run.Name} \n q={Run.Parameter.q:F2} \n Loss={Loss:F3} \n Depth={depth}, Velocity={velocity}";
    }
}
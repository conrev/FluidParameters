using System.Collections;
using FLOW;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

public class SimulationController : MonoBehaviour
{
    [Header("Controllers")]
    [SerializeField]
    private FlowSimulation simulation;

    [SerializeField]
    private FlowSnapshot snapshot;

    [SerializeField]
    private SteadyStateDetector stateDetector;

    [SerializeField]
    private TimescaleController timescaleController;

    [Header("Inflow and Outflow Objects")]   
    [SerializeField]
    private FlowModifier inFlow;
    [SerializeField]
    private FlowModifier outFlow;


    [Header("Thumbnail")]
    [SerializeField] private Camera thumbnailCamera;
    [SerializeField] private RenderTexture thumbnailRT;
    [SerializeField] private int thumbnailSize = 256;
    [SerializeField] private RawImage debugImage;
    
    [Header("Events")]
    public UnityEvent OnRunFinished;

    private SimulationParameter _currentParam;
    void Awake()
    {

        if(thumbnailRT == null)
        {
            thumbnailRT = new RenderTexture(thumbnailSize, thumbnailSize, 16);
            thumbnailCamera.targetTexture = thumbnailRT;
        }
        stateDetector.OnSteadyStateReached.AddListener(FinishSimulationRun);
    }

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        StopSimulation();
    }

    public void StartSimulationRun(SimulationParameter param)
    {
        Debug.Log($"Simulation Controller: Starting a Simulation Run with q:{param.q}");
        ResetSimulation();

        stateDetector.ResetDetector();
        _currentParam = param;
        SetInflow(param.q);
        SetOutflow(param.q);
        
        Time.timeScale = 20;

        StartSimulation();
    }
    public void FinishSimulationRun(SimulationData steadyState)
    {  
        Debug.Log($"Simulation Controller: Steady State Found, Stopping Current Simulation");
        StopSimulation();

        Texture2D thumbnail = CaptureThumbnail();
        SimulationRun currentRun = PackageSimulationResults(steadyState);
        currentRun.SaveToStreamingAssets(thumbnail, snapshot);

        ResetSimulation();
        StartCoroutine(NotifyRunFinishedNextFrame());
    }

    private IEnumerator NotifyRunFinishedNextFrame()
    {
        yield return null; // wait one full frame
        OnRunFinished?.Invoke();
    }

    public void ResetSimulation()
    {
        snapshot.Title = "Snapshots/Empty{0}.json";
        snapshot.LoadFromFile();
    }

    public SimulationRun PackageSimulationResults(SimulationData steadyState)
    {   
        SimulationRun run = new SimulationRun();
        run.Name = $"Run_{_currentParam.q}";
        run.Parameter = _currentParam;
        run.SimulationData = steadyState;

        return run;
    }

    public void SetInflow(float q)
    {
        inFlow.Strength = q;
    }

    public void SetOutflow(float q)
    {
        outFlow.Strength = q;
    }

    public void StartSimulation()
    {
        simulation.Simulating = true;
        inFlow.gameObject.SetActive(true);
        outFlow.gameObject.SetActive(true);
        stateDetector.gameObject.SetActive(true);
    }

    public void StopSimulation()
    {
        simulation.Simulating = false;
        stateDetector.gameObject.SetActive(false);
        inFlow.gameObject.SetActive(false);
        outFlow.gameObject.SetActive(false);    
    }
    public void SetFlowParameters(SimulationParameter param)
    {
        SetInflow(param.q);
        SetOutflow(param.q);
    }

    public Texture2D CaptureThumbnail()
    {
        if (thumbnailCamera == null || thumbnailRT == null)
            return null;
        thumbnailCamera.Render();
        RenderTexture currentRT = RenderTexture.active;
        RenderTexture.active = thumbnailRT;

        Texture2D tex = new Texture2D(thumbnailRT.width, thumbnailRT.height, TextureFormat.RGB24, false);
        tex.ReadPixels(new Rect(0, 0, thumbnailRT.width, thumbnailRT.height), 0, 0);
        tex.Apply();

        RenderTexture.active = currentRT;
        return tex;
    }

    public void LoadIntoSimulation(SimulationRun run)
    {
        run.LoadSimulationSnapshot(snapshot);
    }

}

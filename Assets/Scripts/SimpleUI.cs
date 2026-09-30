using UnityEngine;
using System.Collections.Generic;
public class SimpleUI : MonoBehaviour
{   
    //TODO : Make this multiple
    [SerializeField]
    private ObservationPoint observationPoint;

    [SerializeField]
    private SimulationRepository repo;
    
    [SerializeField]
    private SimulationController simulationController;

    [SerializeField]
    private SimulationMatchPanel infoPanel;
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {   
        LoadMatchingObserved();
    }

    public void LoadMatchingObserved()
    {
        SimulationData observation = observationPoint.GetObservedData();      
        Debug.Log($"You set depth at: {observation.fluidDepth}");
             Debug.Log($"You set Velocity at: {observation.fluidVelocity}");
        
        List<SearchResult> match = repo.SearchTopK(observation, 1);
        SearchResult result  = match[0];
        Debug.Log($"Activating {result.Run.Name}");
        infoPanel.SetSimulationMatch(result);
        simulationController.LoadIntoSimulation(result.Run);


    }
}

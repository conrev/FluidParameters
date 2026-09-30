using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;


public class GalleryUI : MonoBehaviour
{
    [SerializeField]
    private DepthMeasureTool measuringTool;

    [SerializeField]
    private SimulationRepository repo;

    [SerializeField] 
    private GameObject galleryElementPrefab;

    [SerializeField]
    private Transform galleryGridHolder;

    [SerializeField]
    private SimulationController simulationController;

    public void PopulateGallery(List<SearchResult> results)
    {
        foreach (Transform child in galleryGridHolder)
            Destroy(child.gameObject); // clear previous items

        foreach (var result in results)
        {
            GameObject item = Instantiate(galleryElementPrefab, galleryGridHolder);
            
            // Set thumbnail
            RawImage thumbImage = item.transform.Find("Thumbnail").GetComponent<RawImage>();
            thumbImage.texture = result.Run.LoadThumbnail();

            // Set info text
            TMPro.TMP_Text lossText = item.transform.Find("InfoText").GetComponent<TMPro.TMP_Text>();
            lossText.text = result.ToString();

            // Optional: add click event
            Button btn = item.GetComponent<Button>();
            btn.onClick.AddListener(() =>
            {
                Debug.Log($"Clicked {result.Run.Name}");
                simulationController.LoadIntoSimulation(result.Run);
                measuringTool.gameObject.SetActive(false);
            });
        }
    }

    public void RequestSearch()
    {
        float depth = measuringTool.GetObservationDepth();
        Debug.Log($"You set depth at: {depth}");
        SimulationData observation = new SimulationData
        {
            fluidDepth = depth,
            fluidVelocity = Vector3.zero
        };
        
        List<SearchResult> match = repo.SearchTopK(observation, 4);
        
        PopulateGallery(match);
    }

    public void RemoveLoadedSimulation()
    {
        simulationController.ResetSimulation();
    }
}

using UnityEngine;
using Parex;
using UnityEngine.UI;

[RequireComponent(typeof(Slider))]
public class ParexPlaybackSlider : MonoBehaviour
{
    [SerializeField] private ParexRunPlayer player;
    [SerializeField] private string runName;

    private Slider slider;
    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        player.Open(runName);
        slider = GetComponent<Slider>();
        slider.minValue = 0;
        slider.maxValue = player.CheckpointCount - 1;
        slider.wholeNumbers = true;

        slider.onValueChanged.AddListener((value) =>
        {
            player.ShowCheckpoint((int)value);

            Debug.Log($"Showing checkpoint {value} at simTime {player.CurrentSimTime}");
        });

    }

    // Update is called once per frame
    void Update()
    {

    }
}

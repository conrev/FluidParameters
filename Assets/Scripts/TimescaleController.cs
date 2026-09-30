using FLOW;
using UnityEngine;
using UnityEngine.InputSystem;

public class TimescaleController : MonoBehaviour
{
    [Range(1, 20)]
    [SerializeField]
    private float _timeScale;

    // Start is called once before the first execution of Update after the MonoBehaviour is created
    void Start()
    {
        
    }

    // Update is called once per frame
    void Update()
    {
        Time.timeScale = _timeScale;
    }
}

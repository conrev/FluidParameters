using UnityEngine;
using System;
using FLOW;
using UnityEngine.Events;


[Serializable]
public class SimulationDataEvent : UnityEvent<SimulationData> { }

public class SteadyStateDetector : MonoBehaviour
{
    [Header("Steady State Settings")]
    [Tooltip("Threshold for maximum change per sample to consider stable")]
    [SerializeField]
    private float maxDeltaThreshold = 0.01f;

    [Tooltip("Number of consecutive stable samples required")]
    [SerializeField]
    private int stableSamplesRequired = 5;

    public UnityEvent<SimulationData> OnSteadyStateReached;

    private float _previousHeight = float.MinValue;
    private int _stableCount = 0;
    private bool _hasFired = false;


    private FlowSample sampler;
    private void Awake()
    {
        sampler = GetComponent<FlowSample>();
        if (sampler == null)
        {
            Debug.LogError("SteadyStateDetector requires a FlowSample component on the same GameObject.");
            enabled = false;
            return;
        }
    }
    public void HandleSampled()
    {
        // if it already detects a steady state, dont do anything
        if(_hasFired) 
            return;

        float currentHeight = sampler.FluidDepth;
        float delta = Mathf.Abs(currentHeight - _previousHeight);

        if (delta <= maxDeltaThreshold)
        {
            _stableCount++;
            if (_stableCount >= stableSamplesRequired)
            {
                _hasFired = true;
                SimulationData steadyState = new SimulationData
                {
                    fluidDepth = currentHeight,
                    fluidVelocity = sampler.FluidVelocity
                };
                OnSteadyStateReached?.Invoke(steadyState);
                Debug.Log($"[Steady State Detector]: Steady State Found at Depth:{currentHeight}");
            }
        }
        else
        {
            _stableCount = 0;
        }

        _previousHeight = currentHeight;
    }

    public void ResetDetector()
    {
        _stableCount = 0;
        _hasFired = false;
        _previousHeight = 0f;
    }
}
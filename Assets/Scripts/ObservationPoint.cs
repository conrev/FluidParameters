using System;
using System.Collections.Generic;
using UnityEngine;

public class ObservationPoint : MonoBehaviour
{

    // observed depth hold by this point
    [SerializeField]
    private float internalDepth;
    [SerializeField]
    private Vector3 internalVelocity;
    public void SetDepthValue(float depth)
    {
        internalDepth=depth;
    }

    public void ChangeDepthValue(float increment)
    {
        internalDepth+=increment;
    }

    public void SetVelocityValue(Vector3 velocity)
    {
        internalVelocity=velocity;
    }

    // pack all the observed information into something searchable
    public SimulationData GetObservedData()
    {
        return new SimulationData
        {
            fluidDepth = internalDepth,
            fluidVelocity = internalVelocity
        };
    }
}

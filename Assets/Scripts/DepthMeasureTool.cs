using UnityEngine;

public class DepthMeasureTool : MonoBehaviour
{

    public float GetObservationDepth()
    {
        // for now, just return the y pos since everything is tied to 0-2.
        return transform.position.y;
    }
}

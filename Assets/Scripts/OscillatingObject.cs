using UnityEngine;

public class OscillatingObject : MonoBehaviour
{
    [SerializeField]
    private float speed;

    [SerializeField]
    private float amplitude;

    [SerializeField]
    private Axis oscillationAxis;
    enum Axis
    {
        X,
        Y,
        Z
    }
    private void Update()
    {
        float displacement = amplitude * Mathf.Sin(speed * Time.time);
        if (oscillationAxis == Axis.X)
            this.transform.localPosition = new Vector3(displacement, 0, 0);
        else if (oscillationAxis == Axis.Y)
            this.transform.localPosition = new Vector3(0, displacement, 0);
        else if (oscillationAxis == Axis.Z)
            this.transform.localPosition = new Vector3(0, 0, displacement);
    }



}

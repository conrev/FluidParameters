using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;


[RequireComponent(typeof(XRGrabInteractable))]
public class GrabInteractableConstraintLimit : MonoBehaviour
{
    public float minY = 0.0f;   // river bed level
    public float maxY = 2.0f;   // maximum plausible water level

    private XRGrabInteractable grab;

    private void Awake()
    {
        grab = GetComponent<XRGrabInteractable>();
    }

    private void LateUpdate()
    {
        if (!grab.isSelected) return;

        Vector3 pos = transform.position;

        pos.y = Mathf.Clamp(pos.y, minY, maxY);

        transform.position = pos;
    }
}
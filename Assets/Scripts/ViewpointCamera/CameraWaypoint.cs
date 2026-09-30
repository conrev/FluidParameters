using UnityEngine;

/// <summary>
/// A fixed camera pose. Position and rotation come straight from this GameObject's
/// transform, so you frame the shot in the Scene view and the waypoint records it.
/// Everything else here is an optional per-shot override.
/// </summary>
[DisallowMultipleComponent]
public class CameraWaypoint : MonoBehaviour
{
    [Tooltip("Field of view to blend to on arrival. Leave at or below 0 to keep whatever FOV the camera currently has.")]
    [SerializeField] private float fieldOfView = -1f;

    [Tooltip("Seconds to spend travelling to this waypoint. Leave below 0 to use the director's default.")]
    [SerializeField] private float duration = -1f;

    [Tooltip("Optional control point. If set, the camera arcs through it instead of taking a straight line - useful for steering around walls.")]
    [SerializeField] private Transform via;

    [Tooltip("Scene view gizmo colour.")]
    [SerializeField] private Color gizmoColor = new Color(0.25f, 0.7f, 1f);

    public float FieldOfView => fieldOfView;
    public bool OverridesFieldOfView => fieldOfView > 0f;

    public float Duration => duration;
    public bool OverridesDuration => duration >= 0f;

    public Transform Via => via;

    private void OnDrawGizmos()
    {
        Matrix4x4 previous = Gizmos.matrix;

        Gizmos.color = gizmoColor;
        Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        Gizmos.DrawFrustum(Vector3.zero, OverridesFieldOfView ? fieldOfView : 60f, 1.25f, 0.05f, 16f / 9f);
        Gizmos.matrix = previous;

        if (via == null) return;

        Gizmos.color = new Color(gizmoColor.r, gizmoColor.g, gizmoColor.b, 0.45f);
        Gizmos.DrawWireSphere(via.position, 0.15f);
        Gizmos.DrawLine(transform.position, via.position);
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Moves a camera between a set of <see cref="CameraWaypoint"/> poses.
/// Input-agnostic on purpose: drive it from a key handler, a UI Button's
/// OnClick, a Timeline signal, or another script. Public entry points are
/// GoTo / Next / Previous / Snap.
/// </summary>
[DisallowMultipleComponent]
public class CameraDirector : MonoBehaviour
{
    /// <summary>Everything we interpolate, in one value.</summary>
    private readonly struct CameraPose
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly float FieldOfView;

        public CameraPose(Vector3 position, Quaternion rotation, float fieldOfView)
        {
            Position = position;
            Rotation = rotation;
            FieldOfView = fieldOfView;
        }

        public static CameraPose Of(Camera camera) => new CameraPose(
            camera.transform.position,
            camera.transform.rotation,
            camera.fieldOfView);
    }

    [Header("Setup")]
    [Tooltip("Camera to drive. Falls back to a Camera on this object, then Camera.main.")]
    [SerializeField] private Camera targetCamera;
    [SerializeField] private List<CameraWaypoint> waypoints = new List<CameraWaypoint>();
    [SerializeField] private int startIndex;
    [SerializeField] private bool snapToStartOnAwake = true;

    [Header("Motion")]
    [SerializeField, Min(0f)] private float defaultDuration = 1.25f;
    [Tooltip("Maps normalised time to normalised progress. The default eases in and out; a curve that overshoots past 1 gives a slight settle.")]
    [SerializeField] private AnimationCurve ease = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
    [Tooltip("Whether Next() from the last waypoint returns to the first.")]
    [SerializeField] private bool wrap = true;
    [Tooltip("Enable if the camera should keep moving while Time.timeScale is 0, e.g. a pause menu.")]
    [SerializeField] private bool useUnscaledTime;

    [Header("Distance scaling")]
    [Tooltip("Derive duration from travel distance so long hops don't feel sluggish and short ones don't crawl. Per-waypoint overrides still win.")]
    [SerializeField] private bool scaleDurationByDistance;
    [SerializeField, Min(0.01f)] private float unitsPerSecond = 8f;
    [SerializeField, Min(0f)] private float minDuration = 0.35f;

    private CameraPose from;
    private CameraPose to;
    private Transform via;
    private float elapsed;
    private float duration;
    private int currentIndex = -1;

    /// <summary>Fired with the index we are leaving, at the moment a transition starts.</summary>
    public event Action<int> Departed;

    /// <summary>Fired with the index we landed on, at the moment a transition completes.</summary>
    public event Action<int> Arrived;

    public event Action<int> SelectionChanged;

    public bool IsTransitioning { get; private set; }
    public int CurrentIndex => currentIndex;
    public int WaypointCount => waypoints.Count;

    public List<CameraWaypoint> Waypoints => waypoints;

    private void Reset() => targetCamera = GetComponent<Camera>() ?? Camera.main;

    private void Awake()
    {
        if (targetCamera == null) targetCamera = GetComponent<Camera>();
        if (targetCamera == null) targetCamera = Camera.main;

        if (targetCamera == null)
        {
            Debug.LogError($"[{nameof(CameraDirector)}] No camera assigned and none found. Disabling.", this);
            enabled = false;
            return;
        }

        currentIndex = Mathf.Clamp(startIndex, 0, Mathf.Max(0, waypoints.Count - 1));
        if (snapToStartOnAwake && IsValidIndex(currentIndex)) Snap(currentIndex);
    }

    /// <summary>Begin a smooth transition to the waypoint at <paramref name="index"/>.</summary>
    public void GoTo(int index)
    {
        if (!IsValidIndex(index))
        {
            Debug.LogWarning($"[{nameof(CameraDirector)}] No waypoint at index {index}.", this);
            return;
        }

        CameraWaypoint waypoint = waypoints[index];

        // Always rebase on where the camera actually is right now, not on the
        // waypoint we nominally came from. This is what makes interrupting a
        // transition mid-flight work: press 3 while flying to 2 and the camera
        // re-aims from its current pose instead of snapping back.
        from = CameraPose.Of(targetCamera);
        to = PoseOf(waypoint);
        via = waypoint.Via;
        duration = DurationFor(waypoint, from.Position, to.Position);
        elapsed = 0f;
        IsTransitioning = true;

        Departed?.Invoke(currentIndex);
        currentIndex = index;
        SelectionChanged?.Invoke(currentIndex);
        if (duration <= 0f) Finish();
    }

    public void GoTo(CameraWaypoint waypoint) => GoTo(waypoints.IndexOf(waypoint));

    public void Next() => Step(1);

    public void Previous() => Step(-1);

    /// <summary>Jump to a waypoint with no interpolation. Useful for setup and for hard cuts.</summary>
    public void Snap(int index)
    {
        if (!IsValidIndex(index)) return;

        CameraPose pose = PoseOf(waypoints[index]);
        targetCamera.transform.SetPositionAndRotation(pose.Position, pose.Rotation);
        targetCamera.fieldOfView = pose.FieldOfView;

        currentIndex = index;
        SelectionChanged?.Invoke(currentIndex);
        IsTransitioning = false;
        Arrived?.Invoke(index);
    }

    // LateUpdate, not Update: gameplay has finished moving things for the frame,
    // so the camera lands on final positions and won't judder against them.
    private void LateUpdate()
    {
        if (!IsTransitioning) return;

        elapsed += useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;

        float t = duration <= 0f ? 1f : Mathf.Clamp01(elapsed / duration);
        float k = ease.Evaluate(t);

        Vector3 position = via != null
            ? QuadraticBezier(from.Position, via.position, to.Position, k)
            : Vector3.LerpUnclamped(from.Position, to.Position, k);

        // Slerp on quaternions, never Lerp on Euler angles: Euler wraps at 360
        // and will send the camera the long way round or gimbal-lock on you.
        Quaternion rotation = Quaternion.SlerpUnclamped(from.Rotation, to.Rotation, k);

        targetCamera.transform.SetPositionAndRotation(position, rotation);
        targetCamera.fieldOfView = Mathf.LerpUnclamped(from.FieldOfView, to.FieldOfView, k);

        if (t >= 1f) Finish();
    }

    private void Finish()
    {
        // Land exactly on target - a hand-edited curve may not end precisely at 1.
        targetCamera.transform.SetPositionAndRotation(to.Position, to.Rotation);
        targetCamera.fieldOfView = to.FieldOfView;

        IsTransitioning = false;
        Arrived?.Invoke(currentIndex);
    }

    private void Step(int direction)
    {
        if (waypoints.Count == 0) return;

        int next = currentIndex + direction;

        if (wrap)
        {
            next = ((next % waypoints.Count) + waypoints.Count) % waypoints.Count;
        }
        else
        {
            next = Mathf.Clamp(next, 0, waypoints.Count - 1);
            if (next == currentIndex) return;
        }

        GoTo(next);
    }

    private CameraPose PoseOf(CameraWaypoint waypoint) => new CameraPose(
        waypoint.transform.position,
        waypoint.transform.rotation,
        waypoint.OverridesFieldOfView ? waypoint.FieldOfView : targetCamera.fieldOfView);

    private float DurationFor(CameraWaypoint waypoint, Vector3 a, Vector3 b)
    {
        if (waypoint.OverridesDuration) return waypoint.Duration;
        if (!scaleDurationByDistance) return defaultDuration;
        return Mathf.Max(minDuration, Vector3.Distance(a, b) / unitsPerSecond);
    }

    private bool IsValidIndex(int index) => index >= 0 && index < waypoints.Count;

    private static Vector3 QuadraticBezier(Vector3 a, Vector3 b, Vector3 c, float t)
    {
        float u = 1f - t;
        return (u * u * a) + (2f * u * t * b) + (t * t * c);
    }

    private void OnDrawGizmos()
    {
        Gizmos.color = new Color(1f, 0.85f, 0.3f, 0.8f);

        for (int i = 0; i < waypoints.Count - 1; i++)
        {
            if (waypoints[i] == null || waypoints[i + 1] == null) continue;
            Gizmos.DrawLine(waypoints[i].transform.position, waypoints[i + 1].transform.position);
        }

        if (wrap && waypoints.Count > 2 && waypoints[0] != null && waypoints[^1] != null)
        {
            Gizmos.DrawLine(waypoints[^1].transform.position, waypoints[0].transform.position);
        }
    }
}

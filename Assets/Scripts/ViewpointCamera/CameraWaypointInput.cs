using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Thin keyboard layer over <see cref="CameraDirector"/>. Deliberately separate
/// so the director stays input-agnostic: delete this and wire UI buttons to
/// Next / Previous / GoTo instead, and nothing else changes.
/// </summary>
[RequireComponent(typeof(CameraDirector))]
public class CameraWaypointInput : MonoBehaviour
{
    [SerializeField] private CameraDirector director;

    [Header("Cycling")]
    [SerializeField] private Key nextKey = Key.E;
    [SerializeField] private Key previousKey = Key.Q;

    [Header("Direct selection")]
    [Tooltip("Number row 1-9 jumps straight to waypoints 0-8.")]
    [SerializeField] private bool digitsSelectWaypoints = true;

    private static readonly Key[] Digits =
    {
        Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5,
        Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9,
    };

    private void Reset() => director = GetComponent<CameraDirector>();

    private void Awake()
    {
        if (director == null) director = GetComponent<CameraDirector>();
    }

    private void Update()
    {
        Keyboard keyboard = Keyboard.current;
        if (keyboard == null || director == null) return;

        if (keyboard[nextKey].wasPressedThisFrame) director.Next();
        if (keyboard[previousKey].wasPressedThisFrame) director.Previous();

        if (!digitsSelectWaypoints) return;

        int count = Mathf.Min(Digits.Length, director.WaypointCount);
        for (int i = 0; i < count; i++)
        {
            if (keyboard[Digits[i]].wasPressedThisFrame) director.GoTo(i);
        }
    }
}

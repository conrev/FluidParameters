using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public class ViewpointPanel : MonoBehaviour
{
    [SerializeField] private CameraDirector cameraDirector;

    [SerializeField] private GameObject viewpointButtonPrefab;
    private ToggleGroup toggleGroup;

    // Held rather than read back off transform.GetChild: child order only matches waypoint
    // order while this panel owns every child, which a stray layout object would break.
    private readonly List<Toggle> toggles = new List<Toggle>();

    void Start()
    {
        toggleGroup = GetComponent<ToggleGroup>();

        for (int i = 0; i < cameraDirector.Waypoints.Count; i++)
        {
            var button = Instantiate(viewpointButtonPrefab, transform);
            var toggle = button.GetComponent<Toggle>();
            toggle.group = toggleGroup;

            // Set the label to the waypoint's name
            var label = button.GetComponentInChildren<TMPro.TMP_Text>();
            if (label != null)
            {
                label.text = (i + 1).ToString();
            }

            int index = i; // Capture the current index for the lambda
            toggle.onValueChanged.AddListener(isOn =>
            {
                if (isOn)
                {
                    cameraDirector.GoTo(index);
                }
            });

            toggles.Add(toggle);
        }

        cameraDirector.SelectionChanged += OnNewWayPointSelected;

        // CameraDirector snaps to its start waypoint in Awake, which raises SelectionChanged
        // before this component exists to hear it. Adopt the current index so the panel opens
        // with the right toggle lit instead of none.
        OnNewWayPointSelected(cameraDirector.CurrentIndex);
    }

    private void OnDestroy()
    {
        if (cameraDirector != null)
        {
            cameraDirector.SelectionChanged -= OnNewWayPointSelected;
        }
    }

    void OnNewWayPointSelected(int index)
    {
        // SetIsOnWithoutNotify, never isOn: the listener above answers a toggle turning on by
        // calling GoTo, which raises SelectionChanged, which arrives back here. Assigning isOn
        // would re-enter that loop until the stack runs out.
        if (index >= 0 && index < toggles.Count && toggles[index] != null)
        {
            toggles[index].SetIsOnWithoutNotify(true);
        }

        for (int i = 0; i < toggles.Count; i++)
        {
            if (i != index && toggles[i] != null)
            {
                toggles[i].SetIsOnWithoutNotify(false);
            }
        }

        HighlightSelected(index);
    }

    /// <summary>Moves EventSystem focus onto the active toggle.
    ///
    /// The button prefab leaves Toggle.graphic unassigned, so isOn draws nothing -- the red the panel
    /// reads as "current" is the Selectable's Selected colour, which tracks EventSystem focus rather
    /// than toggle state. Clicking moves that focus as a side effect; CameraWaypointInput polls
    /// Keyboard.current directly and never touches the EventSystem, which is why the colour followed
    /// the mouse but not the number keys. Moving it explicitly keeps the two in step.</summary>
    private void HighlightSelected(int index)
    {
        if (EventSystem.current == null) return;
        if (index < 0 || index >= toggles.Count || toggles[index] == null) return;

        EventSystem.current.SetSelectedGameObject(toggles[index].gameObject);
    }
}

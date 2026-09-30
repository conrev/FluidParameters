using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// One scenario card. Bind() fills it from a ResolvedScenario: name, share %, share bar, near-best %, a line
// per parameter (dimension-agnostic), and a View button that asks the owner to load the scenario's run.
public class ParexCandidateCard : MonoBehaviour
{
    [SerializeField]
    private GameObject parameterTextPrefab;

    [SerializeField]
    private TMPro.TMP_Text scenarioName;

    [SerializeField]
    private Button viewButton;

    [SerializeField]
    private TMPro.TMP_Text shareText;

    [SerializeField]
    private TMPro.TMP_Text nearbestText;

    [SerializeField]
    private GameObject bar;

    [Tooltip("Where the per-parameter lines are added. Leave empty to add them under this card.")]
    [SerializeField]
    private Transform parametersContainer;

    public void Bind(ResolvedScenario resolved, bool isBest, Color accent, Action<string> onView)
    {
        if (resolved == null || resolved.Scenario == null)
        {
            return;
        }

        var s = resolved.Scenario;
        if (scenarioName != null) scenarioName.text = isBest ? $"{s.id}*" : s.id;              // ★
        if (shareText != null) shareText.text = $"{Mathf.RoundToInt(s.share * 100f)}%";
        if (nearbestText != null) nearbestText.text = $"near-best {Mathf.RoundToInt(s.probNearBest * 100f)}%";

        SetBar(s.share, accent);
        BindViewButton(resolved.Resolved == true ? resolved.RunName : null, onView);
        BuildParameterLines(s);
    }

    /// <summary>Fills the card from a plain parameter point rather than a scenario -- used for the legacy
    /// posterior argmax, which has no share and no credible bands. Same prefab, same styling; the share text
    /// and bar are hidden rather than drawn at 0%, which would read as "no support" instead of
    /// "not applicable".</summary>
    public void BindPoint(string title, IReadOnlyDictionary<string, float> values, string runName,
        bool exactMatch, Action<string> onView)
    {
        if (scenarioName != null)
        {
            scenarioName.text = title;
        }

        if (shareText != null)
        {
            shareText.gameObject.SetActive(false);
        }

        if (bar != null)
        {
            bar.SetActive(false);
        }

        // Reuse the near-best slot for the one qualifier a point estimate does have: whether it landed on a
        // recorded grid point or had to snap to the closest run.
        if (nearbestText != null)
        {
            nearbestText.text = exactMatch == true ? "on-grid" : "nearest run";
        }

        BindViewButton(runName, onView);
        BuildParameterLines(values);
    }

    // The bar's fraction is expressed by the Fill child's right anchor (matches the prefab, which previews at
    // anchorMax.x = 0.23); its colour identifies the scenario.
    private void SetBar(float share, Color accent)
    {
        if (bar == null)
        {
            return;
        }

        var fillTransform = bar.transform.Find("Fill");
        var fill = fillTransform != null ? fillTransform.GetComponent<Image>() : bar.GetComponentInChildren<Image>();

        if (fill == null)
        {
            return;
        }

        fill.color = accent;

        var anchor = fill.rectTransform.anchorMax;
        anchor.x = Mathf.Clamp01(share);
        fill.rectTransform.anchorMax = anchor;
    }

    private void BindViewButton(string runName, Action<string> onView)
    {
        if (viewButton == null)
        {
            return;
        }

        viewButton.onClick.RemoveAllListeners();
        viewButton.interactable = string.IsNullOrEmpty(runName) == false && onView != null;

        if (viewButton.interactable == false)
        {
            return;
        }

        viewButton.onClick.AddListener(() => onView(runName));
    }

    private void BuildParameterLines(ParexScenario s)
    {
        if (parameterTextPrefab == null || s.parameters == null)
        {
            return;
        }

        var parent = PrepareParameterParent();

        foreach (var p in s.parameters)
        {
            AddParameterLine(parent, p.Value.IsPoint
                ? $"{p.Key} = {p.Value.value}"
                : $"{p.Key} = {p.Value.value}   [{p.Value.lo}, {p.Value.hi}]");
        }
    }

    // A bare point: one line per parameter, no band to show.
    private void BuildParameterLines(IReadOnlyDictionary<string, float> values)
    {
        if (parameterTextPrefab == null || values == null)
        {
            return;
        }

        var parent = PrepareParameterParent();

        foreach (var p in values)
        {
            AddParameterLine(parent, $"{p.Key} = {p.Value}");
        }
    }

    private Transform PrepareParameterParent()
    {
        var parent = parametersContainer != null ? parametersContainer : transform;

        // Only clear when a dedicated container is used -- clearing the card root would delete the bar/rows.
        if (parametersContainer != null)
        {
            for (var i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;

                // Destroy is deferred to end of frame, so deactivate first or the layout pass this frame still
                // measures the old lines.
                child.SetActive(false);

                Destroy(child);
            }
        }

        return parent;
    }

    private void AddParameterLine(Transform parent, string text)
    {
        var line  = Instantiate(parameterTextPrefab, parent);
        var label = line.GetComponentInChildren<TMPro.TMP_Text>();

        if (label != null)
        {
            label.text = text;
        }
    }
}

using UnityEngine;
using UnityEngine.UI;
using Parex;
using System.Globalization;

/// <summary>Which point the result panel loads into the player as the headline reconstruction. Both are
/// estimators over the same posterior and may disagree, so this is a presentation choice, not a correctness
/// one -- the scenario cards are built either way.</summary>
public enum ParexHeadlinePoint
{
    /// <summary>Legacy output: the plain argmax of the posterior mean over the grid
    /// (<c>result.optimalParameter</c>). The classic single-point BO estimate.</summary>
    PosteriorArgmax,

    /// <summary>The mode of the dominant basin (<c>result.best.params</c>) -- the most-often-optimal setting
    /// in the top scenario.</summary>
    DominantBasin,
}

// Builds the "similarly convincing reconstructions" panel from a ResolvedResult: a convergence header (with
// the schema's disclaimers rendered verbatim) and one ParexCandidateCard per scenario. Reusable across any
// number of parameters -- the cards render whatever params each scenario carries.
public class ParexResultUI : MonoBehaviour
{
    [SerializeField]
    private GameObject cardsContainer;

    [SerializeField]
    private GameObject cardPrefab;

    [SerializeField]
    private TMPro.TMP_Text notesText;

    [SerializeField]
    private TMPro.TMP_Text convergenceInfoText;

    [Tooltip("Most cards to show. Extra scenarios are summarised as \"+N more\" rather than hidden. 0 = no limit.")]
    [SerializeField]
    private int maxCards = 4;

    [Header("Headline run")]
    [Tooltip("Which point to load into the player when a result arrives. " +
             "Posterior Argmax is the legacy single best -- the argmax of the posterior mean over the grid. " +
             "Dominant Basin is the mode of the top scenario. The two can disagree, and the scenario cards " +
             "are shown either way.")]
    [SerializeField]
    private ParexHeadlinePoint headlinePoint = ParexHeadlinePoint.PosteriorArgmax;

    [Tooltip("Open the headline run when Show() is called. Turn off to build the cards and leave whatever the " +
             "player already has loaded alone.")]
    [SerializeField]
    private bool loadHeadlineOnShow = true;

    [Tooltip("Optional. On = posterior argmax (legacy), off = dominant basin. Flipping it reloads immediately.")]
    [SerializeField]
    private Toggle legacyArgmaxToggle;

    [Tooltip("Optional. Reports which point is currently loaded, and whether it landed on a recorded grid point.")]
    [SerializeField]
    private TMPro.TMP_Text headlineLabel;

    [Tooltip("Show the legacy posterior-argmax point as its own card, ahead of the scenario cards, using the " +
             "same prefab and styling. It carries no posterior mass, so the share bar and % are hidden on it.")]
    [SerializeField]
    private bool showArgmaxCard = true;

    [Tooltip("Title shown on the posterior-argmax card.")]
    [SerializeField]
    private string argmaxCardTitle = "Posterior argmax";

    [Tooltip("While the headline is the legacy Posterior Argmax, show only its card and withhold the competing " +
             "scenario cards -- a single-best view. Switching back to Dominant Basin brings them back. Needs a " +
             "Cards Container assigned so the panel can rebuild when the headline changes.")]
    [SerializeField]
    private bool hideScenarioCardsOnArgmax = false;

    private ParexRunPlayer player;

    private ResolvedResult current;

    private bool toggleWired;

    // One colour per scenario, in share order, so a card and its bar are identifiable. Cycles if there are
    // ever more cards than colours.
    private static readonly Color[] Accents =
    {
        new Color(0.13f, 0.66f, 0.75f), // teal
        new Color(0.79f, 0.57f, 0.25f), // amber
        new Color(0.55f, 0.45f, 0.78f), // violet
        new Color(0.40f, 0.70f, 0.45f), // green
    };

    public void Show(ResolvedResult resolved, ParexRunPlayer runPlayer)
    {
        if (resolved == null || resolved.Result == null)
        {
            return;
        }

        player = runPlayer;
        current = resolved;

        if (legacyArgmaxToggle != null)
        {
            if (toggleWired == false)
            {
                legacyArgmaxToggle.onValueChanged.AddListener(UseLegacyArgmax);

                toggleWired = true;
            }

            legacyArgmaxToggle.SetIsOnWithoutNotify(headlinePoint == ParexHeadlinePoint.PosteriorArgmax);
        }

        var result = resolved.Result;

        if (convergenceInfoText != null)
        {
            convergenceInfoText.text = BuildHeader(result);
        }

        BuildCards();

        LoadHeadline();

        RebuildLayout();
    }

    // Rebuilt whenever the card set can change: a new result, or a headline switch that withholds the scenario
    // cards. Reads `current`, so it is safe to call any time after Show().
    private void BuildCards()
    {
        ClearCards();

        if (current == null || current.Result == null || cardPrefab == null)
        {
            return;
        }

        var result = current.Result;
        var parent = cardsContainer != null ? cardsContainer.transform : transform;

        // The legacy point estimate has no scenario of its own, so its card is built straight from
        // result.optimalParameter -- same prefab and styling as the scenario cards below it.
        if (showArgmaxCard == true && result.optimalParameter != null && result.optimalParameter.Count > 0)
        {
            var pointCard = Instantiate(cardPrefab, parent).GetComponent<ParexCandidateCard>();

            if (pointCard != null)
            {
                pointCard.BindPoint(
                    argmaxCardTitle,
                    result.optimalParameter,
                    current.OptimalHeader != null ? current.OptimalHeader.RunName : null,
                    current.OptimalExactMatch,
                    ViewRun);
            }
        }

        // In the single-best view the rivals are deliberately withheld: the legacy argmax answers "the one best
        // point", which is a different claim from "here are the competing reconstructions".
        var withheld = hideScenarioCardsOnArgmax == true && headlinePoint == ParexHeadlinePoint.PosteriorArgmax;

        var total = current.Scenarios.Count;
        var shown = withheld == true ? 0 : (maxCards > 0 ? Mathf.Min(maxCards, total) : total);

        for (var i = 0; i < shown; i++)
        {
            var rs = current.Scenarios[i];
            var card = Instantiate(cardPrefab, parent).GetComponent<ParexCandidateCard>();

            if (card == null)
            {
                continue;
            }

            var isBest = result.best != null && rs.Scenario != null && rs.Scenario.id == result.best.scenarioId;

            card.Bind(rs, isBest, Accents[i % Accents.Length], ViewRun);
        }

        if (notesText != null)
        {
            notesText.text = BuildNotes(result, total, shown, withheld);
        }
    }

    // A card's View was clicked: load its run. The shared ParexTimeline re-ranges itself off the player's
    // OnRunOpened event, so there is nothing to sync here.
    private void ViewRun(string runName)
    {
        if (player == null || string.IsNullOrEmpty(runName) == true)
        {
            return;
        }

        // Re-opening the run already on screen would re-read the container for no visible change -- and the
        // duelling system may already have opened this very run before handing us the result.
        if (player.IsOpen == true && player.RunName == runName)
        {
            return;
        }

        player.Open(runName);
    }

    /// <summary>Switches the headline between the legacy posterior argmax and the dominant basin, and reloads.
    /// Shaped for a UI Toggle's OnValueChanged (bool): on = the legacy argmax.</summary>
    public void UseLegacyArgmax(bool legacy)
    {
        SetHeadlinePoint(legacy == true ? ParexHeadlinePoint.PosteriorArgmax : ParexHeadlinePoint.DominantBasin);
    }

    /// <summary>Switches which point is treated as the headline and loads it. The cards are rebuilt only when
    /// the headline actually changes which cards belong on screen.</summary>
    public void SetHeadlinePoint(ParexHeadlinePoint point)
    {
        headlinePoint = point;

        if (legacyArgmaxToggle != null)
        {
            legacyArgmaxToggle.SetIsOnWithoutNotify(point == ParexHeadlinePoint.PosteriorArgmax);
        }

        // Only the withholding option makes the card set depend on the headline; otherwise the cards are
        // identical either way and a rebuild would be wasted work (and would re-instantiate every prefab).
        if (hideScenarioCardsOnArgmax == true && current != null)
        {
            if (cardsContainer == null)
            {
                Debug.LogWarning(
                    "Parex: Hide Scenario Cards On Argmax needs a Cards Container assigned -- without one the " +
                    "existing cards cannot be cleared, so the headline switch would stack duplicates.", this);
            }
            else
            {
                BuildCards();
                RebuildLayout();
            }
        }

        LoadHeadline();
    }

    /// <summary>The run the current setting resolves to, falling back to the other point when the backend sent
    /// only one of them. Null when neither resolved.</summary>
    public ParexRunHeader HeadlineHeader
    {
        get
        {
            if (current == null)
            {
                return null;
            }

            var argmaxFirst = headlinePoint == ParexHeadlinePoint.PosteriorArgmax;

            var primary = argmaxFirst == true ? current.OptimalHeader : current.BasinHeader;
            var fallback = argmaxFirst == true ? current.BasinHeader : current.OptimalHeader;

            return primary != null ? primary : fallback;
        }
    }

    // Opens whichever run the headline setting points at.
    private void LoadHeadline()
    {
        var header = HeadlineHeader;

        UpdateHeadlineLabel(header);

        if (loadHeadlineOnShow == false || header == null)
        {
            return;
        }

        ViewRun(header.RunName);
    }

    private void UpdateHeadlineLabel(ParexRunHeader header)
    {
        if (headlineLabel == null)
        {
            return;
        }

        if (header == null)
        {
            headlineLabel.text = "No headline run resolved";

            return;
        }

        // Compare by reference rather than by the setting, so a fall-back is reported as what it actually is.
        var usedArgmax = current != null && ReferenceEquals(header, current.OptimalHeader);
        var exact = usedArgmax == true ? current.OptimalExactMatch : current.BasinExactMatch;

        var label = usedArgmax == true ? "Posterior argmax (legacy)" : "Dominant basin";

        headlineLabel.text = $"{label} · {header.RunName}{(exact == true ? "" : " (nearest)")}";
    }

    // Drop cards from a previous result so a second result does not stack on the first. Only safe with a
    // dedicated container -- clearing the panel root would take the header and notes with it.
    private void ClearCards()
    {
        if (cardsContainer == null)
        {
            return;
        }

        var host = cardsContainer.transform;

        for (var i = host.childCount - 1; i >= 0; i--)
        {
            var child = host.GetChild(i).gameObject;

            // Destroy is deferred to end of frame, so deactivate first or this frame's layout pass still
            // measures the old cards.
            child.SetActive(false);

            Destroy(child);
        }
    }

    // Runtime-instantiated content leaves nested ContentSizeFitters stale: the automatic rebuild runs once,
    // before the inner card fitters have settled, so the container reads a too-small height and never grows
    // (until a manual edit re-dirties it). Driving a bottom-up rebuild here fixes it deterministically.
    private void RebuildLayout()
    {
        Canvas.ForceUpdateCanvases();
        RebuildBottomUp(transform as RectTransform);
    }

    // Rebuild children before their parent, so each ContentSizeFitter reads already-settled child sizes.
    private static void RebuildBottomUp(RectTransform rt)
    {
        if (rt == null)
        {
            return;
        }

        for (var i = 0; i < rt.childCount; i++)
        {
            RebuildBottomUp(rt.GetChild(i) as RectTransform);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(rt);
    }


    private static string BuildHeader(ParexResult result)
    {
        var text = new System.Text.StringBuilder();
        var conv = result.convergence;
        var status = conv != null ? conv.status : "?";
        text.AppendLine(Cta(status));
        return text.ToString();
    }

    private static string BuildNotes(ParexResult result, int total, int shown, bool withheld)
    {
        var text = new System.Text.StringBuilder();
        var conv = result.convergence;

        var distinct = conv != null ? conv.distinctScenarios
                                    : (result.scenarios != null ? result.scenarios.Count : 0);

        text.AppendLine($"From {result.totalComparison} comparisons");

        if (distinct == 0)
        {
            // text.AppendLine("Single Scenario");
        }
        else if (withheld == true && total > 0)
        {
            // Name the reason rather than reporting "N more not shown" against zero shown -- the competing
            // reconstructions must never look like they do not exist.
            text.AppendLine($"{distinct} distinct scenarios (hidden in single-best view)");
        }
        else if (total > shown)
        {
            text.AppendLine($"{distinct} distinct scenarios · {total - shown} more not shown");
        }
        else
        {
            text.AppendLine($"{distinct} distinct scenarios");
        }

        return text.ToString();
    }

    private static string Cta(string status)
    {
        switch (status)
        {
            case "converged": return "Single Peak";
            case "competing": return "Multiple Peaks";
            case "refining": return "Need Refinement";
            case "insufficient_data": return "Not enough input yet.";
            default: return "";
        }
    }
}

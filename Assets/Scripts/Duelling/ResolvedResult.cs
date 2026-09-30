using System.Collections.Generic;
using Parex;

// A ParexResult with each scenario -- and the overall best -- resolved to a recorded run, so the UI can load
// the representative simulation for any scenario with one call. Built once when a result arrives and shared by
// every presentation surface (runtime cards, researcher view).
//
// Dimension-agnostic: resolution goes through scenario.Mode() -> ParexRunLibrary.FindRun, which works for any
// number of parameters. Nothing here assumes two axes.

public class ResolvedScenario
{
    public ParexScenario Scenario;

    /// <summary>The run whose parameters match this scenario's mode, or null if none could be resolved.</summary>
    public ParexRunHeader Header;

    /// <summary>True when the mode landed on an exact recorded grid point; false when it snapped to the
    /// nearest.</summary>
    public bool ExactMatch;

    public bool Resolved => Header != null;

    public string RunName => Header != null ? Header.RunName : null;

    public static ResolvedScenario For(ParexScenario scenario, IList<ParexRunHeader> catalogue)
    {
        var resolved = new ResolvedScenario { Scenario = scenario };

        var mode = scenario != null ? scenario.Mode() : null;

        if (mode == null || mode.Count == 0)
        {
            return resolved;
        }

        // Exact first (tells us the mode was on-grid); nearest as a fall-back so a continuous proposal still
        // resolves to something to show.
        if (ParexRunLibrary.TryFindExactRun(catalogue, mode, out var exact))
        {
            resolved.Header     = exact;
            resolved.ExactMatch = true;
        }
        else
        {
            resolved.Header     = ParexRunLibrary.FindNearestRun(catalogue, mode);
            resolved.ExactMatch = false;
        }

        return resolved;
    }
}

public class ResolvedResult
{
    public ParexResult Result;

    public List<ResolvedScenario> Scenarios = new List<ResolvedScenario>();

    /// <summary>The run for the overall best (MAP) point, under the historical preference: the explicit
    /// argmax when the backend sent one, otherwise the basin mode. Kept so existing callers are unchanged --
    /// new code should pick <see cref="OptimalHeader"/> or <see cref="BasinHeader"/> explicitly.</summary>
    public ParexRunHeader BestHeader;

    public string BestRunName => BestHeader != null ? BestHeader.RunName : null;

    /// <summary>The run for the legacy point estimate: the plain argmax of the posterior mean over the grid
    /// (<c>result.optimalParameter</c>), or null when the backend sent no such point.</summary>
    public ParexRunHeader OptimalHeader;

    /// <summary>True when <see cref="OptimalHeader"/> landed on an exact recorded grid point.</summary>
    public bool OptimalExactMatch;

    /// <summary>The run for the mode of the dominant basin (<c>result.best.params</c>) -- the scenario-aware
    /// headline. RESULT_SCHEMA notes this can legitimately differ from the plain argmax.</summary>
    public ParexRunHeader BasinHeader;

    /// <summary>True when <see cref="BasinHeader"/> landed on an exact recorded grid point.</summary>
    public bool BasinExactMatch;

    public static ResolvedResult Resolve(ParexResult result, IList<ParexRunHeader> catalogue)
    {
        var resolved = new ResolvedResult { Result = result };

        if (result == null)
        {
            return resolved;
        }

        if (result.scenarios != null)
        {
            foreach (var scenario in result.scenarios)
            {
                resolved.Scenarios.Add(ResolvedScenario.For(scenario, catalogue));
            }
        }

        // Resolve the two headline points independently so a caller can offer either one. They are different
        // estimators over the same posterior and are allowed to disagree, so collapsing them here would throw
        // away the choice.
        if (HasValues(result.optimalParameter))
        {
            resolved.OptimalHeader = ResolvePoint(result.optimalParameter, catalogue, out resolved.OptimalExactMatch);
        }

        if (result.best != null && HasValues(result.best.parameters))
        {
            resolved.BasinHeader = ResolvePoint(result.best.parameters, catalogue, out resolved.BasinExactMatch);
        }

        // Unchanged preference for existing callers: the explicit MAP point, else the basin mode.
        resolved.BestHeader = HasValues(result.optimalParameter) ? resolved.OptimalHeader : resolved.BasinHeader;

        return resolved;
    }

    private static bool HasValues(Dictionary<string, float> query)
    {
        return query != null && query.Count > 0;
    }

    // Exact first, so we can report whether the point was actually recorded; nearest as a fall-back so a
    // continuous proposal still resolves to something to show. Mirrors ResolvedScenario.For.
    private static ParexRunHeader ResolvePoint(
        Dictionary<string, float> query, IList<ParexRunHeader> catalogue, out bool exactMatch)
    {
        if (ParexRunLibrary.TryFindExactRun(catalogue, query, out var exact))
        {
            exactMatch = true;

            return exact;
        }

        exactMatch = false;

        return ParexRunLibrary.FindNearestRun(catalogue, query);
    }

    public ResolvedScenario ById(string id)
    {
        for (var i = 0; i < Scenarios.Count; i++)
        {
            if (Scenarios[i].Scenario != null && Scenarios[i].Scenario.id == id)
            {
                return Scenarios[i];
            }
        }

        return null;
    }
}

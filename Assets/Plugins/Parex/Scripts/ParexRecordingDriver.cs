using System.Collections;
using System.Globalization;
using System.IO;
using UnityEngine;
using Parex;

// An inclusive min..max sweep with a fixed step. step <= 0 or max <= min collapses to a single value (min), so
// a parameter is "held fixed" simply by giving it a zero step.
[System.Serializable]
public struct SweepRange
{
    public float min;
    public float max;
    public float step;

    public SweepRange(float min, float max, float step)
    {
        this.min  = min;
        this.max  = max;
        this.step = step;
    }

    public float[] Values()
    {
        if (step <= 0f || max <= min)
        {
            return new[] { min };
        }

        // + epsilon so a max that lands exactly on the grid is not dropped by float round-off.
        var count  = Mathf.FloorToInt((max - min) / step + 1e-4f) + 1;
        var values = new float[count];

        for (var i = 0; i < count; i++)
        {
            values[i] = Mathf.Round((min + i * step) * 10000f) / 10000f;   // 4 dp, computed fresh (no drift)
        }

        return values;
    }
}

// Records a full grid sweep of the seasonal hydrograph, one run per parameter combination, sequentially (each
// RecordRun finishes before the next begins -- the recorder holds a single writer and steps over many frames,
// so overlapping runs would corrupt each other).
//
// Each axis is a min..max..step range; give a range a zero step to hold that parameter fixed. Only the
// parameters in the hydrograph's Search Parameters mask are written into the run headers as search axes -- the
// rest still shape the simulation, they just are not recorded as dimensions.
//
// Default ranges are grounded in the Lake Condah -> Muldoons hydrology of Budj Bim: a shallow, volcanic-barrier
// wetland in a winter-wet / summer-dry climate, whose engineered channels and weirs spread water across the
// lava flow over a seasonal rise and fall of roughly one to two metres. Values are relative to the sill datum
// on the hydrograph, in metres, except the dimensionless shape fractions and the period (simulated seconds).
public class ParexRecordingDriver : MonoBehaviour
{
    [Header("Components")]
    [SerializeField] private ParexRunRecorder recorder;
    [SerializeField] private ParexStageHydrograph hydrograph;

    [Header("Sweep ranges (min · max · step)")]
    [Tooltip("Base stage — dry-season floor, m rel. sill: from below the controlling weir (dry) to a wet baseline.")]
    [SerializeField] private SweepRange baseStage = new SweepRange(-0.5f, 1f, 0.5f);

    [Tooltip("Amplitude — seasonal wet–dry swing, m: Lake Condah's fluctuation, ~0.5–2 m.")]
    [SerializeField] private SweepRange amplitude = new SweepRange(0.5f, 2f, 0.5f);

    [Tooltip("Period — one seasonal cycle, simulated seconds. Set ~= the recorder's Total Simulated Duration. " +
             "Usually held fixed (zero step).")]
    [SerializeField] private SweepRange period = new SweepRange(720f, 720f, 0f);

    [Tooltip("Peak phase — when the wet peak falls, as a fraction of the cycle.")]
    [SerializeField] private SweepRange peakPhase = new SweepRange(0.25f, 0.5f, 0.25f);

    [Tooltip("Rise fraction — below 0.5 = fast flood rise then slow recession (realistic); 0.5 = symmetric.")]
    [SerializeField] private SweepRange riseFraction = new SweepRange(0.3f, 0.5f, 0.2f);

    [Tooltip("Peak duration — how long the wet season is held, as a fraction of the cycle.")]
    [SerializeField] private SweepRange peakDuration = new SweepRange(0.1f, 0.3f, 0.2f);

    [Header("Control")]
    [Tooltip("Skip combinations whose .parex already exists, so an interrupted sweep resumes where it left off.")]
    [SerializeField] private bool skipExisting = true;

    [Tooltip("Press this key (Play mode) to start the sweep. Also available via the component context menu.")]
    [SerializeField] private KeyCode startKey = KeyCode.R;

    private bool sweeping;

    private void Update()
    {
        if (Input.GetKeyDown(startKey))
        {
            RunSweep();
        }
    }

    [ContextMenu("Run Sweep")]
    public void RunSweep()
    {
        if (sweeping)
        {
            Debug.LogWarning("Parex: a sweep is already running.", this);

            return;
        }

        StartCoroutine(Sweep());
    }

    private IEnumerator Sweep()
    {
        if (recorder == null || hydrograph == null)
        {
            Debug.LogError("Parex: assign both the recorder and the hydrograph.", this);

            yield break;
        }

        sweeping = true;

        var bases  = baseStage.Values();
        var amps   = amplitude.Values();
        var pers   = period.Values();
        var phases = peakPhase.Values();
        var rises  = riseFraction.Values();
        var peaks  = peakDuration.Values();

        WarnIfSweptAxisNotRecorded(bases,  HydrographParameter.BaseStage,    "baseStage");
        WarnIfSweptAxisNotRecorded(amps,   HydrographParameter.Amplitude,    "amplitude");
        WarnIfSweptAxisNotRecorded(pers,   HydrographParameter.Period,       "period");
        WarnIfSweptAxisNotRecorded(phases, HydrographParameter.PeakPhase,    "peakPhase");
        WarnIfSweptAxisNotRecorded(rises,  HydrographParameter.RiseFraction, "riseFraction");
        WarnIfSweptAxisNotRecorded(peaks,  HydrographParameter.PeakDuration, "peakDuration");

        var total = (long)bases.Length * amps.Length * pers.Length * phases.Length * rises.Length * peaks.Length;

        Debug.Log($"Parex sweep: {total} combinations. Recording {hydrograph.SearchParameterNames.Length} axis/axes " +
                  $"per run: [{string.Join(", ", hydrograph.SearchParameterNames)}].", this);

        var done          = 0;
        var recorded      = 0;
        var skipped       = 0;
        var worstRiseRate = 0f;

        foreach (var b in bases)
        foreach (var a in amps)
        foreach (var p in pers)
        foreach (var ph in phases)
        foreach (var r in rises)
        foreach (var pk in peaks)
        {
            done++;

            hydrograph.BaseStage    = b;
            hydrograph.Amplitude    = a;
            hydrograph.Period       = p;
            hydrograph.PeakPhase    = ph;
            hydrograph.RiseFraction = r;
            hydrograph.PeakDuration = pk;

            worstRiseRate = Mathf.Max(worstRiseRate, hydrograph.MaxRiseRate());

            var runName = RunName(b, a, p, ph, r, pk);

            if (skipExisting && File.Exists(recorder.GetRunPath(runName)))
            {
                skipped++;

                continue;
            }

            Debug.Log($"Parex sweep {done}/{total}: {runName}", this);

            yield return recorder.RecordRun(runName, hydrograph.SearchParameterNames, hydrograph.SearchParameterValues);

            recorded++;
        }

        sweeping = false;

        Debug.Log($"Parex sweep complete: {recorded} recorded, {skipped} skipped, {total} total. " +
                  $"Worst rise rate across the grid was {worstRiseRate:0.#####} m/s -- the boundary modifiers' " +
                  "Strength must exceed this to track the curve.", this);
    }

    private void WarnIfSweptAxisNotRecorded(float[] values, HydrographParameter flag, string name)
    {
        if (values.Length > 1 && (hydrograph.SearchParameters & flag) == 0)
        {
            Debug.LogWarning($"Parex: sweeping '{name}' ({values.Length} values) but it is not in the hydrograph's " +
                             "Search Parameters, so it will not be recorded as an axis. Combinations that differ " +
                             "only in it will collide in the parameter space. Add it to the mask, or hold it fixed.", this);
        }
    }

    // Invariant formatting so a comma-decimal locale can't put commas in filenames, and every combination gets
    // a unique, stable name.
    private static string RunName(float b, float a, float p, float ph, float r, float pk)
    {
        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        return $"b{F(b)}_a{F(a)}_T{F(p)}_ph{F(ph)}_r{F(r)}_pk{F(pk)}";
    }
}

using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Parex
{
    /// <summary>Measures the frontend cost of the two things a duel result triggers:
    ///
    ///   1. <b>Loading the results</b> — building the run catalogue (<see cref="ParexRunLibrary.LoadCatalogue"/>)
    ///      and resolving a parameter point to a run (<see cref="ParexRunLibrary.FindRun"/> /
    ///      <see cref="ParexRunLibrary.FindNearestRun"/>). This is the work <c>ResolvedResult.Resolve</c> does:
    ///      one nearest/exact lookup per scenario, plus one for the best point.
    ///
    ///   2. <b>Loading a checkpoint</b> — opening a <c>.parex</c> (<see cref="ParexRunPlayer.Open"/>) and
    ///      restoring a checkpoint into the live FlowSimulation (<see cref="ParexRunPlayer.ShowCheckpoint"/>),
    ///      which decodes the stored blobs and writes them to the simulation's GPU textures.
    ///
    /// Attach this next to a <see cref="ParexRunPlayer"/> that has a FlowSimulation assigned, enter Play mode,
    /// and pick <b>Run Load Benchmark</b> from the component's context menu (or enable <see cref="runOnStart"/>).
    /// Result-loading timing works in edit mode too, but checkpoint timing needs Play mode because restoring
    /// writes to GPU render textures that only exist while the simulation is running.
    ///
    /// The stopwatch measures <b>main-thread stall</b> — the time the UI is blocked — which is the number that
    /// matters for responsiveness. GPU work submitted during a restore may finish slightly later; enable
    /// <see cref="flushGpu"/> to fold the submit/flush into the measured window.</summary>
    public class ParexLoadBenchmark : MonoBehaviour
    {
        [Header("Target")]
        [Tooltip("Player used to open runs and restore checkpoints. Must have a FlowSimulation assigned.")]
        [SerializeField] private ParexRunPlayer player;

        [Tooltip("Folder of recorded runs, relative to StreamingAssets.")]
        [SerializeField] private string sourceFolder = "Checkpoints";

        [Header("What to measure")]
        [SerializeField] private bool measureResultLoading = true;
        [SerializeField] private bool measureCheckpointLoading = true;

        [Header("Sampling")]
        [Tooltip("How many runs to sample for checkpoint timing, spread evenly across the library. 0 = every run.")]
        [SerializeField] private int runsToSample = 5;

        [Tooltip("Timed repeats kept per measurement (median/p90 are taken over these).")]
        [SerializeField, Min(1)] private int repeats = 8;

        [Tooltip("Untimed calls before the repeats, to warm file cache / JIT / GPU pipeline.")]
        [SerializeField, Min(0)] private int warmup = 2;

        [Tooltip("Call GL.Flush() inside the timed region so GPU submission is included. Off = pure main-thread stall.")]
        [SerializeField] private bool flushGpu = false;

        [Header("Run")]
        [SerializeField] private bool runOnStart = false;

        private void Start()
        {
            if (runOnStart) RunBenchmark();
        }

        [ContextMenu("Run Load Benchmark")]
        public void RunBenchmark()
        {
            var report = new StringBuilder();
            report.AppendLine(
                $"── Parex load benchmark ──  folder '{sourceFolder}'  ·  {repeats} repeats (+{warmup} warmup)");

            var catalogue = ParexRunLibrary.LoadCatalogue(sourceFolder);

            if (catalogue.Count == 0)
            {
                report.AppendLine($"No runs found in StreamingAssets/{sourceFolder}. Nothing to measure.");
                Debug.Log(report.ToString(), this);
                return;
            }

            if (measureResultLoading)
            {
                MeasureResultLoading(catalogue, report);
            }

            if (measureCheckpointLoading)
            {
                MeasureCheckpointLoading(catalogue, report);
            }

            Debug.Log(report.ToString(), this);
        }

        // ---------------------------------------------------------------- result loading

        private void MeasureResultLoading(List<ParexRunHeader> catalogue, StringBuilder report)
        {
            report.AppendLine();
            report.AppendLine($"[1] RESULT LOADING  ·  catalogue of {catalogue.Count} runs");

            // Catalogue build: reads every run's header off disk. Warm-cache cost after the first pass.
            var load = Stats(Time(() => ParexRunLibrary.LoadCatalogue(sourceFolder), warmup, repeats));
            report.AppendLine($"    LoadCatalogue           median {load.med:0.00} ms   p90 {load.p90:0.00} ms   ({catalogue.Count} headers)");

            // Resolution: exact and nearest lookups against the cached catalogue. Query a real mid-library run so
            // both paths have a genuine target; nudge it off-grid for the nearest case.
            var sample     = catalogue[catalogue.Count / 2];
            var exactQuery = QueryFromHeader(sample, 0f);
            var nearQuery  = QueryFromHeader(sample, 0.137f);   // pushed off the grid so it resolves by distance

            var axes = exactQuery.Count;

            var exact   = Stats(Time(() => ParexRunLibrary.FindRun(catalogue, exactQuery), warmup, repeats));
            var nearest = Stats(Time(() => ParexRunLibrary.FindNearestRun(catalogue, nearQuery), warmup, repeats));

            report.AppendLine($"    FindRun (exact)         median {exact.med:0.000} ms   p90 {exact.p90:0.000} ms   ({axes} axes)");
            report.AppendLine($"    FindNearestRun          median {nearest.med:0.000} ms   p90 {nearest.p90:0.000} ms   ({axes} axes)");

            // ResolvedResult.Resolve is exactly this many lookups. Estimate for a typical result.
            const int typicalScenarios = 4;
            var resolveEstimate = typicalScenarios * nearest.med + exact.med;
            report.AppendLine(
                $"    → Resolve({typicalScenarios} scenarios) ≈ {typicalScenarios}×nearest + 1×exact ≈ {resolveEstimate:0.00} ms " +
                "(excludes the catalogue build, which happens once per session)");
        }

        private static Dictionary<string, float> QueryFromHeader(ParexRunHeader header, float nudge)
        {
            var query = new Dictionary<string, float>();

            if (header.ParameterNames == null || header.ParameterValues == null)
            {
                return query;
            }

            var count = Mathf.Min(header.ParameterNames.Length, header.ParameterValues.Length);

            for (var i = 0; i < count; i++)
            {
                var name = header.ParameterNames[i];
                if (string.IsNullOrEmpty(name)) continue;

                // A small constant offset; nearest-search timing is a full scan regardless of the value, this is
                // only so the query does not sit exactly on a recorded grid point.
                query[name] = header.ParameterValues[i] + nudge;
            }

            return query;
        }

        // ---------------------------------------------------------------- checkpoint loading

        private void MeasureCheckpointLoading(List<ParexRunHeader> catalogue, StringBuilder report)
        {
            report.AppendLine();
            report.AppendLine("[2] CHECKPOINT LOADING");

            if (player == null || player.Simulation == null)
            {
                report.AppendLine("    Skipped: assign a ParexRunPlayer with a FlowSimulation to time checkpoint restores.");
                return;
            }

            if (Application.isPlaying == false)
            {
                report.AppendLine("    Skipped: restoring a checkpoint writes to GPU textures, so this needs Play mode.");
                return;
            }

            var names = ParexRunLibrary.ListRunNames(sourceFolder);
            if (names.Length == 0)
            {
                report.AppendLine("    Skipped: no runs on disk.");
                return;
            }

            var picked = PickEvenly(names, runsToSample);

            var allOpen  = new List<double>();
            var allFrame = new List<double>();

            foreach (var runName in picked)
            {
                // Open cost = open the container + restore checkpoint 0. Re-opened each repeat (Open closes first).
                var open = Stats(Time(() => player.Open(runName), warmup, repeats));

                if (player.IsOpen == false || player.CheckpointCount == 0)
                {
                    report.AppendLine($"    {runName}: could not open / no checkpoints.");
                    continue;
                }

                var count = player.CheckpointCount;
                var grid  = player.Header != null ? $"{player.Header.GridWidth}x{player.Header.GridHeight}" : "?";

                // Per-checkpoint restore cost. ClearFluid resets the shown index to -1 so every ShowCheckpoint in
                // the sweep does a real restore (it early-outs when asked for the frame already on screen).
                var frame = new List<double>(count * repeats);
                var sw    = new Stopwatch();

                for (var r = 0; r < warmup + repeats; r++)
                {
                    player.ClearFluid();

                    for (var i = 0; i < count; i++)
                    {
                        sw.Restart();
                        player.ShowCheckpoint(i);
                        if (flushGpu) GL.Flush();
                        sw.Stop();

                        if (r >= warmup) frame.Add(sw.Elapsed.TotalMilliseconds);
                    }
                }

                var f = Stats(frame);
                allOpen.Add(open.med);
                allFrame.AddRange(frame);

                report.AppendLine(
                    $"    {runName,-34} {grid,-9} {count,3} cp   " +
                    $"open {open.med,6:0.00} ms   frame med {f.med,6:0.00}  p90 {f.p90,6:0.00}  max {f.max,6:0.00} ms");
            }

            player.Close();

            if (allFrame.Count > 0)
            {
                var of = Stats(allOpen);
                var ff = Stats(allFrame);
                report.AppendLine(
                    $"    ── across {picked.Count} run(s): open median {of.med:0.00} ms   ·   " +
                    $"checkpoint median {ff.med:0.00} ms  p90 {ff.p90:0.00} ms  max {ff.max:0.00} ms" +
                    (flushGpu ? "  (GPU flush included)" : "  (main-thread stall)"));
            }
        }

        private static List<string> PickEvenly(string[] names, int wanted)
        {
            if (wanted <= 0 || wanted >= names.Length)
            {
                return new List<string>(names);
            }

            var picked = new List<string>(wanted);
            for (var k = 0; k < wanted; k++)
            {
                picked.Add(names[(int)((long)k * (names.Length - 1) / (wanted - 1))]);
            }

            return picked;
        }

        // ---------------------------------------------------------------- timing helpers

        private static List<double> Time(Action action, int warmup, int repeats)
        {
            for (var w = 0; w < warmup; w++) action();

            var samples = new List<double>(repeats);
            var sw      = new Stopwatch();

            for (var r = 0; r < repeats; r++)
            {
                sw.Restart();
                action();
                sw.Stop();

                samples.Add(sw.Elapsed.TotalMilliseconds);
            }

            return samples;
        }

        private static (double min, double med, double p90, double max) Stats(List<double> values)
        {
            if (values == null || values.Count == 0)
            {
                return (0, 0, 0, 0);
            }

            var sorted = new List<double>(values);
            sorted.Sort();

            double Quantile(double q)
            {
                var idx = Mathf.Clamp((int)Math.Round(q * (sorted.Count - 1)), 0, sorted.Count - 1);
                return sorted[idx];
            }

            return (sorted[0], Quantile(0.5), Quantile(0.9), sorted[sorted.Count - 1]);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Parex
{
    /// <summary>Per-texture summary of how much a channel actually changed across a run.</summary>
    public struct ParexTextureAnalysis
    {
        public ParexTexture Texture;

        /// <summary>Number of distinct stored states. One means the channel never changed and was
        /// deduplicated down to a single blob.</summary>
        public int DistinctStates;

        public int Appearances;

        public bool IsStatic { get { return DistinctStates <= 1; } }
    }

    /// <summary>State of the fluid at a single checkpoint, decoded from the stored fields.</summary>
    public struct ParexCheckpointStatistics
    {
        public float SimTime;

        public int   WetCells;
        public float MaxDepth;
        public float TotalDepth;

        /// <summary>Largest net flux imbalance across the grid: max |outflow.y - outflow.x|,
        /// |outflow.w - outflow.z| over every column. FLOW's own sampler forms velocity as exactly this
        /// difference scaled by FlowSimulation.speed, so this is fluid speed up to that one constant.
        ///
        /// The constant is deliberately not applied. It is not stored in the run header, and every use here
        /// is a ratio of one checkpoint against another, where it cancels.</summary>
        public float MaxFlux;

        public float MeanDepth { get { return WetCells > 0 ? TotalDepth / WetCells : 0f; } }
    }

    /// <summary>Inspects a recorded run without a GPU or a live simulation.
    ///
    /// The question this exists to answer quickly is "did this run actually simulate anything?" -- a run
    /// whose depth field is byte-identical at every checkpoint completes just as fast and writes a
    /// perfectly valid file, so a silently dead run is otherwise easy to miss. Across a large library that
    /// distinction is worth being able to check in bulk.</summary>
    public sealed class ParexRunAnalysis
    {
        public string Path;
        public long   FileSizeBytes;

        public ParexRunHeader Header;

        public int     CheckpointCount;
        public float[] CheckpointTimes = Array.Empty<float>();

        public List<ParexTextureAnalysis> Textures = new List<ParexTextureAnalysis>();

        /// <summary>True when the depth field differs between at least two checkpoints.</summary>
        public bool FluidChanged;

        /// <summary>Set when the final depth field could be decoded.</summary>
        public bool HasDepthStatistics;

        public int   FinalWetCells;
        public int   FinalTotalCells;
        public float FinalMaxDepth;

        public float FinalWetFraction
        {
            get { return FinalTotalCells > 0 ? (float)FinalWetCells / FinalTotalCells : 0f; }
        }

        /// <summary>Per-checkpoint fluid state. Empty when the run stored no depth field.</summary>
        public List<ParexCheckpointStatistics> Statistics = new List<ParexCheckpointStatistics>();

        public bool  HasSurgeCheck;
        public float PeakFlux;
        public float PeakFluxTime;
        public int   PeakFluxIndex;

        /// <summary>Typical flux once the run has had time to settle: the median over the final third of
        /// checkpoints. A median rather than the last value alone, so one noisy checkpoint cannot decide the
        /// verdict.</summary>
        public float SettledFlux;

        /// <summary>Peak flux over settled flux. A startup surge is the case where the fluid moves far faster
        /// early on than it ever does again -- large ratio, peak near t=0.</summary>
        public float SurgeRatio;

        /// <summary>A surge is a large early transient. Both halves matter: a peak that is merely large is a
        /// flood wave doing its job, and a peak that is merely early is just the run starting up.</summary>
        public bool HasStartupSurge
        {
            get
            {
                if (HasSurgeCheck == false || Statistics.Count < 4)
                {
                    return false;
                }

                var runEnd   = Statistics[Statistics.Count - 1].SimTime;
                var isEarly  = runEnd > 0f && PeakFluxTime <= runEnd * SurgeWindowFraction;
                var isSpiked = SurgeRatio >= SurgeRatioThreshold;

                return isEarly == true && isSpiked == true;
            }
        }

        /// <summary>Fraction of the run counted as "startup" for surge detection.</summary>
        public const float SurgeWindowFraction = 0.25f;

        /// <summary>How many times the settled flux an early peak must reach to count as a surge. Chosen so a
        /// normal rising limb does not trip it -- filling a basin genuinely moves faster than holding it, but
        /// not several times faster.</summary>
        public const float SurgeRatioThreshold = 3f;

        public static ParexRunAnalysis Analyze(string path)
        {
            var analysis = new ParexRunAnalysis();

            analysis.Path          = path;
            analysis.FileSizeBytes = new FileInfo(path).Length;

            using (var reader = ParexCheckpointReader.Open(path))
            {
                analysis.Header          = reader.Header;
                analysis.CheckpointCount = reader.CheckpointCount;
                analysis.CheckpointTimes = new float[reader.CheckpointCount];

                var blobsByTexture = new Dictionary<ParexTexture, List<int>>();

                for (var c = 0; c < reader.CheckpointCount; c++)
                {
                    var record = reader.Checkpoints[c];

                    analysis.CheckpointTimes[c] = record.SimTime;

                    for (var e = 0; e < record.Entries.Length; e++)
                    {
                        var entry = record.Entries[e];

                        if (blobsByTexture.TryGetValue(entry.Texture, out var ids) == false)
                        {
                            ids = new List<int>();

                            blobsByTexture.Add(entry.Texture, ids);
                        }

                        ids.Add(entry.BlobId);
                    }
                }

                foreach (var pair in blobsByTexture)
                {
                    var distinct = new HashSet<int>(pair.Value);

                    analysis.Textures.Add(new ParexTextureAnalysis
                    {
                        Texture        = pair.Key,
                        DistinctStates = distinct.Count,
                        Appearances    = pair.Value.Count
                    });
                }

                analysis.Textures.Sort((a, b) => ((int)a.Texture).CompareTo((int)b.Texture));

                if (blobsByTexture.TryGetValue(ParexTexture.FlowC, out var depthIds) == true && depthIds.Count > 0)
                {
                    analysis.FluidChanged = new HashSet<int>(depthIds).Count > 1;

                    var bytes = reader.ReadBlob(depthIds[depthIds.Count - 1], out var format, out _);

                    analysis.HasDepthStatistics = TryMeasureDepth(
                        bytes, format, out analysis.FinalWetCells, out analysis.FinalTotalCells, out analysis.FinalMaxDepth);

                    analysis.BuildStatistics(reader);
                }
            }

            return analysis;
        }

        /// <summary>Decodes every checkpoint into a time series. Deduplication means the same blob often
        /// recurs across checkpoints, so decoded results are cached by blob id -- for a run that reaches a
        /// steady state this collapses most of the work.</summary>
        private void BuildStatistics(ParexCheckpointReader reader)
        {
            var depthCache = new Dictionary<int, (int Wet, float Max, float Total)>();
            var fluxCache  = new Dictionary<int, float>();

            for (var c = 0; c < reader.CheckpointCount; c++)
            {
                var record = reader.Checkpoints[c];

                var entry = new ParexCheckpointStatistics();

                entry.SimTime = record.SimTime;

                for (var e = 0; e < record.Entries.Length; e++)
                {
                    var texture = record.Entries[e].Texture;
                    var blobId  = record.Entries[e].BlobId;

                    if (texture == ParexTexture.FlowC)
                    {
                        if (depthCache.TryGetValue(blobId, out var depth) == false)
                        {
                            var bytes = reader.ReadBlob(blobId, out var format, out _);

                            TryMeasureDepth(bytes, format, out var wet, out _, out var max, out var total);

                            depth = (wet, max, total);

                            depthCache.Add(blobId, depth);
                        }

                        entry.WetCells   = depth.Wet;
                        entry.MaxDepth   = depth.Max;
                        entry.TotalDepth = depth.Total;
                    }
                    else if (texture == ParexTexture.FlowB)
                    {
                        if (fluxCache.TryGetValue(blobId, out var flux) == false)
                        {
                            var bytes = reader.ReadBlob(blobId, out var format, out _);

                            TryMeasureFlux(bytes, format, out flux);

                            fluxCache.Add(blobId, flux);
                        }

                        entry.MaxFlux = flux;
                    }
                }

                Statistics.Add(entry);
            }

            BuildSurgeCheck();
        }

        private void BuildSurgeCheck()
        {
            if (Statistics.Count < 4)
            {
                return;
            }

            for (var i = 0; i < Statistics.Count; i++)
            {
                if (Statistics[i].MaxFlux > PeakFlux)
                {
                    PeakFlux      = Statistics[i].MaxFlux;
                    PeakFluxTime  = Statistics[i].SimTime;
                    PeakFluxIndex = i;
                }
            }

            if (PeakFlux <= 0f)
            {
                return;
            }

            var tail = new List<float>();

            for (var i = Statistics.Count * 2 / 3; i < Statistics.Count; i++)
            {
                tail.Add(Statistics[i].MaxFlux);
            }

            tail.Sort();

            SettledFlux = tail[tail.Count / 2];

            // Guard the divide: a run that ends completely still would otherwise report an infinite ratio.
            SurgeRatio    = SettledFlux > 1e-9f ? PeakFlux / SettledFlux : float.PositiveInfinity;
            HasSurgeCheck = true;
        }

        /// <summary>Largest net flux imbalance in the outflow field. See ParexCheckpointStatistics.MaxFlux for
        /// why this is left unscaled.</summary>
        private static bool TryMeasureFlux(byte[] bytes, RenderTextureFormat format, out float maxFlux)
        {
            maxFlux = 0f;

            int stride;
            bool half;

            switch (format)
            {
                case RenderTextureFormat.ARGBFloat: stride = 16; half = false; break;
                case RenderTextureFormat.ARGBHalf:  stride = 8;  half = true;  break;
                default: return false;
            }

            var cells     = bytes.Length / stride;
            var component = stride / 4;

            for (var i = 0; i < cells; i++)
            {
                var offset = i * stride;

                var x = ReadComponent(bytes, offset, half);
                var y = ReadComponent(bytes, offset + component, half);
                var z = ReadComponent(bytes, offset + component * 2, half);
                var w = ReadComponent(bytes, offset + component * 3, half);

                // Matches Reader_Sample.shader: velocity = (outflow.yw - outflow.xz) * speed.
                var speed = Mathf.Sqrt((y - x) * (y - x) + (w - z) * (w - z));

                if (speed > maxFlux)
                {
                    maxFlux = speed;
                }
            }

            return true;
        }

        private static float ReadComponent(byte[] bytes, int offset, bool half)
        {
            return half == true
                ? HalfToFloat(BitConverter.ToUInt16(bytes, offset))
                : BitConverter.ToSingle(bytes, offset);
        }

        private static bool TryMeasureDepth(byte[] bytes, RenderTextureFormat format, out int wetCells, out int totalCells, out float maxDepth)
        {
            return TryMeasureDepth(bytes, format, out wetCells, out totalCells, out maxDepth, out _);
        }

        private static bool TryMeasureDepth(byte[] bytes, RenderTextureFormat format, out int wetCells, out int totalCells, out float maxDepth, out float totalDepth)
        {
            wetCells   = 0;
            totalCells = 0;
            maxDepth   = 0f;
            totalDepth = 0f;

            int stride;

            switch (format)
            {
                case RenderTextureFormat.RFloat:    stride = 4;  break;
                case RenderTextureFormat.RHalf:     stride = 2;  break;
                case RenderTextureFormat.RGFloat:   stride = 8;  break;
                case RenderTextureFormat.ARGBFloat: stride = 16; break;
                default: return false;
            }

            totalCells = bytes.Length / stride;

            for (var i = 0; i < totalCells; i++)
            {
                var offset = i * stride;

                var value = stride == 2
                    ? HalfToFloat(BitConverter.ToUInt16(bytes, offset))
                    : BitConverter.ToSingle(bytes, offset);

                if (value > 1e-6f)
                {
                    wetCells++;

                    totalDepth += value;

                    if (value > maxDepth)
                    {
                        maxDepth = value;
                    }
                }
            }

            return true;
        }

        /// <summary>Decodes an IEEE 754 half. Written out rather than taken from a library because
        /// System.Half is not available on the runtime Unity targets here.</summary>
        private static float HalfToFloat(ushort value)
        {
            var sign     = (value >> 15) & 0x1;
            var exponent = (value >> 10) & 0x1F;
            var mantissa = value & 0x3FF;

            float result;

            if (exponent == 0)
            {
                result = mantissa * (1f / 16777216f);
            }
            else if (exponent == 31)
            {
                result = mantissa == 0 ? float.PositiveInfinity : float.NaN;
            }
            else
            {
                result = (1f + mantissa / 1024f) * Mathf.Pow(2f, exponent - 15);
            }

            return sign == 1 ? -result : result;
        }

        public string ToReport()
        {
            var text = new StringBuilder();

            text.AppendLine($"File   : {System.IO.Path.GetFileName(Path)}");
            text.AppendLine($"Size   : {FileSizeBytes:N0} bytes");
            text.AppendLine();

            text.AppendLine("HEADER");
            text.AppendLine($"  run name       : {Header.RunName}");
            text.AppendLine($"  grid           : {Header.GridWidth} x {Header.GridHeight} ({Header.GridWidth * (long)Header.GridHeight:N0} columns)");
            text.AppendLine($"  column sep     : {Header.ColumnSeparation}");
            text.AppendLine($"  fixed step     : {Header.FixedStepDelta}");
            text.AppendLine($"  duration       : {Header.TotalSimulatedDuration} simulated seconds");

            if (Header.FixedStepDelta > 0f)
            {
                text.AppendLine($"  implied steps  : {(long)(Header.TotalSimulatedDuration / Header.FixedStepDelta):N0}");
            }

            var count = Mathf.Min(
                Header.ParameterNames != null ? Header.ParameterNames.Length : 0,
                Header.ParameterValues != null ? Header.ParameterValues.Length : 0);

            for (var i = 0; i < count; i++)
            {
                text.AppendLine($"  parameter      : {Header.ParameterNames[i]} = {Header.ParameterValues[i]}");
            }

            text.AppendLine();
            text.AppendLine($"CHECKPOINTS ({CheckpointCount})");

            for (var i = 0; i < CheckpointTimes.Length; i++)
            {
                text.AppendLine($"  [{i}] t = {CheckpointTimes[i]:0.###}s");
            }

            text.AppendLine();
            text.AppendLine("CHANNEL ACTIVITY");

            for (var i = 0; i < Textures.Count; i++)
            {
                var entry = Textures[i];

                text.AppendLine(entry.IsStatic == true
                    ? $"  {entry.Texture,-10} : static (deduplicated to one blob)"
                    : $"  {entry.Texture,-10} : {entry.DistinctStates} distinct of {entry.Appearances}");
            }

            text.AppendLine();
            text.AppendLine("VERDICT");
            text.AppendLine(FluidChanged == true
                ? "  Depth changed between checkpoints - fluid was moving."
                : "  Depth is identical at every checkpoint - NOTHING SIMULATED.");

            if (HasDepthStatistics == true)
            {
                text.AppendLine($"  final wet cells : {FinalWetCells:N0} / {FinalTotalCells:N0} ({FinalWetFraction * 100f:0.00}%)");
                text.AppendLine($"  final max depth : {FinalMaxDepth:0.#####}");

                if (FinalWetCells == 0)
                {
                    text.AppendLine("  The grid is completely dry - no water was ever added.");
                }
            }

            if (Statistics.Count > 0)
            {
                text.AppendLine();
                text.AppendLine("TIME SERIES");
                text.AppendLine("       time     wet cells    max depth   mean depth     max flux");

                for (var i = 0; i < Statistics.Count; i++)
                {
                    var s = Statistics[i];

                    text.AppendLine(
                        $"  {s.SimTime,9:0.##}  {s.WetCells,12:N0}  {s.MaxDepth,11:0.#####}  " +
                        $"{s.MeanDepth,11:0.#####}  {s.MaxFlux,11:0.#####}");
                }
            }

            if (HasSurgeCheck == true)
            {
                text.AppendLine();
                text.AppendLine("STARTUP SURGE CHECK");
                text.AppendLine($"  peak flux     : {PeakFlux:0.#####} at t = {PeakFluxTime:0.##}s (checkpoint {PeakFluxIndex})");
                text.AppendLine($"  settled flux  : {SettledFlux:0.#####} (median of final third)");
                text.AppendLine($"  ratio         : {SurgeRatio:0.##}x");

                var runEnd = Statistics[Statistics.Count - 1].SimTime;

                text.AppendLine(HasStartupSurge == true
                    ? $"  SURGE: flux peaks {SurgeRatio:0.#}x the settled value within the first " +
                      $"{SurgeWindowFraction * 100f:0}% of the run. The boundary is dumping water in faster " +
                      "than the terrain can carry it. Lengthen the spin-up ramp, or lower Strength to nearer " +
                      "the curve's own rise rate."
                    : $"  Clean: no early flux spike. Peak is at t={PeakFluxTime:0.##}s of {runEnd:0.##}s " +
                      $"at {SurgeRatio:0.##}x settled.");
            }

            return text.ToString();
        }
    }
}

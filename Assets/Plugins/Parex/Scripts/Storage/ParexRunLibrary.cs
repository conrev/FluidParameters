using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Parex
{
    /// <summary>Locates and inspects recorded runs on disk.
    ///
    /// PeekHeader deliberately reads only the run header and stops, so a consumer can build a catalogue of
    /// every run's parameter vector across a large library without touching any field data. That is what
    /// makes it practical for the duel/gallery side to browse thousands of runs and only open the heavy
    /// blobs for the one it is about to display.</summary>
    public static class ParexRunLibrary
    {
        public static string GetDirectory(string folder)
        {
            return Path.Combine(Application.streamingAssetsPath, folder ?? "Checkpoints");
        }

        public static string GetRunPath(string folder, string runName)
        {
            return Path.Combine(GetDirectory(folder), runName + ParexCheckpointFormat.FileExtension);
        }

        /// <summary>Run names available in a folder, sorted. Names only -- nothing is opened.</summary>
        public static string[] ListRunNames(string folder)
        {
            var directory = GetDirectory(folder);

            if (Directory.Exists(directory) == false)
            {
                return Array.Empty<string>();
            }

            var files = Directory.GetFiles(directory, "*" + ParexCheckpointFormat.FileExtension);
            var names = new string[files.Length];

            for (var i = 0; i < files.Length; i++)
            {
                names[i] = Path.GetFileNameWithoutExtension(files[i]);
            }

            Array.Sort(names, StringComparer.Ordinal);

            return names;
        }

        /// <summary>Reads just the header of a container. Cheap enough to call across a whole library.</summary>
        public static ParexRunHeader PeekHeader(string fullPath)
        {
            using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(stream))
            {
                var magic = reader.ReadUInt32();

                if (magic != ParexCheckpointFormat.Magic)
                {
                    throw new InvalidDataException($"Parex: '{fullPath}' is not a checkpoint container.");
                }

                var version = reader.ReadInt32();

                if (version != ParexCheckpointFormat.Version)
                {
                    throw new InvalidDataException(
                        $"Parex: '{fullPath}' uses format version {version}, this build reads version {ParexCheckpointFormat.Version}.");
                }

                reader.ReadInt64(); // index offset, not needed for a header peek

                return ParexCheckpointIO.ReadHeader(reader);
            }
        }

        /// <summary>Headers for every run in a folder. Runs that fail to parse are skipped with a warning
        /// rather than aborting the scan, so one truncated file cannot hide an entire library.</summary>
        public static List<ParexRunHeader> LoadCatalogue(string folder)
        {
            var directory = GetDirectory(folder);
            var results   = new List<ParexRunHeader>();

            if (Directory.Exists(directory) == false)
            {
                return results;
            }

            var files = Directory.GetFiles(directory, "*" + ParexCheckpointFormat.FileExtension);

            for (var i = 0; i < files.Length; i++)
            {
                try
                {
                    results.Add(PeekHeader(files[i]));
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"Parex: skipping '{files[i]}' -- {e.Message}");
                }
            }

            return results;
        }

        // ----------------------------------------------------------------------------------------------------
        // Resolving a parameter point to a stored run.
        //
        // This is the frontend half of the contract the parameter-space export sets up: the backend proposes a
        // point in parameter space and we resolve it to a run to display. FindRun tries an exact (on-grid)
        // match first and falls back to the nearest recorded point, so it is correct whether the optimiser
        // duels only points that exist in the library or proposes arbitrary continuous ones.
        //
        // Matching rounds to ParexParameterSpace.DefaultDecimals -- the SAME rounding the export uses -- so the
        // axis a backend was handed and the axis it queries against agree. A run stored as amplitude 1.9999999
        // resolves for a query of 2.0.
        // ----------------------------------------------------------------------------------------------------

        /// <summary>Resolves a parameter point to a run: an exact match if one exists, otherwise the nearest
        /// recorded point. Returns null only when the catalogue is empty or the query is empty. Feed the
        /// returned header's RunName straight to ParexRunPlayer.Open.
        ///
        /// For a duel loop, call LoadCatalogue once and pass the cached list to the header overload rather
        /// than re-reading every file per query.</summary>
        public static ParexRunHeader FindRun(string folder, IReadOnlyDictionary<string, float> query)
        {
            return FindRun(LoadCatalogue(folder), query);
        }

        public static ParexRunHeader FindRun(IList<ParexRunHeader> headers, IReadOnlyDictionary<string, float> query)
        {
            if (TryFindExactRun(headers, query, out var exact))
            {
                return exact;
            }

            return FindNearestRun(headers, query);
        }

        /// <summary>Convenience overload taking the parallel name/value arrays a hydrograph already produces
        /// (SearchParameterNames / SearchParameterValues).</summary>
        public static ParexRunHeader FindRun(IList<ParexRunHeader> headers, string[] names, float[] values)
        {
            return FindRun(headers, ToQuery(names, values));
        }

        /// <summary>Exact (rounded) match. True and sets <paramref name="match"/> when a run's recorded vector
        /// equals the query on every queried name; false when no run is on that grid point. This is the fast
        /// path for an on-grid optimiser -- it tells you definitively whether the point was recorded.</summary>
        public static bool TryFindExactRun(
            IList<ParexRunHeader> headers, IReadOnlyDictionary<string, float> query, out ParexRunHeader match)
        {
            match = null;

            if (headers == null || query == null || query.Count == 0)
            {
                return false;
            }

            var collisions = 0;

            for (var i = 0; i < headers.Count; i++)
            {
                if (MatchesExact(headers[i], query) == false)
                {
                    continue;
                }

                if (match == null)
                {
                    match = headers[i];
                }
                else
                {
                    collisions++;
                }
            }

            if (collisions > 0)
            {
                // More than one run rounds to the same point -- usually an accidental re-record or a run name
                // that did not encode enough to stay unique. Keep the first deterministically, but say so.
                Debug.LogWarning(
                    $"Parex: {collisions + 1} runs share the queried parameter point; using '{match.RunName}'. " +
                    "Check for duplicate or overwritten runs.");
            }

            return match != null;
        }

        /// <summary>Nearest recorded run to the query, by Euclidean distance in per-axis-normalised parameter
        /// space. Normalising each axis by its range across the catalogue keeps a large-magnitude axis (period,
        /// ~600) from swamping a small one (amplitude, ~2); without it "nearest" would ignore every fine axis.
        /// Only runs that carry every queried name are eligible. Returns null for an empty catalogue or
        /// query.</summary>
        public static ParexRunHeader FindNearestRun(IList<ParexRunHeader> headers, IReadOnlyDictionary<string, float> query)
        {
            if (headers == null || query == null || query.Count == 0)
            {
                return null;
            }

            // Per-axis range across every run that has the axis, so the normalisation matches the grid extent.
            var min = new Dictionary<string, float>();
            var max = new Dictionary<string, float>();

            foreach (var name in query.Keys)
            {
                var haveAny = false;

                for (var i = 0; i < headers.Count; i++)
                {
                    if (TryGetParameter(headers[i], name, out var v) == false)
                    {
                        continue;
                    }

                    if (haveAny == false || v < min[name]) min[name] = v;
                    if (haveAny == false || v > max[name]) max[name] = v;

                    haveAny = true;
                }
            }

            ParexRunHeader best = null;
            var bestDistance    = float.PositiveInfinity;

            for (var i = 0; i < headers.Count; i++)
            {
                if (TryDistance(headers[i], query, min, max, out var distance) == false)
                {
                    continue;
                }

                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best         = headers[i];
                }
            }

            return best;
        }

        private static bool MatchesExact(ParexRunHeader header, IReadOnlyDictionary<string, float> query)
        {
            foreach (var pair in query)
            {
                if (TryGetParameter(header, pair.Key, out var value) == false)
                {
                    return false;
                }

                if (Round(value) != Round(pair.Value))
                {
                    return false;
                }
            }

            return true;
        }

        // Squared normalised distance over the queried axes. Returns false when the run is missing a queried
        // name, so it cannot be compared and is not a candidate. An axis with zero range contributes nothing.
        private static bool TryDistance(
            ParexRunHeader header, IReadOnlyDictionary<string, float> query,
            Dictionary<string, float> min, Dictionary<string, float> max, out float distanceSq)
        {
            distanceSq = 0f;

            foreach (var pair in query)
            {
                if (TryGetParameter(header, pair.Key, out var value) == false)
                {
                    return false;
                }

                var range = max[pair.Key] - min[pair.Key];

                if (range <= 1e-9f)
                {
                    continue;
                }

                var d = (value - pair.Value) / range;

                distanceSq += d * d;
            }

            return true;
        }

        private static bool TryGetParameter(ParexRunHeader header, string name, out float value)
        {
            value = 0f;

            if (header == null || header.ParameterNames == null || header.ParameterValues == null)
            {
                return false;
            }

            var count = Math.Min(header.ParameterNames.Length, header.ParameterValues.Length);

            for (var i = 0; i < count; i++)
            {
                if (string.Equals(header.ParameterNames[i], name, StringComparison.Ordinal))
                {
                    value = header.ParameterValues[i];

                    return true;
                }
            }

            return false;
        }

        private static float Round(float value)
        {
            return (float)Math.Round(value, ParexParameterSpace.DefaultDecimals);
        }

        private static Dictionary<string, float> ToQuery(string[] names, float[] values)
        {
            var query = new Dictionary<string, float>();

            if (names == null || values == null)
            {
                return query;
            }

            var count = Math.Min(names.Length, values.Length);

            for (var i = 0; i < count; i++)
            {
                if (string.IsNullOrEmpty(names[i]) == false)
                {
                    query[names[i]] = values[i];
                }
            }

            return query;
        }
    }
}

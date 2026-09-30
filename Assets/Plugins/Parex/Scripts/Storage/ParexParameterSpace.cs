using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Parex
{
    /// <summary>The set of distinct values each parameter takes across a library of runs.
    ///
    /// This is the axis description a preference-optimisation backend needs: not the runs themselves, but the
    /// grid they sample. It is built from run headers alone -- no field data is opened -- so it stays cheap
    /// across thousands of runs.
    ///
    /// Names are unioned across the library rather than assumed uniform, so a library that mixes runs with
    /// different parameter vectors still describes cleanly: a parameter absent from some runs simply has
    /// fewer values. A parameter that never varied appears as a single-element list -- that is the honest
    /// description of a fixed datum such as the sill, and it is left to the backend to treat a singleton
    /// axis as a constant rather than a search dimension.</summary>
    public sealed class ParexParameterSpace
    {
        /// <summary>Decimals values are rounded to before they are compared or deduplicated. This is the
        /// contract between the exported parameter space and any lookup against it: a backend that receives
        /// amplitude 2.0 must resolve to the run whose stored 1.9999999 rounds to the same value, so the
        /// export here and ParexRunLibrary's matching must round identically. Change it in one place.</summary>
        public const int DefaultDecimals = 4;

        // First-seen order is preserved so the JSON reads in the natural vector order (sill, base, amplitude,
        // ...) rather than alphabetically. Determinism across a library comes from the caller sorting the
        // file list; within a header the vector order is fixed.
        private readonly List<string> names = new List<string>();

        // Rounded value -> representative, so the emitted number is the clean grid value and not float noise.
        // The rounded float is also the dedup key: equal rounded values are the same float and collapse in
        // the set.
        private readonly Dictionary<string, HashSet<float>> valuesByName = new Dictionary<string, HashSet<float>>();

        private readonly int decimals;

        public int RunCount { get; private set; }

        /// <summary>Parameter names, in the order first encountered.</summary>
        public IReadOnlyList<string> Names { get { return names; } }

        /// <param name="decimals">Values are rounded to this many decimals before being deduplicated, so a
        /// grid authored at (say) 0.05 does not fracture into near-duplicates from float round-off. Four is
        /// ample for the stage and amplitude grids; raise it only if a real axis is finer than 1e-4.</param>
        public ParexParameterSpace(int decimals = DefaultDecimals)
        {
            this.decimals = Math.Max(0, decimals);
        }

        /// <summary>Folds one run's parameter vector into the space.</summary>
        public void Add(ParexRunHeader header)
        {
            if (header == null)
            {
                return;
            }

            RunCount++;

            if (header.ParameterNames == null || header.ParameterValues == null)
            {
                return;
            }

            var count = Math.Min(header.ParameterNames.Length, header.ParameterValues.Length);

            for (var i = 0; i < count; i++)
            {
                var name = header.ParameterNames[i];

                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                if (valuesByName.TryGetValue(name, out var set) == false)
                {
                    set = new HashSet<float>();

                    valuesByName.Add(name, set);
                    names.Add(name);
                }

                set.Add((float)Math.Round(header.ParameterValues[i], decimals));
            }
        }

        /// <summary>Distinct values for one parameter, sorted ascending. Empty if the name is unknown.</summary>
        public float[] Values(string name)
        {
            if (name == null || valuesByName.TryGetValue(name, out var set) == false)
            {
                return Array.Empty<float>();
            }

            var values = new float[set.Count];

            set.CopyTo(values);

            Array.Sort(values);

            return values;
        }

        /// <summary>Number of distinct values a parameter takes. One means it never varied.</summary>
        public int Count(string name)
        {
            return valuesByName.TryGetValue(name, out var set) ? set.Count : 0;
        }

        /// <summary>Size of the full grid: the product of every axis length. This is how many parameter
        /// combinations the library's values span, which is not the same as RunCount -- it exceeds it when
        /// the library samples the grid sparsely, and can overflow, so it saturates at long.MaxValue rather
        /// than wrapping.</summary>
        public long CombinationCount()
        {
            if (names.Count == 0)
            {
                return 0;
            }

            long total = 1;

            for (var i = 0; i < names.Count; i++)
            {
                var axis = Count(names[i]);

                if (axis <= 0)
                {
                    continue;
                }

                if (total > long.MaxValue / axis)
                {
                    return long.MaxValue;
                }

                total *= axis;
            }

            return total;
        }

        /// <summary>Serialises to { "name": [v, v, ...], ... } -- the axis map a backend consumes.</summary>
        public string ToJson(bool pretty = true)
        {
            var format = decimals == 0 ? "0" : "0." + new string('#', decimals);
            var sb      = new StringBuilder();

            sb.Append('{');

            for (var n = 0; n < names.Count; n++)
            {
                var name   = names[n];
                var values = Values(name);

                if (pretty)
                {
                    sb.Append("\n  ");
                }

                sb.Append(EncodeString(name)).Append(':').Append(pretty ? " " : string.Empty).Append('[');

                for (var i = 0; i < values.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(pretty ? ", " : ",");
                    }

                    sb.Append(values[i].ToString(format, CultureInfo.InvariantCulture));
                }

                sb.Append(']');

                if (n < names.Count - 1)
                {
                    sb.Append(',');
                }
            }

            if (pretty && names.Count > 0)
            {
                sb.Append('\n');
            }

            sb.Append('}');

            return sb.ToString();
        }

        /// <summary>Builds a parameter space from a set of headers -- the runtime entry point when the
        /// caller already holds a catalogue.</summary>
        public static ParexParameterSpace FromHeaders(IEnumerable<ParexRunHeader> headers, int decimals = DefaultDecimals)
        {
            var space = new ParexParameterSpace(decimals);

            if (headers != null)
            {
                foreach (var header in headers)
                {
                    space.Add(header);
                }
            }

            return space;
        }

        /// <summary>Scans a StreamingAssets folder and builds the parameter space from every run's header.
        /// Reads headers only, never field data, so it is cheap over a large library.</summary>
        public static ParexParameterSpace Scan(string folder, int decimals = DefaultDecimals)
        {
            return FromHeaders(ParexRunLibrary.LoadCatalogue(folder), decimals);
        }

        // Minimal JSON string encoding. Parameter names are code identifiers in practice, but escaping keeps
        // the output valid if one ever contains a quote, backslash, or control character.
        private static string EncodeString(string value)
        {
            var sb = new StringBuilder(value.Length + 2);

            sb.Append('"');

            foreach (var c in value)
            {
                switch (c)
                {
                    case '"':  sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b");  break;
                    case '\f': sb.Append("\\f");  break;
                    case '\n': sb.Append("\\n");  break;
                    case '\r': sb.Append("\\r");  break;
                    case '\t': sb.Append("\\t");  break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }

            sb.Append('"');

            return sb.ToString();
        }
    }
}

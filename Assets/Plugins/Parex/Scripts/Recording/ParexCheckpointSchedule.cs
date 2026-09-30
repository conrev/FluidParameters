using System;
using System.Collections.Generic;
using UnityEngine;

namespace Parex
{
    public enum ParexScheduleMode
    {
        /// <summary>A checkpoint every Interval simulated seconds.</summary>
        Uniform = 0,

        /// <summary>Count checkpoints spread evenly from 0 to the total duration.</summary>
        EvenlySpaced = 1,

        /// <summary>Count checkpoints spread logarithmically. Fluid transients are front-loaded, so this
        /// covers the early evolution densely and the near-steady tail sparsely for the same storage.</summary>
        Logarithmic = 2,

        /// <summary>An explicit list of simulated times.</summary>
        Explicit = 3
    }

    /// <summary>Builds the list of simulated times at which a run should be captured.
    /// All times are in simulation seconds -- never wall-clock, and never Time.time.</summary>
    [Serializable]
    public sealed class ParexCheckpointSchedule
    {
        [Tooltip("How checkpoint times are distributed across the run.")]
        public ParexScheduleMode Mode = ParexScheduleMode.Uniform;

        [Tooltip("Simulated seconds between checkpoints. Used by Uniform.")]
        public float Interval = 150f;

        [Tooltip("Number of checkpoints. Used by EvenlySpaced and Logarithmic.")]
        public int Count = 24;

        [Tooltip("Explicit checkpoint times in simulated seconds. Used by Explicit.")]
        public float[] ExplicitTimes = Array.Empty<float>();

        [Tooltip("Always capture the initial state at t=0.")]
        public bool IncludeStart = true;

        [Tooltip("Always capture the final state at the end of the run.")]
        public bool IncludeEnd = true;

        /// <summary>Returns the ordered, de-duplicated checkpoint times for a run of the given duration.</summary>
        public float[] Build(float totalSimulatedDuration)
        {
            var duration = Mathf.Max(0f, totalSimulatedDuration);
            var times    = new List<float>();

            switch (Mode)
            {
                case ParexScheduleMode.Uniform:
                {
                    var interval = Mathf.Max(1e-4f, Interval);

                    for (var t = 0f; t <= duration; t += interval)
                    {
                        times.Add(t);
                    }
                }
                break;

                case ParexScheduleMode.EvenlySpaced:
                {
                    var count = Mathf.Max(1, Count);

                    if (count == 1)
                    {
                        times.Add(0f);
                    }
                    else
                    {
                        for (var i = 0; i < count; i++)
                        {
                            times.Add(duration * i / (count - 1));
                        }
                    }
                }
                break;

                case ParexScheduleMode.Logarithmic:
                {
                    var count = Mathf.Max(1, Count);

                    times.Add(0f);

                    if (count > 1 && duration > 0f)
                    {
                        // Spread the remaining points geometrically between a small fraction of the run and
                        // its end, so early transients get the density.
                        var first = Mathf.Max(1e-3f, duration / Mathf.Pow(2f, count - 1));

                        for (var i = 0; i < count - 1; i++)
                        {
                            var fraction = (float)i / (count - 2 > 0 ? count - 2 : 1);

                            times.Add(first * Mathf.Pow(duration / first, fraction));
                        }
                    }
                }
                break;

                case ParexScheduleMode.Explicit:
                {
                    if (ExplicitTimes != null)
                    {
                        for (var i = 0; i < ExplicitTimes.Length; i++)
                        {
                            var t = ExplicitTimes[i];

                            if (t >= 0f && t <= duration)
                            {
                                times.Add(t);
                            }
                        }
                    }
                }
                break;
            }

            if (IncludeStart == true)
            {
                times.Add(0f);
            }

            if (IncludeEnd == true)
            {
                times.Add(duration);
            }

            times.Sort();

            // Collapse duplicates and anything closer together than a single step could resolve.
            var result = new List<float>(times.Count);

            for (var i = 0; i < times.Count; i++)
            {
                if (result.Count == 0 || times[i] - result[result.Count - 1] > 1e-4f)
                {
                    result.Add(times[i]);
                }
            }

            return result.ToArray();
        }

        /// <summary>Number of checkpoints a run of this duration would produce, for inspector budgeting.</summary>
        public int PreviewCount(float totalSimulatedDuration)
        {
            return Build(totalSimulatedDuration).Length;
        }
    }
}

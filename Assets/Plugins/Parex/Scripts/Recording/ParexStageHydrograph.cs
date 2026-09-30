using System;
using System.Collections.Generic;
using UnityEngine;
using FLOW;

namespace Parex
{
    /// <summary>Which hydrograph parameters are recorded into a run's header. Values are bit flags so the
    /// inspector shows a single multi-select field. The order of the flags matches
    /// ParexStageHydrograph.ParameterNames, so a filtered vector stays in the canonical order.</summary>
    [Flags]
    public enum HydrographParameter
    {
        None          = 0,
        SillElevation = 1 << 0,
        BaseStage     = 1 << 1,
        Amplitude     = 1 << 2,
        Period        = 1 << 3,
        PeakPhase     = 1 << 4,
        RiseFraction  = 1 << 5,
        PeakDuration  = 1 << 6,
    }

    /// <summary>Drives a stage (water surface elevation) boundary condition over simulated time.
    ///
    /// For a lake-fed system the forcing is a water level, not a discharge -- flow through the channels is
    /// an outcome of head and geometry rather than something prescribed. FLOW expresses a stage boundary as
    /// the Y position of an AddFluidBelow / RemoveFluidAbove pair: each is clamped by the distance between
    /// the current water surface and the modifier's Y, so together they pull the level toward that height
    /// from both directions. Moving Y over time therefore *is* the stage hydrograph.
    ///
    /// Elevations are expressed relative to <b>SillElevation</b>, a reference crest taken from the terrain.
    /// Anchoring to the structures that actually gate flow keeps the interesting part of the parameter space
    /// from being a thin slice of a large absolute range, and makes the numbers legible to the people
    /// judging the results -- "held 0.2 m above the lower weir" rather than an absolute datum reading.
    ///
    /// This subscribes to ParexRunRecorder.OnBeforeStep so the level advances in lockstep with simulated
    /// time. Driving it from Update would move it once per frame, and a run executes hundreds of steps per
    /// frame.</summary>
    public class ParexStageHydrograph : MonoBehaviour
    {
        [Header("Binding")]
        [Tooltip("Recorder whose stepping drives this curve. Leave empty to drive it manually.")]
        [SerializeField]
        private ParexRunRecorder recorder;

        [Tooltip("Modifiers forming the stage boundary -- typically an AddFluidBelow and a RemoveFluidAbove " +
                 "over the same footprint. Their Y positions are driven together.")]
        [SerializeField]
        private FlowModifier[] boundaryModifiers = Array.Empty<FlowModifier>();

        [Header("Datum")]
        [Tooltip("Reference crest elevation, in world Y. All stage values below are relative to this.")]
        [SerializeField]
        private float sillElevation;

        [Header("Seasonal curve (metres relative to sill)")]
        [Tooltip("Dry-season floor. Negative means the level sits below the sill and flow stops.")]
        [SerializeField]
        private float baseStage = -0.2f;

        [Tooltip("Seasonal range from the floor to the peak.")]
        [SerializeField]
        private float amplitude = 0.6f;

        [Tooltip("Length of one seasonal cycle, in simulated seconds.")]
        [SerializeField]
        private float period = 600f;

        [Tooltip("Where in the cycle the rise begins, as a fraction of the period.")]
        [Range(0f, 1f)]
        [SerializeField]
        private float peakPhase;

        [Tooltip("Fraction of the non-plateau cycle spent rising. Below 0.5 gives the fast rise and slow " +
                 "recession typical of a flood pulse; 0.5 is symmetric.")]
        [Range(0.01f, 0.99f)]
        [SerializeField]
        private float riseFraction = 0.3f;

        [Tooltip("Fraction of the cycle the peak is held before receding.")]
        [Range(0f, 0.9f)]
        [SerializeField]
        private float peakDuration = 0.2f;

        [Header("Spin-up (negative simulated time)")]
        [Tooltip("Elevation the boundary ramps FROM during warm-up, in world Y. Set it at or below the " +
                 "starting water surface: the boundary is a two-sided clamp, so a start above the current " +
                 "level fills, and a start below it drains.")]
        [SerializeField]
        private float spinUpStartElevation;

        [Tooltip("Ramp the prescribed level in over the recorder's warm-up instead of imposing it at once. " +
                 "Imposing a level abruptly makes the per-step deficit equal to the whole depth, so the " +
                 "boundary injects it in a single step and the solver answers with a surge. Ramping keeps " +
                 "the deficit small throughout, which preserves the pinned-level behaviour without the " +
                 "shock. Set this to match the recorder's Warmup Duration.")]
        [SerializeField]
        private float spinUpDuration = 0f;

        [Header("Recording")]
        [Tooltip("Which parameters are written into the run header, and so become the axes a preference " +
                 "backend searches over. Leave a parameter out and it is still applied to the simulation -- " +
                 "it is simply recorded as fixed context rather than a search dimension. Default is the two " +
                 "that a pair of stills can actually show: base stage and amplitude.")]
        [SerializeField]
        private HydrographParameter searchParameters = HydrographParameter.BaseStage | HydrographParameter.Amplitude;

        private bool subscribed;

        public float SillElevation { get { return sillElevation; } set { sillElevation = value; } }
        public float BaseStage { get { return baseStage; } set { baseStage = value; } }
        public float Amplitude { get { return amplitude; } set { amplitude = value; } }
        public float Period { get { return period; } set { period = value; } }
        public float PeakPhase { get { return peakPhase; } set { peakPhase = value; } }
        public float RiseFraction { get { return riseFraction; } set { riseFraction = value; } }
        public float PeakDuration { get { return peakDuration; } set { peakDuration = value; } }

        public float SpinUpStartElevation { get { return spinUpStartElevation; } set { spinUpStartElevation = value; } }
        public float SpinUpDuration { get { return spinUpDuration; } set { spinUpDuration = value; } }

        /// <summary>Peak rate of level change across the season, in metres per simulated second. The
        /// modifier Strength must exceed this or the boundary lags the curve rather than tracking it.</summary>
        public float MaxRiseRate(int samples = 720)
        {
            samples = Mathf.Max(2, samples);

            var dt = period / samples;
            var rate = 0f;
            var prev = EvaluateSeason(0f);

            for (var i = 1; i <= samples; i++)
            {
                var next = EvaluateSeason(period * i / (float)samples);
                var d = (next - prev) / Mathf.Max(1e-6f, dt);

                if (d > rate)
                {
                    rate = d;
                }

                prev = next;
            }

            return rate;
        }

        public ParexRunRecorder Recorder
        {
            get { return recorder; }
            set
            {
                Unsubscribe();

                recorder = value;

                Subscribe();
            }
        }

        /// <summary>Parameter names in the same order as ParameterValues, for recording into a run header so
        /// a stored run describes the hydrograph that produced it.</summary>
        public static readonly string[] ParameterNames =
        {
            "sillElevation", "baseStage", "amplitude", "period", "peakPhase", "riseFraction", "peakDuration"
        };

        public float[] ParameterValues
        {
            get
            {
                return new[]
                {
                    sillElevation, baseStage, amplitude, period, peakPhase, riseFraction, peakDuration
                };
            }
        }

        /// <summary>One flag per entry of ParameterNames, in the same order, so a name, its value, and its
        /// flag are always found at the same index.</summary>
        public static readonly HydrographParameter[] ParameterFlags =
        {
            HydrographParameter.SillElevation,
            HydrographParameter.BaseStage,
            HydrographParameter.Amplitude,
            HydrographParameter.Period,
            HydrographParameter.PeakPhase,
            HydrographParameter.RiseFraction,
            HydrographParameter.PeakDuration,
        };

        /// <summary>Which parameters are recorded as search axes. The rest are still applied to the
        /// simulation; they are just not written into the header.</summary>
        public HydrographParameter SearchParameters
        {
            get { return searchParameters; }
            set { searchParameters = value; }
        }

        /// <summary>Names of only the recorded (search) parameters, in canonical order. This is what a driver
        /// hands to ParexRunRecorder.RecordRun so the header -- and the parameter-space export built from it
        /// -- describes just the axes that actually vary.</summary>
        public string[] SearchParameterNames
        {
            get
            {
                var names = new List<string>();

                for (var i = 0; i < ParameterNames.Length; i++)
                {
                    if ((searchParameters & ParameterFlags[i]) != 0)
                    {
                        names.Add(ParameterNames[i]);
                    }
                }

                return names.ToArray();
            }
        }

        /// <summary>Values of only the recorded (search) parameters, index-aligned with
        /// SearchParameterNames.</summary>
        public float[] SearchParameterValues
        {
            get
            {
                var chosen = new List<float>();
                var values = ParameterValues;

                for (var i = 0; i < ParameterFlags.Length; i++)
                {
                    if ((searchParameters & ParameterFlags[i]) != 0)
                    {
                        chosen.Add(values[i]);
                    }
                }

                return chosen.ToArray();
            }
        }

        /// <summary>Water surface elevation, in world Y, at the given simulated time.
        ///
        /// Negative times are the recorder's warm-up: the level ramps from SpinUpStartElevation up to the
        /// season's t=0 value, reaching it exactly at t=0. Ramping rather than imposing matters because the
        /// boundary adds min(Strength * dt, deficit) per step -- with the level imposed at once the deficit
        /// is the entire depth and lands in a single step, whereas a ramp keeps the deficit small so the
        /// same high Strength still pins the level but never shocks the solver.</summary>
        public float Evaluate(float simTime)
        {
            if (simTime < 0f)
            {
                if (spinUpDuration <= 0f)
                {
                    return EvaluateSeason(0f);
                }

                var k = Mathf.Clamp01(1f + simTime / spinUpDuration);

                return Mathf.SmoothStep(spinUpStartElevation, EvaluateSeason(0f), k);
            }

            return EvaluateSeason(simTime);
        }

        /// <summary>The seasonal curve alone, with no spin-up applied.</summary>
        public float EvaluateSeason(float simTime)
        {
            var cycle = Mathf.Max(1e-4f, period);
            var u = Mathf.Repeat(simTime / cycle - peakPhase, 1f);

            return sillElevation + baseStage + amplitude * Shape(u);
        }

        /// <summary>Normalised seasonal shape over one cycle: rise, optional plateau, recession.
        /// Smoothstep is used rather than linear ramps so the level has no corners -- a kink in the boundary
        /// height shows up as an artificial surge travelling into the domain.</summary>
        private float Shape(float u)
        {
            var hold = Mathf.Clamp(peakDuration, 0f, 0.9f);
            var span = Mathf.Max(1e-4f, 1f - hold);
            var rise = span * Mathf.Clamp(riseFraction, 0.01f, 0.99f);
            var fall = Mathf.Max(1e-4f, span - rise);

            if (u < rise)
            {
                return Mathf.SmoothStep(0f, 1f, u / rise);
            }

            if (u < rise + hold)
            {
                return 1f;
            }

            return Mathf.SmoothStep(1f, 0f, (u - rise - hold) / fall);
        }

        /// <summary>Moves the boundary modifiers to the stage for the given simulated time.</summary>
        public void ApplyStage(float simTime)
        {
            var y = Evaluate(simTime);

            for (var i = 0; i < boundaryModifiers.Length; i++)
            {
                var modifier = boundaryModifiers[i];

                if (modifier == null)
                {
                    continue;
                }

                var position = modifier.transform.position;

                position.y = y;

                modifier.transform.position = position;
            }
        }

        /// <summary>Samples the curve over one full period, for plotting or sanity checking.</summary>
        public float[] SampleCurve(int samples)
        {
            samples = Mathf.Max(2, samples);

            var values = new float[samples];

            for (var i = 0; i < samples; i++)
            {
                values[i] = Evaluate(period * i / (samples - 1));
            }

            return values;
        }

        private void OnEnable()
        {
            Subscribe();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void Subscribe()
        {
            if (subscribed == false && recorder != null)
            {
                recorder.OnBeforeStep += ApplyStage;

                subscribed = true;

                // A ramp longer than the warm-up is cut off partway: the level jumps to the season's t=0
                // value at the moment recording begins, putting the surge back inside the recorded window --
                // the exact problem the ramp exists to avoid, and silent without this.
                if (spinUpDuration > recorder.WarmupDuration + 1e-4f)
                {
                    Debug.LogWarning(
                        $"Parex: spin-up ({spinUpDuration}s) is longer than the recorder's warm-up " +
                        $"({recorder.WarmupDuration}s), so the ramp will be truncated and the level will " +
                        "jump when recording starts. Set the warm-up to at least the spin-up duration.", this);
                }
            }
        }

        private void Unsubscribe()
        {
            if (subscribed == true && recorder != null)
            {
                recorder.OnBeforeStep -= ApplyStage;

                subscribed = false;
            }
        }

        [ContextMenu("Log Curve")]
        private void LogCurve()
        {
            var samples = SampleCurve(21);
            var text = new System.Text.StringBuilder();

            var rise = MaxRiseRate();

            text.AppendLine($"Stage hydrograph over one period ({period}s), sill at {sillElevation}:");
            text.AppendLine($"  peak rise rate : {rise:0.######} m/s  ->  set modifier Strength above this, " +
                            "or the boundary lags the curve instead of tracking it.");

            if (spinUpDuration > 0f)
            {
                var span = Mathf.Abs(EvaluateSeason(0f) - spinUpStartElevation);

                text.AppendLine($"  spin-up        : {span:0.###} m over {spinUpDuration}s " +
                                $"({span / Mathf.Max(1e-4f, spinUpDuration):0.######} m/s average)");
            }
            else
            {
                text.AppendLine("  spin-up        : DISABLED -- the level is imposed at once, so expect a " +
                                "startup surge in the recorded window.");
            }


            for (var i = 0; i < samples.Length; i++)
            {
                var t = period * i / (samples.Length - 1);
                var relative = samples[i] - sillElevation;
                var bar = new string('#', Mathf.Max(0, Mathf.RoundToInt((relative - baseStage) * 20f)));

                text.AppendLine($"  t={t,8:0.#}  y={samples[i],8:0.###}  ({relative:+0.###;-0.###;0}) {bar}");
            }

            Debug.Log(text.ToString(), this);
        }
    }
}

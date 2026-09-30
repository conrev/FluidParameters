using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using FLOW;
using CW.Common;

namespace Parex
{
    /// <summary>How the simulation is returned to a known state before a run starts.</summary>
    public enum ParexResetMode
    {
        /// <summary>Start from whatever state the simulation is already in.</summary>
        None = 0,

        /// <summary>Load a FlowSnapshot, typically the project's empty one. This is what the existing
        /// steady-state pipeline does, so it reproduces the same starting conditions exactly.</summary>
        Snapshot = 1,

        /// <summary>Zero the fluid textures directly, with no file dependency. Ground height is left
        /// untouched because it defines the terrain. Note that wet height shares texture A with ground
        /// height and is therefore not cleared -- use Snapshot mode if the simulation uses wetness.</summary>
        ClearFluid = 2
    }

    /// <summary>Records full-field, resumable checkpoints of a FLOW simulation across a run.
    ///
    /// The component is entirely opt-in: it does nothing until RecordRun (or the Begin/Capture/End API) is
    /// called, so adding it to a scene cannot change existing behaviour. It writes to its own output folder
    /// and never touches the Runs/Snapshots/Thumbnails produced by the existing steady-state pipeline.
    ///
    /// Stepping is driven manually rather than through FixedUpdate, so a run's simulated duration is exact
    /// and independent of frame rate and Time.timeScale. Simulation time is accumulated here -- Time.time
    /// tracks scaled wall-clock and only coincides with simulated time while FixedUpdate drives the sim.</summary>
    public class ParexRunRecorder : MonoBehaviour
    {
        [Header("Simulation")]
        [SerializeField]
        private FlowSimulation simulation;

        [Header("Schedule (simulated seconds)")]
        [Tooltip("How long each run is simulated for, in simulated seconds.")]
        [SerializeField]
        private float totalSimulatedDuration = 600f;

        [Tooltip("Delta passed to UpdateFluidTransport for every step. Larger values cost less compute but " +
                 "the solver has a stability limit -- raise this carefully.")]
        [SerializeField]
        private float fixedStepDelta = 0.02f;

        [SerializeField]
        private ParexCheckpointSchedule schedule = new ParexCheckpointSchedule();

        [Tooltip("Simulated seconds to step before the checkpoint schedule starts, so the boundary can " +
                 "equilibrate and t=0 records a settled state instead of a filling transient. During " +
                 "warm-up simTime runs negative, from -WarmupDuration up to 0, which lets a boundary " +
                 "driver ramp its level in rather than imposing it abruptly.")]
        [SerializeField]
        private float warmupDuration = 0f;

        [Header("Reset")]
        [Tooltip("How the simulation is returned to a known state before each run. Without this, a run " +
                 "starts from wherever the previous one finished.")]
        [SerializeField]
        private ParexResetMode resetMode = ParexResetMode.None;

        [Tooltip("FlowSnapshot used by Snapshot reset mode.")]
        [SerializeField]
        private FlowSnapshot resetSnapshot;

        [Tooltip("Snapshot to load when resetting. The {0} placeholder is replaced with the simulation " +
                 "GameObject's name, matching FlowSnapshot's own path convention.")]
        [SerializeField]
        private string resetSnapshotTitle = "Snapshots/Empty{0}.json";

        [Header("Fluid Sources")]
        [Tooltip("Modifiers to activate for the duration of a run, restored to their previous state " +
                 "afterwards. Reset only clears fluid state -- it does not enable scene objects -- so " +
                 "without the sources listed here (or enabled by your own driver) a run simulates an empty " +
                 "basin and silently produces a valid but dead file.")]
        [SerializeField]
        private FlowModifier[] activateDuringRun = Array.Empty<FlowModifier>();

        [Tooltip("Warn when a run starts with no continuously-applied modifiers active. Strongly " +
                 "recommended: a run with no fluid source completes normally and writes a valid file.")]
        [SerializeField]
        private bool warnWhenNoFluidSources = true;

        private readonly List<GameObject> reactivated = new List<GameObject>();

        [Header("Capture")]
        [Tooltip("Also capture the six particle textures. Leave off when the simulation has no particles.")]
        [SerializeField]
        private bool captureParticles;

        [Tooltip("Lossless Deflate over stored payloads. Never reduces precision.")]
        [SerializeField]
        private bool compressPayloads = true;

        [Tooltip("Byte-compare on a content-hash match before reusing a payload. Costs a small re-read and " +
                 "removes any reliance on hash collision resistance.")]
        [SerializeField]
        private bool verifyDeduplication = true;

        [Header("Output")]
        [Tooltip("Folder for checkpoint containers, relative to StreamingAssets.")]
        [SerializeField]
        private string outputFolder = "Checkpoints";

        [Header("Stepping")]
        [Tooltip("Physics steps to run between coroutine yields. Higher is faster but less responsive.")]
        [SerializeField]
        private int stepsPerYield = 500;

        [Tooltip("Disable FlowManager components while recording. FlowManager steps every simulation from " +
                 "its own FixedUpdate, which would double-step the run and desynchronise simulated time. " +
                 "Leave this on unless something else already guarantees the manager is inactive.")]
        [SerializeField]
        private bool suspendFlowManager = true;

        private FlowSnapshotData      scratch;
        private ParexCheckpointWriter writer;

        private readonly ParexFlowManagerSuspender suspender = new ParexFlowManagerSuspender();

        private readonly List<ParexCheckpointEntry> entryBuffer = new List<ParexCheckpointEntry>();

        private float simTime;
        private long  stepIndex;

        /// <summary>Invoked immediately before each physics step, carrying the simulated time that step
        /// begins from, and once more before the first checkpoint is captured.
        ///
        /// This exists so time-varying boundary conditions can advance in lockstep with simulated time.
        /// Driving them from Update instead would move them once per frame, and since a run executes
        /// hundreds of steps per frame the boundary would advance as a coarse staircase -- aliasing against
        /// the intended signal and injecting a small artificial surge at every jump.</summary>
        public event Action<float> OnBeforeStep;

        public bool IsRecording { get { return writer != null; } }

        public float SimTime { get { return simTime; } }

        public long StepIndex { get { return stepIndex; } }

        public float TotalSimulatedDuration
        {
            get { return totalSimulatedDuration; }
            set { totalSimulatedDuration = Mathf.Max(0f, value); }
        }

        public float FixedStepDelta
        {
            get { return fixedStepDelta; }
            set { fixedStepDelta = Mathf.Max(1e-5f, value); }
        }

        public ParexCheckpointSchedule Schedule { get { return schedule; } }

        public float WarmupDuration
        {
            get { return warmupDuration; }
            set { warmupDuration = Mathf.Max(0f, value); }
        }

        public FlowSimulation Simulation
        {
            get { return simulation; }
            set { simulation = value; }
        }

        public string OutputDirectory
        {
            get { return Path.Combine(Application.streamingAssetsPath, outputFolder); }
        }

        public string GetRunPath(string runName)
        {
            return Path.Combine(OutputDirectory, runName + ParexCheckpointFormat.FileExtension);
        }

        public int TextureMask
        {
            get
            {
                return captureParticles == true
                    ? ParexCheckpointFormat.AllTextureMask
                    : ParexCheckpointFormat.FluidTextureMask;
            }
        }

        /// <summary>Drives a complete run: steps the simulation for the configured duration, capturing at
        /// each scheduled time, and writes a single checkpoint container.</summary>
        public IEnumerator RecordRun(string runName, string[] parameterNames, float[] parameterValues)
        {
            if (simulation == null)
            {
                Debug.LogError("Parex: no FlowSimulation assigned to the recorder.", this);

                yield break;
            }

            if (string.IsNullOrEmpty(runName) == true)
            {
                Debug.LogError("Parex: a run name is required.", this);

                yield break;
            }

            if (fixedStepDelta <= 0f)
            {
                Debug.LogError("Parex: fixedStepDelta must be greater than zero.", this);

                yield break;
            }

            var times = schedule.Build(totalSimulatedDuration);

            if (times.Length == 0)
            {
                Debug.LogWarning($"Parex: schedule produced no checkpoints for run '{runName}'.", this);

                yield break;
            }

            var restoreSimulating = simulation.Simulating;

            var nextCheckpoint  = 0;
            var stepsSinceYield = 0;

            try
            {
                // FlowManager steps every simulation from its own FixedUpdate. Leaving it active while we
                // step manually would advance the fluid twice per frame and make simTime a lie.
                SuspendManagers();

                // UpdateFluidForces and UpdateFluidTransport are both gated on `simulating` and silently do
                // nothing when it is false, which would otherwise yield a run of identical checkpoints.
                simulation.Simulating = true;

                ActivateRunModifiers();

                // Give Unity a frame so newly enabled modifiers run OnEnable (registering in
                // FlowModifier.Instances) and any ApplyType.Once modifier fires from its own Update, which
                // FlowManager does not drive. Without this they would land partway through the run instead
                // of before it.
                yield return null;

                // Must happen before the run opens, so the checkpoint captured at t=0 is the clean initial
                // state rather than whatever the previous run left behind.
                ResetSimulation();

                BeginRun(runName, parameterNames, parameterValues);

                WarnIfNoFluidSources(runName);

                // Warm-up. simTime runs negative here so a boundary driver can tell ramp from season, and
                // nothing is captured: t=0 should be a settled state, not a filling transient. Imposing a
                // boundary level abruptly on an empty basin injects the whole depth in one step, and the
                // resulting surge carries momentum that keeps sloshing long after the depth field looks
                // calm -- which would otherwise be recorded as if it were signal.
                var warmupSteps = warmupDuration > 0f
                    ? Mathf.RoundToInt(warmupDuration / fixedStepDelta)
                    : 0;

                if (warmupSteps > 0)
                {
                    simTime = -warmupSteps * fixedStepDelta;

                    for (var i = 0; i < warmupSteps; i++)
                    {
                        Step();

                        stepsSinceYield++;

                        if (stepsSinceYield >= Mathf.Max(1, stepsPerYield))
                        {
                            stepsSinceYield = 0;

                            yield return null;
                        }
                    }

                    // Snap away accumulated float drift so checkpoint times stay exact.
                    simTime = 0f;
                }

                // Position time-varying boundaries for t=0 before the first checkpoint is captured,
                // otherwise checkpoint 0 records the state they happened to be left in.
                OnBeforeStep?.Invoke(simTime);

                while (nextCheckpoint < times.Length)
                {
                    while (nextCheckpoint < times.Length && simTime >= times[nextCheckpoint] - 1e-4f)
                    {
                        CaptureCheckpoint();

                        nextCheckpoint++;
                    }

                    if (nextCheckpoint >= times.Length)
                    {
                        break;
                    }

                    Step();

                    stepsSinceYield++;

                    if (stepsSinceYield >= Mathf.Max(1, stepsPerYield))
                    {
                        stepsSinceYield = 0;

                        yield return null;
                    }
                }
            }
            finally
            {
                EndRun();

                simulation.Simulating = restoreSimulating;

                RestoreRunModifiers();

                ResumeManagers();
            }
        }

        private void ActivateRunModifiers()
        {
            reactivated.Clear();

            for (var i = 0; i < activateDuringRun.Length; i++)
            {
                var modifier = activateDuringRun[i];

                if (modifier == null)
                {
                    continue;
                }

                // Both gates matter: FlowModifier.OnEnable only runs, and only then registers the modifier
                // in Instances, when the GameObject is active AND the component is enabled. Activating the
                // object alone silently leaves a disabled component unregistered.
                if (modifier.enabled == false)
                {
                    modifier.enabled = true;
                }

                var target = modifier.gameObject;

                if (target.activeSelf == false)
                {
                    target.SetActive(true);

                    reactivated.Add(target);
                }
            }
        }

        private void RestoreRunModifiers()
        {
            for (var i = 0; i < reactivated.Count; i++)
            {
                if (reactivated[i] != null)
                {
                    reactivated[i].SetActive(false);
                }
            }

            reactivated.Clear();
        }

        /// <summary>A run with no effective fluid source steps normally and writes a perfectly valid
        /// container that happens to hold an empty basin at every checkpoint. Cheap to detect, expensive to
        /// discover after generating a library, so this reports exactly what is registered rather than just
        /// that something is wrong.
        ///
        /// Only ApplyType.Continuously modifiers participate in stepping -- that is what FlowManager does
        /// and what Step mirrors. An ApplyType.Once modifier fires from FlowModifier's own Update instead,
        /// so it contributes a single dose partway through a run rather than a sustained source.</summary>
        private void WarnIfNoFluidSources(string runName)
        {
            if (warnWhenNoFluidSources == false)
            {
                return;
            }

            var total        = 0;
            var continuous   = 0;
            var effective    = 0;
            var details      = new StringBuilder();

            foreach (var modifier in FlowModifier.Instances)
            {
                total++;

                if (modifier.Apply == FlowModifier.ApplyType.Continuously)
                {
                    continuous++;

                    if (modifier.Strength != 0f)
                    {
                        effective++;
                    }
                }

                details.AppendLine(
                    $"    {modifier.name}: Apply={modifier.Apply}, Strength={modifier.Strength}, " +
                    $"enabled={modifier.enabled}, activeInHierarchy={modifier.gameObject.activeInHierarchy}");
            }

            if (effective > 0)
            {
                return;
            }

            var reason = total == 0
                ? "no FlowModifier is registered at all (each one needs its GameObject active AND its component enabled)"
                : continuous == 0
                    ? "modifiers are registered but none use Apply=Continuously, so stepping never applies them"
                    : "the continuously-applied modifiers all have Strength=0";

            Debug.LogWarning(
                $"Parex: run '{runName}' has no effective fluid source -- {reason}. Every checkpoint will be " +
                $"identical and the container will hold an empty basin.\n" +
                $"  registered modifiers: {total} (continuous: {continuous}, with non-zero strength: {effective})\n" +
                (details.Length > 0 ? details.ToString() : "    (none)\n") +
                "  Fix: list the inflow/outflow modifiers under Fluid Sources on this recorder, and make sure " +
                "their Apply mode is Continuously.", this);
        }

        /// <summary>Returns the simulation to a known starting state according to the configured reset mode.
        /// Safe to call directly when something else owns the run lifecycle.</summary>
        public void ResetSimulation()
        {
            if (simulation == null)
            {
                return;
            }

            switch (resetMode)
            {
                case ParexResetMode.Snapshot:
                {
                    if (resetSnapshot == null)
                    {
                        Debug.LogWarning(
                            "Parex: reset mode is Snapshot but no FlowSnapshot is assigned; skipping reset.", this);

                        return;
                    }

                    resetSnapshot.Title = resetSnapshotTitle;
                    resetSnapshot.LoadFromFile();
                }
                break;

                case ParexResetMode.ClearFluid:
                {
                    // Texture A is deliberately skipped: its red channel is the ground height, which defines
                    // the terrain and must survive a reset.
                    ClearTexture(simulation.CurrentFlowDataB);
                    ClearTexture(simulation.CurrentFlowDataC);
                    ClearTexture(simulation.CurrentFlowDataD);
                    ClearTexture(simulation.CurrentFlowDataE);
                    ClearTexture(simulation.CurrentFlowDataF);
                }
                break;
            }
        }

        private static void ClearTexture(RenderTexture texture)
        {
            if (texture == null)
            {
                return;
            }

            CwHelper.BeginActive(texture);
                GL.Clear(false, true, Color.clear);
            CwHelper.EndActive();
        }

        private void SuspendManagers()
        {
            if (suspendFlowManager == true)
            {
                suspender.Suspend();
            }
        }

        private void ResumeManagers()
        {
            suspender.Resume();
        }

        /// <summary>Advances the simulation by exactly one step.
        ///
        /// This mirrors what FlowManager.UpdateAllSimulations does per fixed update, because a step is more
        /// than forces plus transport: emitters and drains are FlowModifier components applied by the
        /// manager, not by the simulation itself. Stepping without them would run the whole simulation with
        /// no sources or sinks -- the fluid would simply settle.
        ///
        /// Forces and transport must also alternate; FLOW gates them on an internal flag, so calling either
        /// twice in a row silently does nothing.</summary>
        public void Step()
        {
            OnBeforeStep?.Invoke(simTime);

            simulation.UpdateFluidForces();
            simulation.UpdateFluidTransport(fixedStepDelta);

            foreach (var modifier in FlowModifier.Instances)
            {
                if (modifier.Apply == FlowModifier.ApplyType.Continuously)
                {
                    modifier.ApplyNow(fixedStepDelta);
                }
            }

            simulation.UpdateParticles(fixedStepDelta);
            simulation.UpdateFluidWetness(fixedStepDelta);

            simulation.NotifyUpdated();

            simTime += fixedStepDelta;
            stepIndex++;
        }

        /// <summary>Opens a container for a run. Use with CaptureCheckpoint and EndRun when something else
        /// owns the stepping loop.</summary>
        public void BeginRun(string runName, string[] parameterNames, float[] parameterValues)
        {
            if (writer != null)
            {
                Debug.LogWarning("Parex: a run is already open; closing it first.", this);

                EndRun();
            }

            simTime   = 0f;
            stepIndex = 0;

            var header = new ParexRunHeader();

            header.RunName                = runName;
            header.GridWidth              = simulation.ColumnCount.x;
            header.GridHeight             = simulation.ColumnCount.z;
            header.ColumnSeparation       = simulation.ColumnSeparation;
            header.FixedStepDelta         = fixedStepDelta;
            header.TotalSimulatedDuration = totalSimulatedDuration;
            header.WarmupDuration         = warmupDuration;
            header.ParameterNames         = parameterNames ?? Array.Empty<string>();
            header.ParameterValues        = parameterValues ?? Array.Empty<float>();
            header.TextureMask            = TextureMask;

            writer = new ParexCheckpointWriter(GetRunPath(runName), header, compressPayloads, verifyDeduplication);

            if (scratch == null)
            {
                scratch = new FlowSnapshotData();
            }
        }

        /// <summary>Captures the current simulation state as a checkpoint.</summary>
        public void CaptureCheckpoint()
        {
            if (writer == null)
            {
                Debug.LogWarning("Parex: CaptureCheckpoint called with no run open.", this);

                return;
            }

            ParexSnapshotBridge.CaptureRaw(scratch, simulation);

            entryBuffer.Clear();

            var mask = TextureMask;

            for (var i = 0; i < ParexCheckpointFormat.TextureCount; i++)
            {
                var texture = (ParexTexture)i;

                if (ParexCheckpointFormat.MaskContains(mask, texture) == false)
                {
                    continue;
                }

                var payload = ParexSnapshotBridge.Serialize(scratch, texture, out var format, out var size);

                if (payload == null)
                {
                    continue;
                }

                var blobId = writer.AddBlob(payload, format, size);

                if (blobId >= 0)
                {
                    entryBuffer.Add(new ParexCheckpointEntry(texture, blobId));
                }
            }

            writer.AddCheckpoint(simTime, stepIndex, entryBuffer);

            ParexSnapshotBridge.ReleaseReadable(scratch);
        }

        /// <summary>Closes the container, writing the blob table and checkpoint index.</summary>
        public void EndRun()
        {
            if (writer == null)
            {
                return;
            }

            var path        = writer.Path;
            var checkpoints = writer.CheckpointCount;
            var rawBytes    = writer.RawBytesSeen;
            var savedBytes  = writer.DeduplicatedBytesSaved;

            writer.Dispose();
            writer = null;

            ParexSnapshotBridge.ReleaseAll(scratch);

            var storedBytes = 0L;

            if (File.Exists(path) == true)
            {
                storedBytes = new FileInfo(path).Length;
            }

            Debug.Log(
                $"Parex: wrote {checkpoints} checkpoints to '{path}'. " +
                $"Raw {FormatBytes(rawBytes)}, stored {FormatBytes(storedBytes)} " +
                $"({Ratio(rawBytes, storedBytes)}), dedup saved {FormatBytes(savedBytes)}.", this);
        }

        private void OnDisable()
        {
            // Never leave a container half-written, never leak pooled RenderTextures, and never leave the
            // scene's FlowManagers switched off because a run was interrupted.
            EndRun();

            ResumeManagers();

            if (scratch != null)
            {
                ParexSnapshotBridge.ReleaseAll(scratch);

                scratch = null;
            }
        }

        private static string Ratio(long raw, long stored)
        {
            if (stored <= 0)
            {
                return "n/a";
            }

            return $"{(double)raw / stored:0.00}x";
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes < 1024L)          return $"{bytes} B";
            if (bytes < 1024L * 1024L)  return $"{bytes / 1024.0:0.0} KB";
            if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):0.0} MB";

            return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        }
    }
}

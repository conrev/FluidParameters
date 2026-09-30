using System;
using UnityEngine;
using FLOW;
using CW.Common;

namespace Parex
{
    /// <summary>Loads a recorded run and restores any of its checkpoints into a live FlowSimulation.
    ///
    /// Restoring writes the stored fields straight back into the simulation's own RenderTextures, so the
    /// existing FLOW surface renders it exactly as it rendered the original -- this is the same mechanism
    /// the current single-snapshot prototype uses to display a saved run, just addressed by checkpoint.
    ///
    /// Because a checkpoint is complete physics state and not merely something renderable, Resume hands the
    /// simulation back to FlowManager and it carries on from that point.
    ///
    /// The container is held open while a run is loaded, so scrubbing is a seek and a read rather than a
    /// reopen. Call Close (or disable the component) to release it.</summary>
    public class ParexRunPlayer : MonoBehaviour
    {
        [Header("Simulation")]
        [SerializeField]
        private FlowSimulation simulation;

        [Header("Source")]
        [Tooltip("Folder holding recorded runs, relative to StreamingAssets.")]
        [SerializeField]
        private string sourceFolder = "Checkpoints";

        [Tooltip("Run to open on Start when Open On Start is enabled.")]
        [SerializeField]
        private string runName;

        [SerializeField]
        private bool openOnStart;

        [Header("Playback")]
        [Tooltip("Hold the fluid still while a run is open, by clearing FlowSimulation.Simulating. This alone " +
                 "is what stops a restored checkpoint from evolving.")]
        [SerializeField]
        private bool freezeWhileScrubbing = true;

        [Tooltip("Also disable the scene's FlowManager components.\n\n" +
                 "Only needed when the scene contains Continuously-applied FlowModifiers: those are applied by " +
                 "FlowManager regardless of Simulating, so emitters would pump fluid into the frozen " +
                 "checkpoint.\n\n" +
                 "Turn this OFF for a playback-only scene. FlowManager.FixedUpdate is also what calls " +
                 "UpdateAllSamples(), which feeds every FlowSample -- so suspending it stops FlowFloat, " +
                 "FlowSample and anything else reading the fluid, even though the field itself is fine.")]
        [SerializeField]
        private bool suspendFlowManagers = true;

        private ParexCheckpointReader reader;

        private readonly ParexFlowManagerSuspender suspender = new ParexFlowManagerSuspender();

        private int currentIndex = -1;

        public bool IsOpen { get { return reader != null; } }

        public ParexRunHeader Header { get { return reader != null ? reader.Header : null; } }

        public int CheckpointCount { get { return reader != null ? reader.CheckpointCount : 0; } }

        public int CurrentIndex { get { return currentIndex; } }

        public string RunName { get { return runName; } }

        public FlowSimulation Simulation
        {
            get { return simulation; }
            set { simulation = value; }
        }

        /// <summary>True once a run is open and a checkpoint has actually been restored. Worth testing before
        /// trusting CurrentSimTime, because a run's first checkpoint sits at t=0 and is indistinguishable
        /// from the nothing-loaded fallback by value alone.</summary>
        public bool HasCurrent
        {
            get { return currentIndex >= 0 && currentIndex < CheckpointCount; }
        }

        /// <summary>Simulated time of the checkpoint currently on screen, or 0 when none is loaded.</summary>
        public float CurrentSimTime
        {
            get { return HasCurrent == true ? reader.Checkpoints[currentIndex].SimTime : 0f; }
        }

        /// <summary>Simulated time of the last checkpoint, i.e. the scrubbable range.</summary>
        public float Duration
        {
            get { return CheckpointCount > 0 ? reader.Checkpoints[CheckpointCount - 1].SimTime : 0f; }
        }

        private void Start()
        {
            if (openOnStart == true && string.IsNullOrEmpty(runName) == false)
            {
                Open(runName);
            }
        }

        /// <summary>Raised after a run is successfully opened (by Open or OpenPath) and its first checkpoint is
        /// shown. A timeline UI can subscribe to re-range itself, so no caller has to remember to.</summary>
        public event Action OnRunOpened;

        /// <summary>Opens a run by name from the configured folder and shows its first checkpoint.</summary>
        public bool Open(string name)
        {
            return OpenPath(ParexRunLibrary.GetRunPath(sourceFolder, name), name);
        }

        /// <summary>Opens a run from an explicit file path.</summary>
        public bool OpenPath(string fullPath, string displayName = null)
        {
            Close();

            try
            {
                reader = ParexCheckpointReader.Open(fullPath);
            }
            catch (Exception e)
            {
                Debug.LogError($"Parex: failed to open '{fullPath}' -- {e.Message}", this);

                return false;
            }

            runName = displayName ?? System.IO.Path.GetFileNameWithoutExtension(fullPath);

            if (suspendFlowManagers == true)
            {
                suspender.Suspend();
            }

            if (freezeWhileScrubbing == true && simulation != null)
            {
                simulation.Simulating = false;
            }

            currentIndex = -1;

            if (reader.CheckpointCount > 0)
            {
                ShowCheckpoint(0);
            }

            OnRunOpened?.Invoke();

            return true;
        }

        public void Close()
        {
            if (reader != null)
            {
                reader.Dispose();

                reader = null;
            }

            currentIndex = -1;

            suspender.Resume();
        }

        /// <summary>Empties the displayed fluid, leaving bare terrain. Use it between duels so a new pair
        /// starts from nothing rather than showing whichever run was previewed last.
        ///
        /// Texture A is deliberately skipped: its red channel holds the ground height, so clearing it would
        /// erase the terrain along with the water. This mirrors ParexRunRecorder's ClearFluid reset mode.
        ///
        /// The run stays open -- this clears what is displayed, not what is loaded.</summary>
        public void ClearFluid()
        {
            if (simulation == null)
            {
                Debug.LogError("Parex: no FlowSimulation assigned to the player.", this);

                return;
            }

            ClearTexture(simulation.CurrentFlowDataB);
            ClearTexture(simulation.CurrentFlowDataC);
            ClearTexture(simulation.CurrentFlowDataD);
            ClearTexture(simulation.CurrentFlowDataE);
            ClearTexture(simulation.CurrentFlowDataF);

            // Invalidate the shown index, or re-selecting the checkpoint that was on screen would early-out
            // in ShowCheckpoint and leave the view blank.
            currentIndex = -1;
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

        /// <summary>Restores a checkpoint by index. Re-showing the current checkpoint is a no-op, so this is
        /// safe to call every frame from a slider.</summary>
        public void ShowCheckpoint(int index)
        {
            if (reader == null)
            {
                Debug.LogWarning("Parex: no run is open.", this);

                return;
            }

            if (simulation == null)
            {
                Debug.LogError("Parex: no FlowSimulation assigned to the player.", this);

                return;
            }

            index = Mathf.Clamp(index, 0, reader.CheckpointCount - 1);

            if (index == currentIndex)
            {
                return;
            }

            reader.RestoreInto(simulation, index);

            currentIndex = index;
        }

        /// <summary>Restores the checkpoint nearest a simulated time.</summary>
        public void ShowNearest(float simTime)
        {
            if (reader != null)
            {
                ShowCheckpoint(reader.IndexOfNearest(simTime));
            }
        }

        /// <summary>Restores by normalised position through the run. Wire a UI slider's OnValueChanged
        /// straight to this.</summary>
        public void ShowNormalized(float t01)
        {
            ShowNearest(Mathf.Clamp01(t01) * Duration);
        }

        /// <summary>Steps to the next checkpoint, wrapping at the end.</summary>
        public void ShowNext()
        {
            if (reader != null && reader.CheckpointCount > 0)
            {
                ShowCheckpoint((currentIndex + 1) % reader.CheckpointCount);
            }
        }

        public void ShowPrevious()
        {
            if (reader != null && reader.CheckpointCount > 0)
            {
                ShowCheckpoint((currentIndex - 1 + reader.CheckpointCount) % reader.CheckpointCount);
            }
        }

        /// <summary>Hands the simulation back to FlowManager so it continues from the checkpoint currently
        /// loaded. This is what makes a checkpoint resumable rather than merely viewable.</summary>
        public void Resume()
        {
            suspender.Resume();

            if (simulation != null)
            {
                simulation.Simulating = true;
            }
        }

        private void OnDisable()
        {
            // Never leave the scene's FlowManagers switched off because playback was interrupted.
            Close();
        }
    }
}

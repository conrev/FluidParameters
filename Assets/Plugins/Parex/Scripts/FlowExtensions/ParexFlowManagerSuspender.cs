using System.Collections.Generic;
using UnityEngine;
using FLOW;

namespace Parex
{
    /// <summary>Temporarily disables the scene's FlowManager components, remembering which ones were on so
    /// they can be restored exactly.
    ///
    /// Both recording and playback need this, for related reasons:
    ///
    /// - While recording, FlowManager.FixedUpdate steps every simulation on its own. Combined with manual
    ///   stepping that advances the fluid twice per frame and makes recorded simulation time wrong.
    ///
    /// - While viewing a restored checkpoint, FlowManager applies every continuously-applied FlowModifier
    ///   each fixed update. That happens regardless of FlowSimulation.Simulating, so emitters and drains
    ///   would keep pumping fluid into a state that is supposed to be frozen, and the checkpoint on screen
    ///   would drift away from the checkpoint on disk.</summary>
    public sealed class ParexFlowManagerSuspender
    {
        private readonly List<FlowManager> suspended = new List<FlowManager>();

        public bool IsSuspended { get { return suspended.Count > 0; } }

        public void Suspend()
        {
            if (suspended.Count > 0)
            {
                return;
            }

            var managers = Object.FindObjectsByType<FlowManager>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);

            for (var i = 0; i < managers.Length; i++)
            {
                if (managers[i].enabled == true)
                {
                    managers[i].enabled = false;

                    suspended.Add(managers[i]);
                }
            }
        }

        public void Resume()
        {
            for (var i = 0; i < suspended.Count; i++)
            {
                if (suspended[i] != null)
                {
                    suspended[i].enabled = true;
                }
            }

            suspended.Clear();
        }
    }
}

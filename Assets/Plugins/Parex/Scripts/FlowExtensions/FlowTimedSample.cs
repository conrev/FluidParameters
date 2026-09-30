using UnityEngine;
using System.Collections.Generic;
using CW.Common;

namespace FLOW
{
public class FlowSampleTimed : FlowSample
	{
		[SerializeField] private float sampleInterval = 60f; // e.g. 60s

		private float lastSampleTime = -Mathf.Infinity;

		// Optional: expose for debugging
		public float LastRecordedTime => lastSampleTime;

		// =============================
		// 🔥 THIS is still called EVERY TIME by FlowManager
		// =============================
		// public override void HandleSamples(FlowSimulation simulation, List<Color> samples)
		// {
		// 	// Let base populate all fields (depth, velocity, etc.)
		// 	base.HandleSamples(simulation, samples);

		// 	// ⏱ Time gating happens HERE
		// 	if (Time.time - lastSampleTime >= sampleInterval)
		// 	{
		// 		lastSampleTime = Time.time;

		// 		RecordSample();
		// 	}
		// }

		// =============================
		// YOUR HOOK INTO RESEARCH SYSTEM
		// =============================
		protected virtual void RecordSample()
		{
			// This is where you store into SimulationRun

			/*
			var sample = new ObservationSample
			{
				time = Time.time,
				position = transform.position,

				depth = FluidDepth,
				velocity = FluidVelocity,
				foam = FluidFoam,

				groundHeight = GroundHeight,
				wetHeight = WetHeight
			};

			MySimulationRunRecorder.Instance.AddSample(sample);
			*/
		}
	}

}
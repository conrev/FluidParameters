using UnityEditor;
using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System;

public class BatchSimulationCompute : EditorWindow
{
    private SimulationController simulationControl;
    
    private float qStart = 1f;
    private float qEnd = 25f;
    private float qStep = 0.2f;

    private float currentQ;
    private bool isRunning;
    private IEnumerator routine;

    [MenuItem("Tools/Batch Simulation")]
    public static void ShowWindow()
    {
        GetWindow<BatchSimulationCompute>("Batch Simulation");
    }

    private void OnGUI()
    {
        simulationControl = (SimulationController)EditorGUILayout.ObjectField(
            "Simulation Control",
            simulationControl,
            typeof(SimulationController),
            true);

        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Q Range", EditorStyles.boldLabel);

        qStart = EditorGUILayout.FloatField("Start", qStart);
        qEnd = EditorGUILayout.FloatField("End", qEnd);
        qStep = EditorGUILayout.FloatField("Step", qStep);

        GUI.enabled = !isRunning;

        if (GUILayout.Button("Run Batch"))
        {
           StartBatch();
        }

        GUI.enabled = isRunning;

        if (GUILayout.Button("Stop"))
        {
            StopBatch();
        }

        GUI.enabled = true;
    }
    
    private void StartBatch()
    {
        if (simulationControl == null)
        {
            Debug.LogError("Assign a SimulationControl first!");
            return;
        }

        currentQ = qStart;
        isRunning = true;

        // Subscribe to steady state event
        simulationControl.OnRunFinished.AddListener(HandleRunFinished);

        // Start first run
        RunNextSimulation();
    }

    private void StopBatch()
    {
        if (simulationControl != null)
            simulationControl.OnRunFinished.RemoveListener(HandleRunFinished);

        isRunning = false;
        Debug.Log("Batch stopped.");
    }

    private void RunNextSimulation()
    {
        if (currentQ > qEnd)
        {
            Debug.Log("Batch complete!");
            StopBatch();
            return;
        }

        SimulationParameter param = new SimulationParameter
        {
            q = currentQ
        };

        Debug.Log($"[BatchQRunner] Starting simulation with q = {currentQ}");
        simulationControl.StartSimulationRun(param);
    }

    private void HandleRunFinished()
    {
        // Move to next q value
        currentQ += qStep;

        // Start the next run automatically
        RunNextSimulation();
    }

}
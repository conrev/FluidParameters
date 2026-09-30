using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEditor;
using Parex;

namespace Parex.EditorTools
{
    /// <summary>Inspects recorded runs without entering play mode.
    ///
    /// The headline feature is Scan All: a run that never simulated anything writes a perfectly valid file
    /// and completes just as quickly as a good one, so across a large library the only cheap way to spot
    /// dead runs is to check whether the depth field ever changed. Scanning reads headers and the
    /// checkpoint index only, never the bulk field data, so it stays fast over thousands of runs.</summary>
    public class ParexRunInspectorWindow : EditorWindow
    {
        private string folder = "Checkpoints";

        private string[] runNames = Array.Empty<string>();
        private int      selectedRun;

        private ParexRunAnalysis analysis;
        private string           analysisError;

        private string scanSummary;
        private readonly List<string> deadRuns = new List<string>();

        private string parameterSpaceJson;

        private Vector2 scroll;

        [MenuItem("Tools/Parex/Run Inspector")]
        public static void Open()
        {
            GetWindow<ParexRunInspectorWindow>("Parex Runs").Refresh();
        }

        private void OnEnable()
        {
            Refresh();
        }

        private void Refresh()
        {
            runNames    = ParexRunLibrary.ListRunNames(folder);
            selectedRun = Mathf.Clamp(selectedRun, 0, Mathf.Max(0, runNames.Length - 1));

            analysis      = null;
            analysisError = null;
            scanSummary   = null;

            parameterSpaceJson = null;

            deadRuns.Clear();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space();

            using (new EditorGUILayout.HorizontalScope())
            {
                var newFolder = EditorGUILayout.TextField("Folder (StreamingAssets)", folder);

                if (newFolder != folder)
                {
                    folder = newFolder;

                    Refresh();
                }

                if (GUILayout.Button("Refresh", GUILayout.Width(70)) == true)
                {
                    Refresh();
                }
            }

            if (runNames.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    $"No .parex runs found in StreamingAssets/{folder}.", MessageType.Info);

                return;
            }

            EditorGUILayout.LabelField($"{runNames.Length} run(s) found", EditorStyles.miniLabel);

            EditorGUILayout.Space();

            using (new EditorGUILayout.HorizontalScope())
            {
                selectedRun = EditorGUILayout.Popup("Run", selectedRun, runNames);

                if (GUILayout.Button("Inspect", GUILayout.Width(70)) == true)
                {
                    Inspect(runNames[selectedRun]);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Open File...") == true)
                {
                    var path = EditorUtility.OpenFilePanel(
                        "Open Parex run", ParexRunLibrary.GetDirectory(folder), "parex");

                    if (string.IsNullOrEmpty(path) == false)
                    {
                        InspectPath(path);
                    }
                }

                if (GUILayout.Button("Scan All") == true)
                {
                    ScanAll();
                }

                if (GUILayout.Button("Parameter Space") == true)
                {
                    BuildParameterSpace();
                }
            }

            EditorGUILayout.Space();

            scroll = EditorGUILayout.BeginScrollView(scroll);

            if (string.IsNullOrEmpty(parameterSpaceJson) == false)
            {
                EditorGUILayout.LabelField("Parameter space (JSON)", EditorStyles.boldLabel);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Copy", GUILayout.Width(70)) == true)
                    {
                        EditorGUIUtility.systemCopyBuffer = parameterSpaceJson;
                    }

                    if (GUILayout.Button("Save...", GUILayout.Width(70)) == true)
                    {
                        var path = EditorUtility.SaveFilePanel(
                            "Save parameter space", ParexRunLibrary.GetDirectory(folder), "parameter_space", "json");

                        if (string.IsNullOrEmpty(path) == false)
                        {
                            File.WriteAllText(path, parameterSpaceJson);
                        }
                    }
                }

                EditorGUILayout.SelectableLabel(
                    parameterSpaceJson, EditorStyles.textArea, GUILayout.Height(160));

                EditorGUILayout.Space();
            }

            if (string.IsNullOrEmpty(analysisError) == false)
            {
                EditorGUILayout.HelpBox(analysisError, MessageType.Error);
            }

            if (string.IsNullOrEmpty(scanSummary) == false)
            {
                EditorGUILayout.HelpBox(scanSummary, deadRuns.Count > 0 ? MessageType.Warning : MessageType.Info);

                if (deadRuns.Count > 0)
                {
                    EditorGUILayout.LabelField("Runs where nothing simulated:", EditorStyles.boldLabel);

                    for (var i = 0; i < deadRuns.Count; i++)
                    {
                        EditorGUILayout.LabelField("    " + deadRuns[i]);
                    }
                }

                EditorGUILayout.Space();
            }

            if (analysis != null)
            {
                if (analysis.FluidChanged == false)
                {
                    EditorGUILayout.HelpBox(
                        "Depth is byte-identical at every checkpoint. Nothing simulated in this run.",
                        MessageType.Warning);
                }

                EditorGUILayout.SelectableLabel(
                    analysis.ToReport(),
                    EditorStyles.textArea,
                    GUILayout.ExpandHeight(true));
            }

            EditorGUILayout.EndScrollView();
        }

        private void BuildParameterSpace()
        {
            analysis      = null;
            analysisError = null;
            scanSummary   = null;

            deadRuns.Clear();

            try
            {
                var space = ParexParameterSpace.Scan(folder);

                parameterSpaceJson = space.ToJson();

                Debug.Log(
                    $"Parex: parameter space from {space.RunCount} run(s), " +
                    $"{space.Names.Count} parameter(s), grid of {space.CombinationCount():N0} combination(s).\n" +
                    parameterSpaceJson);
            }
            catch (Exception e)
            {
                analysisError = $"Failed to build parameter space:\n{e.Message}";
            }
        }

        private void Inspect(string runName)
        {
            InspectPath(ParexRunLibrary.GetRunPath(folder, runName));
        }

        private void InspectPath(string path)
        {
            analysis      = null;
            analysisError = null;
            scanSummary   = null;

            deadRuns.Clear();

            try
            {
                analysis = ParexRunAnalysis.Analyze(path);
            }
            catch (Exception e)
            {
                analysisError = $"Failed to inspect '{Path.GetFileName(path)}':\n{e.Message}";
            }
        }

        private void ScanAll()
        {
            analysis      = null;
            analysisError = null;

            deadRuns.Clear();

            var names     = ParexRunLibrary.ListRunNames(folder);
            var failed    = 0;
            var totalSize = 0L;
            var totalCheckpoints = 0;

            try
            {
                for (var i = 0; i < names.Length; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(
                            "Scanning Parex runs", names[i], (float)i / Mathf.Max(1, names.Length)) == true)
                    {
                        break;
                    }

                    try
                    {
                        var result = ParexRunAnalysis.Analyze(ParexRunLibrary.GetRunPath(folder, names[i]));

                        totalSize        += result.FileSizeBytes;
                        totalCheckpoints += result.CheckpointCount;

                        if (result.FluidChanged == false)
                        {
                            deadRuns.Add(names[i]);
                        }
                    }
                    catch (Exception e)
                    {
                        failed++;

                        Debug.LogWarning($"Parex: could not scan '{names[i]}' -- {e.Message}");
                    }
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            var summary = new StringBuilder();

            summary.AppendLine($"Scanned {names.Length} run(s).");
            summary.AppendLine($"Total checkpoints: {totalCheckpoints:N0}");
            summary.AppendLine($"Total size: {totalSize / (1024.0 * 1024.0):0.00} MB");

            if (names.Length > 0)
            {
                summary.AppendLine($"Average per run: {totalSize / (double)names.Length / 1024.0:0.0} KB");
            }

            summary.AppendLine($"Runs where nothing simulated: {deadRuns.Count}");

            if (failed > 0)
            {
                summary.AppendLine($"Unreadable: {failed} (see console)");
            }

            scanSummary = summary.ToString();
        }
    }
}

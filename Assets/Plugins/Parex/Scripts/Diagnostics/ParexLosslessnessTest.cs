using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using FLOW;

namespace Parex
{
    /// <summary>End-to-end verification that a checkpoint survives the full pipeline unchanged.
    ///
    /// Comparing ParexSnapshotBridge against FlowSnapshotData directly would prove very little -- the bridge
    /// calls those same conversion methods, so agreement is close to definitional. What actually needs
    /// proving is that state survives the whole round trip on real GPU data:
    ///
    ///   capture -> encode -> Deflate -> disk -> read -> decode -> upload -> re-capture
    ///
    /// So the test captures a baseline, writes it, deliberately perturbs the simulation, restores the
    /// checkpoint, re-captures, and requires the bytes to match the baseline exactly.
    ///
    /// The perturbation step matters: without confirming the simulation actually moved in between, a
    /// restore that silently did nothing would still "pass". If the state does not change, the test reports
    /// INCONCLUSIVE rather than success.
    ///
    /// Requires play mode -- FlowSimulation allocates its textures in Start, so outside play mode there is
    /// nothing to capture.</summary>
    public class ParexLosslessnessTest : MonoBehaviour
    {
        [SerializeField]
        private FlowSimulation simulation;

        [Tooltip("Steps used to perturb the simulation between saving and restoring.")]
        [SerializeField]
        private int perturbationSteps = 250;

        [SerializeField]
        private float stepDelta = 0.02f;

        [Tooltip("Also capture the six particle textures.")]
        [SerializeField]
        private bool includeParticles;

        [Tooltip("Result file, written next to the project's Assets folder.")]
        [SerializeField]
        private string resultFileName = "ParexLosslessnessResult.txt";

        private readonly ParexFlowManagerSuspender suspender = new ParexFlowManagerSuspender();

        [ContextMenu("Run Losslessness Test")]
        public void RunTest()
        {
            if (Application.isPlaying == false)
            {
                Debug.LogError(
                    "Parex: this test needs play mode -- FlowSimulation allocates its textures in Start.", this);

                return;
            }

            StartCoroutine(RunTestRoutine());
        }

        public IEnumerator RunTestRoutine()
        {
            var log      = new StringBuilder();
            var failures = 0;

            log.AppendLine("Parex losslessness test");
            log.AppendLine("=======================");
            log.AppendLine($"time    : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            log.AppendLine($"unity   : {Application.unityVersion}");
            log.AppendLine($"gpu     : {SystemInfo.graphicsDeviceName}");
            log.AppendLine($"api     : {SystemInfo.graphicsDeviceType}");
            log.AppendLine();

            if (simulation == null)
            {
                Finish(log, "FAILED: no FlowSimulation assigned.", 1);

                yield break;
            }

            if (simulation.CurrentFlowDataC == null)
            {
                Finish(log, "FAILED: simulation textures are null. Is the simulation active and started?", 1);

                yield break;
            }

            var mask = includeParticles == true
                ? ParexCheckpointFormat.AllTextureMask
                : ParexCheckpointFormat.FluidTextureMask;

            log.AppendLine($"grid    : {simulation.ColumnCount.x} x {simulation.ColumnCount.z}");
            log.AppendLine($"mask    : 0x{mask:X3}");
            log.AppendLine();

            var restoreSimulating = simulation.Simulating;

            suspender.Suspend();

            simulation.Simulating = true;

            var scratch = new FlowSnapshotData();
            var path    = Path.Combine(Application.streamingAssetsPath, "Checkpoints", "__losslessness_test.parex");

            try
            {
                // ---- 1. Baseline capture -------------------------------------------------
                var baseline = CaptureAll(scratch, mask, out var formats, out var sizes);

                log.AppendLine("BASELINE CAPTURE");

                foreach (var pair in baseline)
                {
                    log.AppendLine($"  {pair.Key,-10} {formats[pair.Key],-12} {sizes[pair.Key].x}x{sizes[pair.Key].y}  {pair.Value.Length:N0} bytes");
                }

                log.AppendLine();

                if (baseline.Count == 0)
                {
                    Finish(log, "FAILED: nothing was captured.", 1);

                    yield break;
                }

                // ---- 2. Write a container ------------------------------------------------
                var header = new ParexRunHeader
                {
                    RunName                = "__losslessness_test",
                    GridWidth              = simulation.ColumnCount.x,
                    GridHeight             = simulation.ColumnCount.z,
                    ColumnSeparation       = simulation.ColumnSeparation,
                    FixedStepDelta         = stepDelta,
                    TotalSimulatedDuration = 0f,
                    TextureMask            = mask
                };

                using (var writer = new ParexCheckpointWriter(path, header))
                {
                    var entries = new List<ParexCheckpointEntry>();

                    foreach (var pair in baseline)
                    {
                        entries.Add(new ParexCheckpointEntry(
                            pair.Key, writer.AddBlob(pair.Value, formats[pair.Key], sizes[pair.Key])));
                    }

                    writer.AddCheckpoint(0f, 0L, entries);
                }

                log.AppendLine($"WROTE   : {new FileInfo(path).Length:N0} bytes");
                log.AppendLine();

                // ---- 3. Perturb ----------------------------------------------------------
                for (var i = 0; i < perturbationSteps; i++)
                {
                    simulation.UpdateFluidForces();
                    simulation.UpdateFluidTransport(stepDelta);

                    foreach (var modifier in FlowModifier.Instances)
                    {
                        if (modifier.Apply == FlowModifier.ApplyType.Continuously)
                        {
                            modifier.ApplyNow(stepDelta);
                        }
                    }

                    simulation.UpdateParticles(stepDelta);
                    simulation.UpdateFluidWetness(stepDelta);
                }

                yield return null;

                var perturbed  = CaptureAll(scratch, mask, out _, out _);
                var movedCount = 0;

                log.AppendLine($"PERTURBED by {perturbationSteps} steps");

                foreach (var pair in perturbed)
                {
                    if (baseline.TryGetValue(pair.Key, out var before) == true)
                    {
                        var changed = BytesEqual(before, pair.Value) == false;

                        if (changed == true)
                        {
                            movedCount++;
                        }

                        log.AppendLine($"  {pair.Key,-10} {(changed ? "changed" : "unchanged")}");
                    }
                }

                log.AppendLine();

                // ---- 4. Restore ----------------------------------------------------------
                using (var reader = ParexCheckpointReader.Open(path))
                {
                    reader.RestoreInto(simulation, 0);
                }

                yield return null;

                // ---- 5. Re-capture and compare ------------------------------------------
                var restored = CaptureAll(scratch, mask, out _, out _);

                log.AppendLine("ROUND-TRIP COMPARISON (restored vs baseline)");

                foreach (var pair in baseline)
                {
                    if (restored.TryGetValue(pair.Key, out var after) == false)
                    {
                        log.AppendLine($"  {pair.Key,-10} FAIL  missing after restore");

                        failures++;

                        continue;
                    }

                    if (pair.Value.Length != after.Length)
                    {
                        log.AppendLine($"  {pair.Key,-10} FAIL  length {pair.Value.Length:N0} -> {after.Length:N0}");

                        failures++;

                        continue;
                    }

                    var diff = FirstDifference(pair.Value, after);

                    if (diff < 0)
                    {
                        log.AppendLine($"  {pair.Key,-10} PASS  {after.Length:N0} bytes identical");
                    }
                    else
                    {
                        var differing = CountDifferences(pair.Value, after);

                        log.AppendLine(
                            $"  {pair.Key,-10} FAIL  first difference at byte {diff:N0}, {differing:N0} bytes differ");

                        failures++;
                    }
                }

                log.AppendLine();

                if (movedCount == 0)
                {
                    Finish(log,
                        "INCONCLUSIVE: the simulation did not change during perturbation, so a no-op restore " +
                        "would also have passed. Ensure water is flowing (active inflow modifiers) and retry.",
                        failures);
                }
                else if (failures == 0)
                {
                    Finish(log,
                        $"PASSED: every captured texture round-tripped byte-identically through " +
                        $"encode/Deflate/disk/decode/upload, after {movedCount} channel(s) had genuinely changed.",
                        0);
                }
                else
                {
                    Finish(log, $"FAILED: {failures} texture(s) did not round-trip exactly.", failures);
                }
            }
            finally
            {
                ParexSnapshotBridge.ReleaseAll(scratch);

                simulation.Simulating = restoreSimulating;

                suspender.Resume();

                if (File.Exists(path) == true)
                {
                    File.Delete(path);
                }
            }
        }

        private Dictionary<ParexTexture, byte[]> CaptureAll(
            FlowSnapshotData scratch,
            int mask,
            out Dictionary<ParexTexture, RenderTextureFormat> formats,
            out Dictionary<ParexTexture, Vector2Int> sizes)
        {
            var result = new Dictionary<ParexTexture, byte[]>();

            formats = new Dictionary<ParexTexture, RenderTextureFormat>();
            sizes   = new Dictionary<ParexTexture, Vector2Int>();

            ParexSnapshotBridge.CaptureRaw(scratch, simulation);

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

                // Clone: the bridge hands back the array the TextureData holds, which the next capture
                // replaces. A baseline that aliases live scratch would compare against itself.
                var copy = new byte[payload.Length];

                Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

                result[texture]  = copy;
                formats[texture] = format;
                sizes[texture]   = size;
            }

            ParexSnapshotBridge.ReleaseReadable(scratch);

            return result;
        }

        private void Finish(StringBuilder log, string verdict, int failures)
        {
            log.AppendLine("VERDICT");
            log.AppendLine("  " + verdict);

            var text = log.ToString();
            var path = Path.Combine(Application.dataPath, "..", resultFileName);

            try
            {
                File.WriteAllText(Path.GetFullPath(path), text);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not write result file -- {e.Message}", this);
            }

            if (failures == 0)
            {
                Debug.Log("Parex losslessness test\n" + text, this);
            }
            else
            {
                Debug.LogError("Parex losslessness test\n" + text, this);
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            return FirstDifference(a, b) < 0 && a.Length == b.Length;
        }

        private static int FirstDifference(byte[] a, byte[] b)
        {
            var length = Mathf.Min(a.Length, b.Length);

            for (var i = 0; i < length; i++)
            {
                if (a[i] != b[i])
                {
                    return i;
                }
            }

            return a.Length == b.Length ? -1 : length;
        }

        private static int CountDifferences(byte[] a, byte[] b)
        {
            var length = Mathf.Min(a.Length, b.Length);
            var count  = 0;

            for (var i = 0; i < length; i++)
            {
                if (a[i] != b[i])
                {
                    count++;
                }
            }

            return count + Mathf.Abs(a.Length - b.Length);
        }
    }
}

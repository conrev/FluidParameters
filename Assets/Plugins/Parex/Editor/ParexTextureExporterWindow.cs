using System;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEditor;
using FLOW;
using Parex;

namespace Parex.EditorTools
{
    /// <summary>Renders the stored texture fields of a recorded run to PNG images, without a live simulation.
    ///
    /// Reads a checkpoint's blobs straight off disk and colour-maps them, so a run can be turned into a
    /// human-viewable picture (terrain, water depth, velocity, or a terrain+water composite) for slides or
    /// quick inspection. Decoding is lossless and CPU-only — no GPU or FlowSimulation is touched.</summary>
    public class ParexTextureExporterWindow : EditorWindow
    {
        private enum Field { Ground, Depth, Velocity, VelocityDirection, VelocityArrows, Composite, CompositeVelocity, CompositeArrows }

        private string folder = "Checkpoints";

        private string[] runNames = Array.Empty<string>();
        private int      selectedRun;

        private int             checkpointCount;
        private float[]         checkpointTimes = Array.Empty<float>();
        private ParexRunHeader  header;
        private int             checkpoint;

        private int   scale = 4;
        private int   arrowSpacing = 6;
        private float maxSpeedOverride = 0f;   // 0 = auto (per-frame / per-run peak); >0 pins a fixed m/s scale
        private bool  arrowsOverTerrain = true; // plain quiver background: dimmed terrain (true) or flat dark (false)
        private Field previewField = Field.Composite;

        private bool exportGround = true, exportDepth = true, exportVelocity = true,
                     exportVelocityDirection = true, exportVelocityArrows = true,
                     exportComposite = true, exportCompositeVelocity = true, exportCompositeArrows = true;

        private Texture2D preview;
        private bool      previewDirty;
        private string    status;

        [MenuItem("Tools/Parex/Export PNG")]
        public static void Open()
        {
            GetWindow<ParexTextureExporterWindow>("Parex Export PNG").Refresh();
        }

        private void OnEnable()  { Refresh(); }
        private void OnDisable() { ReleasePreview(); }

        private void Refresh()
        {
            runNames    = ParexRunLibrary.ListRunNames(folder);
            selectedRun = Mathf.Clamp(selectedRun, 0, Mathf.Max(0, runNames.Length - 1));

            SelectRun();
        }

        private void SelectRun()
        {
            checkpointCount = 0;
            checkpointTimes = Array.Empty<float>();
            header          = null;
            status          = null;

            if (runNames.Length > 0)
            {
                try
                {
                    using (var reader = ParexCheckpointReader.Open(ParexRunLibrary.GetRunPath(folder, runNames[selectedRun])))
                    {
                        checkpointCount = reader.CheckpointCount;
                        checkpointTimes = new float[checkpointCount];

                        for (var i = 0; i < checkpointCount; i++)
                        {
                            checkpointTimes[i] = reader.Checkpoints[i].SimTime;
                        }

                        header = reader.Header;
                    }
                }
                catch (Exception e)
                {
                    status = e.Message;
                }
            }

            checkpoint   = Mathf.Clamp(checkpoint, 0, Mathf.Max(0, checkpointCount - 1));
            previewDirty = true;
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

                if (GUILayout.Button("Refresh", GUILayout.Width(70)))
                {
                    Refresh();
                }
            }

            if (runNames.Length == 0)
            {
                EditorGUILayout.HelpBox($"No .parex runs found in StreamingAssets/{folder}.", MessageType.Info);

                return;
            }

            EditorGUI.BeginChangeCheck();
            selectedRun = EditorGUILayout.Popup("Run", selectedRun, runNames);
            if (EditorGUI.EndChangeCheck())
            {
                SelectRun();
            }

            if (header != null && header.ParameterNames != null)
            {
                var count = Mathf.Min(header.ParameterNames.Length,
                                      header.ParameterValues != null ? header.ParameterValues.Length : 0);
                var line  = "";

                for (var i = 0; i < count; i++)
                {
                    line += $"{header.ParameterNames[i]}={header.ParameterValues[i]}  ";
                }

                EditorGUILayout.LabelField($"{header.GridWidth}x{header.GridHeight}   {line}", EditorStyles.miniLabel);
            }

            if (checkpointCount > 0)
            {
                EditorGUI.BeginChangeCheck();

                checkpoint = EditorGUILayout.IntSlider(
                    $"Checkpoint (t={checkpointTimes[Mathf.Clamp(checkpoint, 0, checkpointCount - 1)]:0.#}s)",
                    checkpoint, 0, checkpointCount - 1);

                if (EditorGUI.EndChangeCheck())
                {
                    previewDirty = true;
                }
            }

            EditorGUI.BeginChangeCheck();
            scale        = Mathf.Clamp(EditorGUILayout.IntField("Scale (x)", scale), 1, 16);
            previewField = (Field)EditorGUILayout.EnumPopup("Preview", previewField);

            var arrowsShown = previewField == Field.VelocityArrows || previewField == Field.CompositeArrows
                              || exportVelocityArrows || exportCompositeArrows;

            if (arrowsShown)
            {
                arrowSpacing = Mathf.Clamp(
                    EditorGUILayout.IntField("Arrow spacing (cells)", arrowSpacing), 2, 32);

                maxSpeedOverride = Mathf.Max(0f,
                    EditorGUILayout.FloatField("Max speed (m/s, 0 = auto)", maxSpeedOverride));

                // Off => plain arrows on a flat dark background, matching the other standalone field views.
                // (Only the plain "Velocity arrows" field honours this; the composite always shows terrain + water.)
                arrowsOverTerrain = EditorGUILayout.Toggle("Arrows over terrain", arrowsOverTerrain);
            }

            if (EditorGUI.EndChangeCheck())
            {
                previewDirty = true;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Fields to export", EditorStyles.boldLabel);
            exportGround    = EditorGUILayout.ToggleLeft("Ground height (terrain)", exportGround);
            exportDepth     = EditorGUILayout.ToggleLeft("Fluid depth", exportDepth);
            exportVelocity  = EditorGUILayout.ToggleLeft("Velocity magnitude", exportVelocity);
            exportVelocityDirection = EditorGUILayout.ToggleLeft("Velocity direction (hue = flow direction)", exportVelocityDirection);
            exportVelocityArrows    = EditorGUILayout.ToggleLeft("Velocity arrows (quiver)", exportVelocityArrows);
            exportComposite = EditorGUILayout.ToggleLeft("Composite (terrain + water)", exportComposite);
            exportCompositeVelocity = EditorGUILayout.ToggleLeft("Composite (terrain + velocity)", exportCompositeVelocity);
            exportCompositeArrows   = EditorGUILayout.ToggleLeft("Composite (terrain + water + arrows)", exportCompositeArrows);

            EditorGUILayout.Space();

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Export selected (this frame)"))
                {
                    ExportSelected();
                }

                if (GUILayout.Button("Export all frames (this run)", GUILayout.Width(210)))
                {
                    ExportTrack();
                }
            }

            if (GUILayout.Button("Export all runs (settled composite)"))
            {
                ExportAllComposites();
            }

            if (string.IsNullOrEmpty(status) == false)
            {
                EditorGUILayout.HelpBox(status, MessageType.Info);
            }

            if (previewDirty)
            {
                RebuildPreview();

                previewDirty = false;
            }

            if (preview != null)
            {
                var rect = GUILayoutUtility.GetRect(64, 480, GUILayout.ExpandWidth(true));

                EditorGUI.DrawRect(rect, new Color(0f, 0f, 0f, 0.15f));
                GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit);
            }
        }

        // ---------------------------------------------------------------- preview & export

        private void RebuildPreview()
        {
            ReleasePreview();

            if (checkpointCount == 0)
            {
                return;
            }

            try
            {
                var cols = Build(ParexRunLibrary.GetRunPath(folder, runNames[selectedRun]), checkpoint, previewField, scale, arrowSpacing,
                                 out var ow, out var oh, maxSpeedOverride > 0f ? maxSpeedOverride : -1f, arrowsOverTerrain);

                if (cols != null)
                {
                    // The one and only GPU texture the window ever creates -- for on-screen display. Export never
                    // makes textures (see WritePng), so a long batch cannot exhaust VRAM.
                    preview = new Texture2D(ow, oh, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                    preview.SetPixels32(cols);
                    preview.Apply();
                }
            }
            catch (Exception e)
            {
                status = e.Message;
            }
        }

        private void ReleasePreview()
        {
            if (preview != null)
            {
                DestroyImmediate(preview);

                preview = null;
            }
        }

        private void ExportSelected()
        {
            var target = EditorUtility.SaveFolderPanel("Export Parex PNGs", Application.dataPath, "");

            if (string.IsNullOrEmpty(target))
            {
                return;
            }

            var path    = ParexRunLibrary.GetRunPath(folder, runNames[selectedRun]);
            var written = 0;

            // The arrow colour scale: a pinned override if set, else this frame's own peak speed.
            var arrowsWanted = exportVelocityArrows || exportCompositeArrows;
            var arrowScale   = arrowsWanted ? ArrowScale(path, checkpoint) : 0f;

            if (exportGround)            written += Save(target, path, checkpoint, Field.Ground);
            if (exportDepth)             written += Save(target, path, checkpoint, Field.Depth);
            if (exportVelocity)          written += Save(target, path, checkpoint, Field.Velocity);
            if (exportVelocityDirection) written += Save(target, path, checkpoint, Field.VelocityDirection);
            if (exportVelocityArrows)    written += Save(target, path, checkpoint, Field.VelocityArrows, 0, arrowScale);
            if (exportComposite)         written += Save(target, path, checkpoint, Field.Composite);
            if (exportCompositeVelocity) written += Save(target, path, checkpoint, Field.CompositeVelocity);
            if (exportCompositeArrows)   written += Save(target, path, checkpoint, Field.CompositeArrows, 0, arrowScale);

            if (exportVelocityDirection) SaveDirectionWheel(target);   // the legend for reading the hue map

            var extra = "";
            if (arrowsWanted && arrowScale > 0f)
            {
                SaveVelocityLegend(target, arrowScale);   // the colour bar for reading arrow speeds
                var pinned = maxSpeedOverride > 0f ? " (pinned)" : "";
                extra = $"  ·  arrow speed 0–{arrowScale:0.00} m/s{pinned} (velocity_legend.png)";
            }

            if (exportGround && TryGroundRange(path, checkpoint, out var glo, out var ghi)) SaveHeightLegend(target, glo, ghi);
            if (exportDepth  && TryCheckpointMaxDepth(path, checkpoint, out var dmax))       SaveDepthLegend(target, dmax);

            status = $"Wrote {written} PNG(s) to {target}{extra}";

            EditorUtility.RevealInFinder(target);
        }

        // Every checkpoint of the selected run, for each ticked field -- a frame sequence per field, ready to
        // assemble into a video.
        private void ExportTrack()
        {
            if (checkpointCount == 0)
            {
                status = "This run has no checkpoints.";

                return;
            }

            var target = EditorUtility.SaveFolderPanel("Export all frames of this run", Application.dataPath, "");

            if (string.IsNullOrEmpty(target))
            {
                return;
            }

            var runName = runNames[selectedRun];
            var path    = ParexRunLibrary.GetRunPath(folder, runName);

            // Frames go in their own folder so several fields' sequences stay together and separate from other runs.
            var runFolder = Path.Combine(target, runName);
            Directory.CreateDirectory(runFolder);

            var pad     = (checkpointCount - 1).ToString().Length;
            var written = 0;

            // One colour scale for the whole run so a single legend reads across every frame: a pinned override
            // if set, else the run's own peak speed.
            var arrowsWanted = exportVelocityArrows || exportCompositeArrows;
            var trackMax = arrowsWanted
                ? (maxSpeedOverride > 0f ? maxSpeedOverride : TrackMaxSpeed(path))
                : 0f;

            try
            {
                for (var cp = 0; cp < checkpointCount; cp++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(
                            "Exporting track", $"{runName} — frame {cp + 1}/{checkpointCount}",
                            (float)cp / checkpointCount))
                    {
                        break;
                    }

                    if (exportGround)            written += Save(runFolder, path, cp, Field.Ground, pad);
                    if (exportDepth)             written += Save(runFolder, path, cp, Field.Depth, pad);
                    if (exportVelocity)          written += Save(runFolder, path, cp, Field.Velocity, pad);
                    if (exportVelocityDirection) written += Save(runFolder, path, cp, Field.VelocityDirection, pad);
                    if (exportVelocityArrows)    written += Save(runFolder, path, cp, Field.VelocityArrows, pad, trackMax);
                    if (exportComposite)         written += Save(runFolder, path, cp, Field.Composite, pad);
                    if (exportCompositeVelocity) written += Save(runFolder, path, cp, Field.CompositeVelocity, pad);
                    if (exportCompositeArrows)   written += Save(runFolder, path, cp, Field.CompositeArrows, pad, trackMax);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            if (exportVelocityDirection) SaveDirectionWheel(runFolder);   // one legend for the whole sequence

            var extra = "";
            if (arrowsWanted && trackMax > 0f)
            {
                SaveVelocityLegend(runFolder, trackMax);
                var pinned = maxSpeedOverride > 0f ? "pinned" : "run peak";
                extra = $"  ·  arrow speed 0–{trackMax:0.00} m/s ({pinned}, fixed across frames) (velocity_legend.png)";
            }

            // Ground is static, so any frame gives its range; depth is fixed to the whole run's peak, like the arrows.
            if (exportGround && TryGroundRange(path, 0, out var glo, out var ghi)) SaveHeightLegend(runFolder, glo, ghi);
            if (exportDepth)
            {
                var dmax = TrackMaxDepth(path);
                if (dmax > 0f) SaveDepthLegend(runFolder, dmax);
            }

            status = $"Wrote {written} PNG(s) across {checkpointCount} frame(s) to {runFolder}{extra}";

            EditorUtility.RevealInFinder(runFolder);
        }

        private void ExportAllComposites()
        {
            var target = EditorUtility.SaveFolderPanel("Export composites for every run", Application.dataPath, "");

            if (string.IsNullOrEmpty(target))
            {
                return;
            }

            var written = 0;

            try
            {
                for (var i = 0; i < runNames.Length; i++)
                {
                    if (EditorUtility.DisplayCancelableProgressBar(
                            "Exporting composites", runNames[i], (float)i / runNames.Length))
                    {
                        break;
                    }

                    var path = ParexRunLibrary.GetRunPath(folder, runNames[i]);

                    // Last checkpoint of each run — the settled state.
                    using (var reader = ParexCheckpointReader.Open(path))
                    {
                        if (reader.CheckpointCount == 0)
                        {
                            continue;
                        }
                    }

                    written += Save(target, path, -1, Field.Composite);
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            status = $"Wrote {written} composite PNG(s) to {target}";

            EditorUtility.RevealInFinder(target);
        }

        private int Save(string targetFolder, string runPath, int checkpointIndex, Field field, int pad = 0,
            float velocityMax = -1f)
        {
            try
            {
                if (checkpointIndex < 0)
                {
                    using (var reader = ParexCheckpointReader.Open(runPath))
                    {
                        checkpointIndex = reader.CheckpointCount - 1;
                    }
                }

                var cols = Build(runPath, checkpointIndex, field, scale, arrowSpacing, out var ow, out var oh, velocityMax, arrowsOverTerrain);

                if (cols == null)
                {
                    return 0;
                }

                // Zero-pad the frame number when exporting a track, so the sequence sorts correctly in video
                // tools (cp00, cp01, … cp10 rather than cp0, cp1, cp10, cp2).
                var frame = pad > 0 ? checkpointIndex.ToString("D" + pad) : checkpointIndex.ToString();
                var name  = $"{Path.GetFileNameWithoutExtension(runPath)}_{field}_cp{frame}.png";

                WritePng(Path.Combine(targetFolder, name), cols, ow, oh);

                return 1;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: failed to export {field} for '{runPath}' -- {e.Message}");

                return 0;
            }
        }

        // ---------------------------------------------------------------- decoding & colour

        // Returns the finished image as a CPU pixel buffer (bottom-row-first, like Texture2D data), never a
        // Texture2D -- so exporting thousands of frames allocates zero GPU memory. Callers encode it with
        // WritePng, or wrap it in the single preview texture.
        private static Color32[] Build(string runPath, int checkpointIndex, Field field, int scale, int arrowSpacing,
            out int ow, out int oh, float velocityMax = -1f, bool arrowsOverTerrain = true)
        {
            ow = oh = 0;

            using (var reader = ParexCheckpointReader.Open(runPath))
            {
                if (checkpointIndex < 0 || checkpointIndex >= reader.CheckpointCount)
                {
                    return null;
                }

                var record = reader.Checkpoints[checkpointIndex];

                switch (field)
                {
                    case Field.Ground:
                    {
                        var g = Decode(reader, record, ParexTexture.FlowA, 0, out var w, out var h);
                        if (g == null) return null;

                        ow = w * scale; oh = h * scale;
                        MinMax(g, out var lo, out var hi);
                        return Render(w, h, scale, i => Terrain(g[i], lo, hi));
                    }

                    case Field.Depth:
                    {
                        var d = Decode(reader, record, ParexTexture.FlowC, 0, out var w, out var h);
                        if (d == null) return null;

                        ow = w * scale; oh = h * scale;
                        var max = Max(d);
                        return Render(w, h, scale, i => DepthBlue(d[i], max));
                    }

                    case Field.Velocity:
                    {
                        var speed = DecodeSpeed(reader, record, out var w, out var h);
                        if (speed == null) return null;

                        ow = w * scale; oh = h * scale;
                        var max = Max(speed);
                        return Render(w, h, scale, i => Speed(speed[i], max));
                    }

                    case Field.VelocityDirection:
                    {
                        if (DecodeVelocity(reader, record, out var vx, out var vz, out var w, out var h) == false)
                        {
                            return null;
                        }

                        ow = w * scale; oh = h * scale;
                        var max = MaxSpeed(vx, vz);
                        return Render(w, h, scale, i => Flow(vx[i], vz[i], max));
                    }

                    case Field.VelocityArrows:
                    {
                        var g = Decode(reader, record, ParexTexture.FlowA, 0, out var w, out var h);
                        if (g == null || DecodeVelocity(reader, record, out var vx, out var vz, out _, out _) == false)
                        {
                            return null;
                        }

                        ow = w * scale; oh = h * scale;
                        return Quiver(g, vx, vz, w, h, scale, arrowSpacing, velocityMax, arrowsOverTerrain);
                    }

                    case Field.Composite:
                    {
                        var g = Decode(reader, record, ParexTexture.FlowA, 0, out var w, out var h);
                        var d = Decode(reader, record, ParexTexture.FlowC, 0, out _, out _);
                        if (g == null || d == null) return null;

                        ow = w * scale; oh = h * scale;
                        MinMax(g, out var lo, out var hi);
                        var dmax = Max(d);
                        return Render(w, h, scale, i => Composite(g[i], d[i], lo, hi, dmax));
                    }

                    case Field.CompositeVelocity:
                    {
                        var g     = Decode(reader, record, ParexTexture.FlowA, 0, out var w, out var h);
                        var speed = DecodeSpeed(reader, record, out _, out _);
                        if (g == null || speed == null) return null;

                        ow = w * scale; oh = h * scale;
                        MinMax(g, out var lo, out var hi);
                        var smax = Max(speed);
                        return Render(w, h, scale, i => CompositeVelocity(g[i], speed[i], lo, hi, smax));
                    }

                    case Field.CompositeArrows:
                    {
                        var g = Decode(reader, record, ParexTexture.FlowA, 0, out var w, out var h);
                        var d = Decode(reader, record, ParexTexture.FlowC, 0, out _, out _);
                        if (g == null || d == null || DecodeVelocity(reader, record, out var vx, out var vz, out _, out _) == false)
                        {
                            return null;
                        }

                        ow = w * scale; oh = h * scale;
                        return CompositeArrows(g, d, vx, vz, w, h, scale, arrowSpacing, velocityMax);
                    }
                }
            }

            return null;
        }

        // Encode a bottom-row-first pixel buffer straight to PNG -- no Texture2D, no GPU allocation. This is the
        // fix for the D3D12 device-removed crash: a synchronous export loop that created a Texture2D per frame
        // piled up VRAM (freed only at end-of-frame, which never came) until the graphics device was lost.
        private static void WritePng(string path, Color32[] cols, int w, int h)
        {
            var png = ImageConversion.EncodeArrayToPNG(cols, GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h);
            File.WriteAllBytes(path, png);
        }

        private static float[] Decode(ParexCheckpointReader reader, ParexCheckpointRecord record,
            ParexTexture texture, int channel, out int w, out int h)
        {
            w = h = 0;

            if (record.TryGetBlobId(texture, out var blobId) == false)
            {
                return null;
            }

            var bytes = reader.ReadBlob(blobId, out var format, out var size);

            w = size.x;
            h = size.y;

            var (channels, componentBytes, half) = FormatInfo(format);
            var values = new float[w * h];

            for (var i = 0; i < values.Length; i++)
            {
                var offset = i * channels * componentBytes + channel * componentBytes;

                values[i] = half
                    ? HalfToFloat(BitConverter.ToUInt16(bytes, offset))
                    : BitConverter.ToSingle(bytes, offset);
            }

            return values;
        }

        // FlowB stores outflow to four neighbours; velocity = (outflow.yw - outflow.xz), matching FLOW's sampler.
        private static float[] DecodeSpeed(ParexCheckpointReader reader, ParexCheckpointRecord record, out int w, out int h)
        {
            w = h = 0;

            if (record.TryGetBlobId(ParexTexture.FlowB, out var blobId) == false)
            {
                return null;
            }

            var bytes = reader.ReadBlob(blobId, out var format, out var size);

            w = size.x;
            h = size.y;

            var (channels, componentBytes, half) = FormatInfo(format);

            if (channels < 4)
            {
                return null;
            }

            var speed = new float[w * h];

            for (var i = 0; i < speed.Length; i++)
            {
                var b = i * channels * componentBytes;

                float C(int c)
                {
                    var o = b + c * componentBytes;
                    return half ? HalfToFloat(BitConverter.ToUInt16(bytes, o)) : BitConverter.ToSingle(bytes, o);
                }

                var vx = C(1) - C(0);
                var vz = C(3) - C(2);

                speed[i] = Mathf.Sqrt(vx * vx + vz * vz);
            }

            return speed;
        }

        // Velocity components (vx, vz) per column, for the direction-coloured map. Same source as DecodeSpeed.
        private static bool DecodeVelocity(ParexCheckpointReader reader, ParexCheckpointRecord record,
            out float[] vx, out float[] vz, out int w, out int h)
        {
            vx = null; vz = null; w = h = 0;

            if (record.TryGetBlobId(ParexTexture.FlowB, out var blobId) == false)
            {
                return false;
            }

            var bytes = reader.ReadBlob(blobId, out var format, out var size);

            w = size.x;
            h = size.y;

            var (channels, componentBytes, half) = FormatInfo(format);

            if (channels < 4)
            {
                return false;
            }

            vx = new float[w * h];
            vz = new float[w * h];

            for (var i = 0; i < vx.Length; i++)
            {
                var b = i * channels * componentBytes;

                float C(int c)
                {
                    var o = b + c * componentBytes;
                    return half ? HalfToFloat(BitConverter.ToUInt16(bytes, o)) : BitConverter.ToSingle(bytes, o);
                }

                vx[i] = C(1) - C(0);
                vz[i] = C(3) - C(2);
            }

            return true;
        }

        private static float MaxSpeed(float[] vx, float[] vz)
        {
            var maxSq = 0f;

            for (var i = 0; i < vx.Length; i++)
            {
                var sq = vx[i] * vx[i] + vz[i] * vz[i];
                if (sq > maxSq) maxSq = sq;
            }

            return Mathf.Sqrt(maxSq);
        }

        private static (int channels, int componentBytes, bool half) FormatInfo(RenderTextureFormat format)
        {
            switch (format)
            {
                case RenderTextureFormat.ARGBFloat: return (4, 4, false);
                case RenderTextureFormat.RGFloat:   return (2, 4, false);
                case RenderTextureFormat.RFloat:    return (1, 4, false);
                case RenderTextureFormat.ARGBHalf:  return (4, 2, true);
                case RenderTextureFormat.RGHalf:    return (2, 2, true);
                case RenderTextureFormat.RHalf:     return (1, 2, true);
                default: throw new Exception($"Parex: unhandled texture format {format}.");
            }
        }

        private static float HalfToFloat(ushort h)
        {
            var s = (h >> 15) & 1;
            var e = (h >> 10) & 0x1F;
            var m = h & 0x3FF;

            float v = e == 0 ? m * (1f / 16777216f)
                    : e == 31 ? (m == 0 ? float.PositiveInfinity : float.NaN)
                    : (1f + m / 1024f) * Mathf.Pow(2f, e - 15);

            return s == 1 ? -v : v;
        }

        private static void MinMax(float[] v, out float lo, out float hi)
        {
            lo = float.MaxValue; hi = float.MinValue;
            foreach (var x in v) { if (x < lo) lo = x; if (x > hi) hi = x; }
        }

        private static float Max(float[] v)
        {
            var m = 0f;
            foreach (var x in v) if (x > m) m = x;
            return m;
        }

        // A per-cell colour map, upscaled to the output buffer (bottom-row-first, matching FLOW's stored data).
        private static Color32[] Render(int w, int h, int scale, Func<int, Color32> pixel)
        {
            return Upscale(w, h, scale, pixel);
        }

        private static Color32 Lerp(Color32 a, Color32 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Color32(
                (byte)(a.r + (b.r - a.r) * t),
                (byte)(a.g + (b.g - a.g) * t),
                (byte)(a.b + (b.b - a.b) * t), 255);
        }

        private static Color32 Terrain(float z, float lo, float hi)
        {
            return Lerp(new Color32(28, 32, 38, 255), new Color32(238, 236, 228, 255),
                (z - lo) / Mathf.Max(1e-4f, hi - lo));
        }

        private static Color32 DepthBlue(float d, float max)
        {
            if (d <= 1e-4f) return new Color32(245, 246, 244, 255);
            return Lerp(new Color32(200, 232, 240, 255), new Color32(6, 72, 96, 255), Mathf.Sqrt(d / Mathf.Max(1e-4f, max)));
        }

        // HEC-RAS RAS Mapper's velocity spectrum: blue (slow) -> cyan -> green -> yellow -> red (fast). Not
        // perceptually uniform or colourblind-safe (a rainbow never is), but it is the ramp a hydrology audience
        // reads off RAS Mapper output, and its bright blue low end stays visible on the dark terrain.
        private static readonly Color32[] HecRas =
        {
            new Color32(  0,   0, 255, 255),   // blue
            new Color32(  0, 255, 255, 255),   // cyan
            new Color32(  0, 255,   0, 255),   // green
            new Color32(255, 255,   0, 255),   // yellow
            new Color32(255,   0,   0, 255),   // red
        };

        // Inferno — perceptually uniform, colourblind-safe. Many distinguishable steps across the range, and
        // near-zero maps to the dark end so still water recedes while fast flow glows (flow-viz convention).
        private static readonly Color32[] Inferno =
        {
            new Color32(  0,   0,   4, 255),
            new Color32( 40,  11,  84, 255),
            new Color32(101,  21, 110, 255),
            new Color32(159,  42,  99, 255),
            new Color32(212,  72,  66, 255),
            new Color32(245, 125,  21, 255),
            new Color32(250, 193,  39, 255),
            new Color32(252, 255, 164, 255),
        };

        // Direction-coloured flow: hue runs around the compass with the flow direction, brightness with speed,
        // so still water is near-black and fast flow glows in a colour that tells you which way it is going.
        // (Read against a colour wheel: e.g. the direction of hue rotation is consistent across the image.)
        private static Color32 Flow(float vx, float vz, float maxSpeed)
        {
            var s = Mathf.Sqrt(vx * vx + vz * vz);

            if (s <= 1e-5f)
            {
                return new Color32(8, 8, 12, 255);   // near-black where still, matching the inferno low end
            }

            var hue   = Mathf.Repeat(Mathf.Atan2(vz, vx) / (2f * Mathf.PI) + 0.5f, 1f);   // 0..1 around the compass
            var value = Mathf.Sqrt(s / Mathf.Max(1e-5f, maxSpeed));                        // brightness by speed

            return Color.HSVToRGB(hue, 1f, value);
        }

        // The legend for the direction map: a wheel using the identical hue convention as Flow(), so a hue in
        // the field reads directly against it. Radius stands in for speed (dark centre = slow, bright rim = fast).
        private static Color32[] BuildDirectionWheel(int size)
        {
            var cols = new Color32[size * size];
            var c    = (size - 1) / 2f;

            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var dx  = (x - c) / c;
                    var dy  = (y - c) / c;                              // y up, matching the field's Texture2D
                    var rad = Mathf.Sqrt(dx * dx + dy * dy);

                    Color32 col;
                    if (rad > 1f)
                    {
                        col = new Color32(8, 8, 12, 255);
                    }
                    else
                    {
                        var hue = Mathf.Repeat(Mathf.Atan2(dy, dx) / (2f * Mathf.PI) + 0.5f, 1f);
                        col = Color.HSVToRGB(hue, 1f, rad);
                    }

                    cols[y * size + x] = col;
                }

            return cols;
        }

        private static void SaveDirectionWheel(string targetFolder)
        {
            const int size = 160;

            WritePng(Path.Combine(targetFolder, "direction_wheel.png"), BuildDirectionWheel(size), size, size);
        }

        // ---------------------------------------------------------------- velocity legend (colour bar)

        // The colour scale for a single-frame arrow export: the pinned override when set, otherwise this frame's
        // own peak speed. Returns 0 when there is no flow (so no legend is emitted).
        private float ArrowScale(string runPath, int checkpointIndex)
        {
            if (maxSpeedOverride > 0f) return maxSpeedOverride;

            return TryCheckpointMaxSpeed(runPath, checkpointIndex, out var m) ? m : 0f;
        }

        private static float CheckpointMaxSpeed(ParexCheckpointReader reader, int index)
        {
            if (index < 0 || index >= reader.CheckpointCount) return 0f;
            if (DecodeVelocity(reader, reader.Checkpoints[index], out var vx, out var vz, out _, out _) == false) return 0f;

            return MaxSpeed(vx, vz);
        }

        private static bool TryCheckpointMaxSpeed(string runPath, int index, out float max)
        {
            max = 0f;

            try
            {
                using (var reader = ParexCheckpointReader.Open(runPath))
                {
                    if (index < 0) index = reader.CheckpointCount - 1;
                    max = CheckpointMaxSpeed(reader, index);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not read max speed for '{runPath}' -- {e.Message}");
            }

            return max > 0f;
        }

        private static float TrackMaxSpeed(string runPath)
        {
            var max = 0f;

            try
            {
                using (var reader = ParexCheckpointReader.Open(runPath))
                {
                    for (var i = 0; i < reader.CheckpointCount; i++)
                    {
                        var m = CheckpointMaxSpeed(reader, i);
                        if (m > max) max = m;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not read track max speed for '{runPath}' -- {e.Message}");
            }

            return max;
        }

        // Ground elevation range (min..max) at a checkpoint, for the height legend. The terrain is static across a
        // run, so any checkpoint gives the same answer.
        private static bool TryGroundRange(string runPath, int index, out float lo, out float hi)
        {
            lo = 0f; hi = 0f;

            try
            {
                using (var reader = ParexCheckpointReader.Open(runPath))
                {
                    if (index < 0) index = reader.CheckpointCount - 1;
                    if (index < 0 || index >= reader.CheckpointCount) return false;

                    var g = Decode(reader, reader.Checkpoints[index], ParexTexture.FlowA, 0, out _, out _);
                    if (g == null) return false;

                    MinMax(g, out lo, out hi);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not read ground range for '{runPath}' -- {e.Message}");
            }

            return hi > lo;
        }

        private static float CheckpointMaxDepth(ParexCheckpointReader reader, int index)
        {
            if (index < 0 || index >= reader.CheckpointCount) return 0f;

            var d = Decode(reader, reader.Checkpoints[index], ParexTexture.FlowC, 0, out _, out _);

            return d == null ? 0f : Max(d);
        }

        private static bool TryCheckpointMaxDepth(string runPath, int index, out float max)
        {
            max = 0f;

            try
            {
                using (var reader = ParexCheckpointReader.Open(runPath))
                {
                    if (index < 0) index = reader.CheckpointCount - 1;
                    max = CheckpointMaxDepth(reader, index);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not read max depth for '{runPath}' -- {e.Message}");
            }

            return max > 0f;
        }

        private static float TrackMaxDepth(string runPath)
        {
            var max = 0f;

            try
            {
                using (var reader = ParexCheckpointReader.Open(runPath))
                {
                    for (var i = 0; i < reader.CheckpointCount; i++)
                    {
                        var m = CheckpointMaxDepth(reader, i);
                        if (m > max) max = m;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"Parex: could not read track max depth for '{runPath}' -- {e.Message}");
            }

            return max;
        }

        // A labelled colour bar over a TRANSPARENT background, so it composites onto any exported frame. `rampAt`
        // gives the colour at bar fraction p (0 = bottom = `lo`, 1 = top = `hi`); passing the field's own colour
        // function makes the bar read exactly as the map does. `title` is limited to the bitmap font's glyphs
        // (digits, '.', '-', '/', 'm', 's'), which is enough for the unit labels used here.
        private static Color32[] BuildColorbarLegend(string title, float lo, float hi, Func<float, Color32> rampAt,
            out int W, out int H)
        {
            const int pad = 16, barW = 40, barH = 320, gap = 10, labelW = 78, fontPx = 2;
            const int titleH = 7 * fontPx + 8;

            W = pad + barW + gap + labelW + pad;
            H = pad + titleH + barH + pad;

            // No background fill: Color32's default is (0,0,0,0), i.e. fully transparent. Authored top-down,
            // flipped to Unity's bottom-first order at the end.
            var px = new Color32[W * H];

            // Dark ink, not white: on a transparent background the labels have to read against light map areas
            // (light terrain, dry/shallow water) where white would vanish.
            var ink = new Color32(24, 26, 30, 255);

            DrawText(px, W, H, pad, pad, title, ink, fontPx);

            var barTop = pad + titleH;

            for (var r = 0; r < barH; r++)
            {
                var p   = 1f - (float)r / (barH - 1);        // top row = hi (p=1), bottom = lo (p=0)
                var col = rampAt(p);

                for (var x = 0; x < barW; x++) px[(barTop + r) * W + (pad + x)] = col;
            }

            // 1px frame so the bar stays delineated over whatever it is laid on.
            for (var r = -1; r <= barH; r++)
            {
                Plot(px, W, H, pad - 1,    barTop + r, ink);
                Plot(px, W, H, pad + barW, barTop + r, ink);
            }
            for (var x = -1; x <= barW; x++)
            {
                Plot(px, W, H, pad + x, barTop - 1,    ink);
                Plot(px, W, H, pad + x, barTop + barH, ink);
            }

            const int ticks = 4;                              // -> 5 labels: lo, ¼, ½, ¾, hi
            var labelX = pad + barW + gap;

            for (var k = 0; k <= ticks; k++)
            {
                var p = (float)k / ticks;
                var v = Mathf.Lerp(lo, hi, p);
                var y = barTop + (int)((1f - p) * (barH - 1));

                for (var x = 0; x < gap; x++) Plot(px, W, H, pad + barW + x, y, ink);   // tick mark

                DrawText(px, W, H, labelX, y - 7 * fontPx / 2, v.ToString("0.00"), ink, fontPx);
            }

            var cols = new Color32[W * H];
            for (var r = 0; r < H; r++) Array.Copy(px, r * W, cols, (H - 1 - r) * W, W);   // top-down -> bottom-first

            return cols;
        }

        // Velocity: the HEC-RAS spectrum, 0 -> maxSpeed in m/s. Matches the quiver colouring.
        private static void SaveVelocityLegend(string targetFolder, float maxSpeed)
        {
            var cols = BuildColorbarLegend("m/s", 0f, maxSpeed, p => Ramp(HecRas, p), out var w, out var h);

            WritePng(Path.Combine(targetFolder, "velocity_legend.png"), cols, w, h);
        }

        // Ground height: the terrain grey ramp, low (dark) -> high (light), in metres. Uses Terrain() directly so
        // the bar colour equals the map colour at each elevation.
        private static void SaveHeightLegend(string targetFolder, float lo, float hi)
        {
            var cols = BuildColorbarLegend("m", lo, hi, p => Terrain(Mathf.Lerp(lo, hi, p), lo, hi),
                out var w, out var h);

            WritePng(Path.Combine(targetFolder, "height_legend.png"), cols, w, h);
        }

        // Water depth: the DepthBlue ramp, 0 (dry) -> maxDepth (deep), in metres. Uses DepthBlue() directly, so the
        // bar carries the same sqrt lift the depth field does.
        private static void SaveDepthLegend(string targetFolder, float maxDepth)
        {
            var cols = BuildColorbarLegend("m", 0f, maxDepth, p => DepthBlue(p * maxDepth, maxDepth),
                out var w, out var h);

            WritePng(Path.Combine(targetFolder, "depth_legend.png"), cols, w, h);
        }

        // Minimal 5x7 bitmap font, enough for numeric labels and the "m/s" unit. Each glyph is 7 rows of 5 bits.
        private static void DrawText(Color32[] buf, int w, int h, int x, int y, string text, Color32 col, int px)
        {
            foreach (var ch in text)
            {
                var glyph = Glyph(ch);

                for (var row = 0; row < 7; row++)
                    for (var bit = 0; bit < 5; bit++)
                        if ((glyph[row] & (1 << (4 - bit))) != 0)
                            for (var dy = 0; dy < px; dy++)
                                for (var dx = 0; dx < px; dx++)
                                    Plot(buf, w, h, x + bit * px + dx, y + row * px + dy, col);

                x += 6 * px;   // 5px glyph + 1px spacing
            }
        }

        private static byte[] Glyph(char c)
        {
            switch (c)
            {
                case '0': return new byte[] { 0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E };
                case '1': return new byte[] { 0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E };
                case '2': return new byte[] { 0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F };
                case '3': return new byte[] { 0x1F, 0x02, 0x04, 0x02, 0x01, 0x11, 0x0E };
                case '4': return new byte[] { 0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02 };
                case '5': return new byte[] { 0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E };
                case '6': return new byte[] { 0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E };
                case '7': return new byte[] { 0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08 };
                case '8': return new byte[] { 0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E };
                case '9': return new byte[] { 0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C };
                case '.': return new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x06, 0x06 };
                case '-': return new byte[] { 0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00 };
                case '/': return new byte[] { 0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10 };
                case 'm': return new byte[] { 0x00, 0x00, 0x1A, 0x15, 0x15, 0x15, 0x15 };
                case 's': return new byte[] { 0x00, 0x00, 0x0E, 0x10, 0x0E, 0x01, 0x1E };
                default:  return new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };
            }
        }

        private static Color32 Ramp(Color32[] stops, float t)
        {
            t = Mathf.Clamp01(t);

            var f = t * (stops.Length - 1);
            var i = Mathf.FloorToInt(f);

            if (i >= stops.Length - 1) return stops[stops.Length - 1];

            return Lerp(stops[i], stops[i + 1], f - i);
        }

        private static Color32 Speed(float s, float max)
        {
            // sqrt lifts the low end so slow, spread-out flow is still visible.
            return Ramp(Inferno, Mathf.Sqrt(s / Mathf.Max(1e-5f, max)));
        }

        private static Color32 Composite(float z, float d, float lo, float hi, float dmax)
        {
            var bg = Terrain(z, lo, hi);

            if (d <= 1e-4f) return bg;

            var a = 0.25f + 0.6f * Mathf.Sqrt(d / Mathf.Max(1e-4f, dmax));

            return new Color32(
                (byte)(bg.r * (1 - a) + 12 * a),
                (byte)(bg.g * (1 - a) + 120 * a),
                (byte)(bg.b * (1 - a) + 165 * a), 255);
        }

        // Terrain in grey with the velocity field glowing over it via the inferno ramp: slow/still shows the
        // bare terrain, fast flow lights up in context of the channels it runs through.
        private static Color32 CompositeVelocity(float z, float s, float lo, float hi, float smax)
        {
            var bg = Terrain(z, lo, hi);
            var gl = Mathf.Sqrt(s / Mathf.Max(1e-5f, smax));

            if (gl < 0.03f) return bg;

            return Lerp(bg, Ramp(Inferno, gl), gl);
        }

        // ---------------------------------------------------------------- quiver (arrow) rendering

        // A quiver plot: dimmed terrain with one arrow per `spacing`-cell block, pointing the way the flow goes,
        // its length scaled by local speed and its colour on the HEC-RAS spectrum. Legible at a glance and needs
        // no colour-wheel legend, which is what the plain direction-hue map trades for density.
        private static Color32[] Quiver(float[] ground, float[] vx, float[] vz, int w, int h, int scale, int spacing,
            float fixedMax = -1f, bool overTerrain = true)
        {
            Color32[] cols;

            if (overTerrain)
            {
                // Dimmed terrain background so the arrows read on top of it.
                MinMax(ground, out var lo, out var hi);
                var range = Mathf.Max(1e-4f, hi - lo);

                cols = Upscale(w, h, scale,
                    i => Lerp(new Color32(12, 14, 17, 255), new Color32(96, 98, 92, 255), (ground[i] - lo) / range));
            }
            else
            {
                // Flat near-black background, matching the direction/velocity field views.
                var flat = new Color32(8, 8, 12, 255);
                cols = new Color32[w * scale * h * scale];
                for (var i = 0; i < cols.Length; i++) cols[i] = flat;
            }

            DrawArrows(cols, w * scale, h * scale, vx, vz, w, h, scale, spacing, fixedMax, outline: false);

            return cols;
        }

        // The full-context view: terrain + water (blue by depth) with the flow arrows drawn over it. The arrows
        // carry a dark halo here so the HEC-RAS speed colours stay legible even over the blue water.
        private static Color32[] CompositeArrows(float[] ground, float[] depth, float[] vx, float[] vz,
            int w, int h, int scale, int spacing, float fixedMax = -1f)
        {
            MinMax(ground, out var lo, out var hi);
            var dmax = Max(depth);

            var cols = Upscale(w, h, scale, i => Composite(ground[i], depth[i], lo, hi, dmax));

            DrawArrows(cols, w * scale, h * scale, vx, vz, w, h, scale, spacing, fixedMax, outline: true);

            return cols;
        }

        // Upscale a per-cell colour into the output buffer (nearest-neighbour, matching Render's block fill).
        private static Color32[] Upscale(int w, int h, int scale, Func<int, Color32> pixel)
        {
            var OW   = w * scale;
            var cols = new Color32[OW * h * scale];

            for (var y = 0; y < h; y++)
                for (var x = 0; x < w; x++)
                {
                    var c = pixel(y * w + x);

                    for (var sy = 0; sy < scale; sy++)
                        for (var sx = 0; sx < scale; sx++)
                        {
                            cols[(y * scale + sy) * OW + (x * scale + sx)] = c;
                        }
                }

            return cols;
        }

        // One arrow per `spacing`-cell block, drawn into an existing background buffer. `outline` adds a dark halo
        // under each arrow so it survives a busy (e.g. blue-water) background.
        private static void DrawArrows(Color32[] cols, int ow, int oh, float[] vx, float[] vz,
            int w, int h, int scale, int spacing, float fixedMax, bool outline)
        {
            spacing = Mathf.Max(2, spacing);

            // Two separate scales, deliberately decoupled:
            //  * fieldMax (this frame's own peak) sets arrow length and the near-still cull, so arrows always fill
            //    their cells and slow-but-present flow is still drawn -- independent of the colour scale.
            //  * colourMax is the caller-supplied pin (a fixed m/s scale for the legend / cross-run comparison),
            //    or the frame peak when unset. It only tints the arrows; it never resizes or removes them.
            var fieldMax = Mathf.Max(1e-6f, MaxSpeed(vx, vz));
            var colourMax = fixedMax > 0f ? fixedMax : fieldMax;
            var arrowMax  = spacing * scale * 0.9f;   // longest arrow spans roughly one cell block

            var halo = new Color32(6, 8, 12, 255);

            for (var gy = spacing / 2; gy < h; gy += spacing)
                for (var gx = spacing / 2; gx < w; gx += spacing)
                {
                    // Average the velocity over the block so a single arrow reflects the local field, not one noisy cell.
                    float ax = 0f, az = 0f;
                    var   cnt = 0;

                    for (var oy = -spacing / 2; oy <= spacing / 2; oy++)
                        for (var ox = -spacing / 2; ox <= spacing / 2; ox++)
                        {
                            var X = gx + ox;
                            var Y = gy + oy;
                            if (X < 0 || X >= w || Y < 0 || Y >= h) continue;

                            var idx = Y * w + X;
                            ax += vx[idx];
                            az += vz[idx];
                            cnt++;
                        }

                    if (cnt == 0) continue;

                    ax /= cnt;
                    az /= cnt;

                    var sp = Mathf.Sqrt(ax * ax + az * az);
                    if (sp < 0.03f * fieldMax) continue;   // leave only genuinely still blocks bare (relative to this frame)

                    var len  = Mathf.Max(3f, arrowMax * Mathf.Sqrt(sp / fieldMax));   // length fills the cell; sqrt lifts the low end
                    var frac = sp / colourMax;                                        // colour on the (possibly pinned) legend scale
                    var dx   = ax / sp;
                    var dz   = az / sp;

                    // Centre of the block in output pixels (y up, matching the background fill).
                    var cx = (gx + 0.5f) * scale;
                    var cy = (gy + 0.5f) * scale;

                    var hx = cx + dx * len * 0.5f;
                    var hy = cy + dz * len * 0.5f;
                    var tx = cx - dx * len * 0.5f;
                    var ty = cy - dz * len * 0.5f;

                    var ang = Mathf.Atan2(dz, dx);
                    var hl  = len * 0.32f;
                    var a1  = ang + Mathf.PI - 0.5f;
                    var a2  = ang + Mathf.PI + 0.5f;

                    var b1x = (int)(hx + Mathf.Cos(a1) * hl);
                    var b1y = (int)(hy + Mathf.Sin(a1) * hl);
                    var b2x = (int)(hx + Mathf.Cos(a2) * hl);
                    var b2y = (int)(hy + Mathf.Sin(a2) * hl);

                    // Dark halo first (a fatter, darker copy), so the coloured arrow reads on any background.
                    if (outline)
                    {
                        DrawLine(cols, ow, oh, (int)tx, (int)ty, (int)hx, (int)hy, halo, 1);
                        DrawLine(cols, ow, oh, (int)hx, (int)hy, b1x, b1y, halo, 1);
                        DrawLine(cols, ow, oh, (int)hx, (int)hy, b2x, b2y, halo, 1);
                    }

                    // Colour by speed on the HEC-RAS velocity spectrum (blue slow -> red fast), linear in speed so
                    // it reads straight off the colour bar in velocity_legend.png, the way a RAS Mapper map does.
                    var col = Ramp(HecRas, frac);

                    DrawLine(cols, ow, oh, (int)tx, (int)ty, (int)hx, (int)hy, col);
                    DrawLine(cols, ow, oh, (int)hx, (int)hy, b1x, b1y, col);
                    DrawLine(cols, ow, oh, (int)hx, (int)hy, b2x, b2y, col);
                }
        }

        // Bresenham line. radius 0 draws the default ~2px stroke; radius >= 1 draws a fatter square brush (used for
        // the halo under composite arrows).
        private static void DrawLine(Color32[] buf, int w, int h, int x0, int y0, int x1, int y1, Color32 c, int radius = 0)
        {
            var dx = Mathf.Abs(x1 - x0);
            var dy = -Mathf.Abs(y1 - y0);
            var sx = x0 < x1 ? 1 : -1;
            var sy = y0 < y1 ? 1 : -1;
            var err = dx + dy;

            while (true)
            {
                Brush(buf, w, h, x0, y0, c, radius);

                if (x0 == x1 && y0 == y1) break;

                var e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private static void Brush(Color32[] buf, int w, int h, int cx, int cy, Color32 c, int radius)
        {
            if (radius <= 0)
            {
                // The original ~2px stroke, kept identical for the plain quiver.
                Plot(buf, w, h, cx,     cy,     c);
                Plot(buf, w, h, cx + 1, cy,     c);
                Plot(buf, w, h, cx,     cy + 1, c);

                return;
            }

            for (var dy = -radius; dy <= radius; dy++)
                for (var dx = -radius; dx <= radius; dx++)
                    Plot(buf, w, h, cx + dx, cy + dy, c);
        }

        private static void Plot(Color32[] buf, int w, int h, int x, int y, Color32 c)
        {
            if (x >= 0 && x < w && y >= 0 && y < h) buf[y * w + x] = c;
        }
    }
}

using System.IO;
using UnityEngine;
using FLOW;

public class FlowSimulationDiskRecorder : MonoBehaviour
{
    public FlowSimulation simulation;

    Texture2D depthTexture;
    Texture2D velocityTexture;

    string outputFolder;
    int frameIndex = 0;

    void Start()
    {
        if (simulation == null)
            simulation = GetComponent<FlowSimulation>();

        if (simulation == null)
        {
            Debug.LogError("FlowSimulationDiskRecorder: No FlowSimulation found.");
            return;
        }

        int width = simulation.ColumnCount.x;
        int height = simulation.ColumnCount.z;

        depthTexture = new Texture2D(width, height, TextureFormat.RFloat, false);
        velocityTexture = new Texture2D(width, height, TextureFormat.RGBAFloat, false);

        outputFolder = Path.Combine(Application.dataPath, "flow_output");

        if (!Directory.Exists(outputFolder))
            Directory.CreateDirectory(outputFolder);

        simulation.OnUpdated += CaptureFrame;

        Debug.Log($"Flow recorder initialized ({width}x{height})");
        Debug.Log($"Saving frames to: {outputFolder}");
    }

    void CaptureFrame()
    {
        float[,] depth = CaptureDepth();
        Vector2[,] velocity = CaptureVelocity();

        SaveFrame(depth, velocity);

        frameIndex++;
    }

    float[,] CaptureDepth()
    {
        RenderTexture rt = simulation.CurrentFlowDataC;

        RenderTexture.active = rt;

        depthTexture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        depthTexture.Apply();

        RenderTexture.active = null;

        int w = rt.width;
        int h = rt.height;

        float[,] depth = new float[w, h];

        Color[] pixels = depthTexture.GetPixels();

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            depth[x, y] = pixels[y * w + x].r;
        }

        return depth;
    }

    Vector2[,] CaptureVelocity()
    {
        RenderTexture rt = simulation.CurrentFlowDataB;

        RenderTexture.active = rt;

        velocityTexture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        velocityTexture.Apply();

        RenderTexture.active = null;

        int w = rt.width;
        int h = rt.height;

        Vector2[,] velocity = new Vector2[w, h];

        Color[] pixels = velocityTexture.GetPixels();

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            Color p = pixels[y * w + x];

            float vx = p.r;
            float vz = p.b;

            velocity[x, y] = new Vector2(vx, vz);
        }

        return velocity;
    }

    void SaveFrame(float[,] depth, Vector2[,] velocity)
    {
        int w = depth.GetLength(0);
        int h = depth.GetLength(1);

        string file = Path.Combine(outputFolder, $"frame_{frameIndex:D6}.bin");

        using (BinaryWriter writer = new BinaryWriter(File.Open(file, FileMode.Create)))
        {
            writer.Write(w);
            writer.Write(h);

            // Write depth
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                writer.Write(depth[x, y]);

            // Write velocity
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                writer.Write(velocity[x, y].x);
                writer.Write(velocity[x, y].y);
            }
        }

        Debug.Log($"Saved frame {frameIndex}");
    }
}
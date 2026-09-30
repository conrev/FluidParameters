using UnityEngine;
using System;
using System.IO;
using FLOW;
using System.Collections.Generic;

namespace Parex
{
    [Serializable]
    public class SimulationRun
    {
        public string Name
        {
            get { return _name; }
            set { _name = value; }
        }

        public SimulationParameter Parameter
        {
            get { return _parameter; }
            set { _parameter = value; }
        }
        public void SaveToStreamingAssets(Texture2D thumbnail, FlowSnapshot snapshot)
        {
            string baseFolder = Application.streamingAssetsPath;
            string runFolder = Path.Combine(baseFolder, "Runs");
            string thumbFolder = Path.Combine(baseFolder, "Thumbnails");
            string snapshotFolder = Path.Combine(baseFolder, "Snapshots");

            Directory.CreateDirectory(runFolder);
            Directory.CreateDirectory(thumbFolder);
            Directory.CreateDirectory(snapshotFolder);

            // save thumbnail
            if (thumbnail != null)
            {
                string thumbFileName = $"{Name}.png";
                string thumbFullPath = Path.Combine(thumbFolder, thumbFileName);

                byte[] pngBytes = thumbnail.EncodeToPNG();
                File.WriteAllBytes(thumbFullPath, pngBytes);

                thumbnailPath = Path.Combine("Thumbnails", thumbFileName);
            }

            // save simulation snapshot
            string snapshotFileName = $"{Name}_snapshot{{0}}.json";
            snapshotPath = Path.Combine("Snapshots",snapshotFileName);
            snapshot.Title = snapshotPath;
            snapshot.SaveToFile();
        

            // save the rest of the data
            string runFileName = $"{Name}.json";
            string runFullPath = Path.Combine(runFolder, runFileName);

            string json = JsonUtility.ToJson(this, true);
            File.WriteAllText(runFullPath, json);

            Debug.Log($"SimulationRun saved to {runFullPath}");
        }
        public static SimulationRun LoadFromStreamingAssets(string runName)
        {
            string runPath = Path.Combine(
                Application.streamingAssetsPath,
                "Runs",
                $"{runName}.json");

            if (!File.Exists(runPath))
            {
                Debug.LogWarning($"Run not found: {runPath}");
                return null;
            }

            string json = File.ReadAllText(runPath);
            return JsonUtility.FromJson<SimulationRun>(json);
        }

        public Texture2D LoadThumbnail()
        {
            string fullPath = Path.Combine(Application.streamingAssetsPath, thumbnailPath);

            if (!File.Exists(fullPath))
                return null;

            byte[] bytes = File.ReadAllBytes(fullPath);
            Texture2D tex = new Texture2D(2, 2);
            tex.LoadImage(bytes);

            return tex;
        }

        public void LoadSimulationSnapshot(FlowSnapshot snapshot)
        {
            snapshot.Title = snapshotPath;
            snapshot.LoadFromFile();
        }

        // Private fields
        [SerializeField] private string _name;
        [SerializeField] private SimulationParameter _parameter;
        [SerializeField] private List<ObservationPoint> ObservationPoints = new();
        [SerializeField] private string snapshotPath;
        [SerializeField] private string thumbnailPath;

    }

   [Serializable]
    public class ObservationPoint
    {
        public string Id;

        public Vector3 Position;

        public List<ObservationSample> Samples = new();
    }

    [Serializable]
    public struct ObservationSample
    {
        public float time;

        public float fluidDepth;
        public Vector3 fluidVelocity;

        public float wetHeight;
        public Vector3 normal;

        public float foam;
    }


    [Serializable]
    public struct SimulationParameter
    {
        public float q;
    }   
}

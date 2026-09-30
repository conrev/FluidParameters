using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using FLOW;

namespace Parex
{
    /// <summary>Reads a Parex checkpoint container and restores any checkpoint into a live FlowSimulation.
    ///
    /// The checkpoint index is loaded up front, so seeking to an arbitrary simulation time is a lookup plus
    /// a direct read at the stored blob offsets -- this is what makes scrubbing across a run cheap.
    ///
    /// Because the stored bytes are the simulation's own raw texture data, a restored checkpoint is a
    /// complete state, not just something renderable: stepping can continue from it.</summary>
    public sealed class ParexCheckpointReader : IDisposable
    {
        private FileStream   stream;
        private BinaryReader reader;

        private ParexBlobRecord[]       blobs;
        private ParexCheckpointRecord[] checkpoints;

        private FlowSnapshotData scratch;

        public ParexRunHeader Header { get; private set; }

        public IReadOnlyList<ParexCheckpointRecord> Checkpoints { get { return checkpoints; } }

        public int CheckpointCount { get { return checkpoints != null ? checkpoints.Length : 0; } }

        public string Path { get; private set; }

        public static ParexCheckpointReader Open(string path)
        {
            return new ParexCheckpointReader(path);
        }

        public ParexCheckpointReader(string path)
        {
            if (File.Exists(path) == false)
            {
                throw new FileNotFoundException($"Parex: checkpoint file not found.", path);
            }

            Path = path;

            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            reader = new BinaryReader(stream);

            var magic = reader.ReadUInt32();

            if (magic != ParexCheckpointFormat.Magic)
            {
                throw new InvalidDataException($"Parex: '{path}' is not a checkpoint container.");
            }

            var version = reader.ReadInt32();

            if (version != ParexCheckpointFormat.Version)
            {
                throw new InvalidDataException(
                    $"Parex: '{path}' uses format version {version}, this build reads version {ParexCheckpointFormat.Version}.");
            }

            var indexOffset = reader.ReadInt64();

            Header = ParexCheckpointIO.ReadHeader(reader);

            if (indexOffset <= 0 || indexOffset >= stream.Length)
            {
                throw new InvalidDataException(
                    $"Parex: '{path}' has no valid checkpoint index -- the run was likely interrupted before it closed.");
            }

            stream.Seek(indexOffset, SeekOrigin.Begin);

            ReadIndex();
        }

        private void ReadIndex()
        {
            var blobCount = reader.ReadInt32();

            blobs = new ParexBlobRecord[blobCount];

            for (var i = 0; i < blobCount; i++)
            {
                var record = new ParexBlobRecord();

                record.Offset       = reader.ReadInt64();
                record.StoredLength = reader.ReadInt32();
                record.RawLength    = reader.ReadInt32();
                record.Compression  = (ParexCompression)reader.ReadByte();
                record.Format       = (RenderTextureFormat)reader.ReadInt32();
                record.Width        = reader.ReadInt32();
                record.Height       = reader.ReadInt32();

                blobs[i] = record;
            }

            var checkpointCount = reader.ReadInt32();

            checkpoints = new ParexCheckpointRecord[checkpointCount];

            for (var i = 0; i < checkpointCount; i++)
            {
                var record = new ParexCheckpointRecord();

                record.SimTime   = reader.ReadSingle();
                record.StepIndex = reader.ReadInt64();

                var entryCount = reader.ReadInt32();

                record.Entries = new ParexCheckpointEntry[entryCount];

                for (var e = 0; e < entryCount; e++)
                {
                    var texture = (ParexTexture)reader.ReadByte();
                    var blobId  = reader.ReadInt32();

                    record.Entries[e] = new ParexCheckpointEntry(texture, blobId);
                }

                checkpoints[i] = record;
            }
        }

        /// <summary>Returns the raw texture bytes for a blob -- identical to what GetRawTextureData produced
        /// at capture time.</summary>
        public byte[] ReadBlob(int blobId, out RenderTextureFormat format, out Vector2Int size)
        {
            ThrowIfDisposed();

            if (blobId < 0 || blobId >= blobs.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(blobId));
            }

            var record = blobs[blobId];

            format = record.Format;
            size   = new Vector2Int(record.Width, record.Height);

            var stored = new byte[record.StoredLength];

            stream.Seek(record.Offset, SeekOrigin.Begin);

            var offset = 0;

            while (offset < stored.Length)
            {
                var read = stream.Read(stored, offset, stored.Length - offset);

                if (read <= 0)
                {
                    throw new EndOfStreamException($"Parex: blob {blobId} is truncated in '{Path}'.");
                }

                offset += read;
            }

            return ParexCheckpointIO.Decode(stored, record.RawLength, record.Compression);
        }

        /// <summary>Index of the checkpoint closest to the given simulation time.</summary>
        public int IndexOfNearest(float simTime)
        {
            ThrowIfDisposed();

            if (checkpoints == null || checkpoints.Length == 0)
            {
                return -1;
            }

            var low  = 0;
            var high = checkpoints.Length - 1;

            while (low < high)
            {
                var mid = (low + high) / 2;

                if (checkpoints[mid].SimTime < simTime)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid;
                }
            }

            if (low > 0)
            {
                var previousGap = Mathf.Abs(checkpoints[low - 1].SimTime - simTime);
                var currentGap  = Mathf.Abs(checkpoints[low].SimTime - simTime);

                if (previousGap <= currentGap)
                {
                    return low - 1;
                }
            }

            return low;
        }

        /// <summary>Restores a checkpoint into a live simulation. The simulation can be stepped onwards from
        /// this point, or simply rendered.</summary>
        public void RestoreInto(FlowSimulation simulation, int checkpointIndex)
        {
            ThrowIfDisposed();

            if (simulation == null)
            {
                throw new ArgumentNullException(nameof(simulation));
            }

            if (checkpointIndex < 0 || checkpointIndex >= checkpoints.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(checkpointIndex));
            }

            if (scratch == null)
            {
                scratch = new FlowSnapshotData();
            }

            // Clear every slot first so textures absent from this checkpoint cannot bleed through from a
            // previous restore -- RawToSimulation skips slots whose RawData is null.
            ParexSnapshotBridge.ReleaseAll(scratch);

            var record = checkpoints[checkpointIndex];

            for (var i = 0; i < record.Entries.Length; i++)
            {
                var entry = record.Entries[i];

                var payload = ReadBlob(entry.BlobId, out var format, out var size);

                ParexSnapshotBridge.Restore(scratch, entry.Texture, payload, format, size);
            }

            ParexSnapshotBridge.ApplyToSimulation(scratch, simulation);
            ParexSnapshotBridge.ReleaseReadable(scratch);
        }

        /// <summary>Restores the checkpoint nearest the given simulation time. Returns the index used.</summary>
        public int RestoreNearest(FlowSimulation simulation, float simTime)
        {
            var index = IndexOfNearest(simTime);

            if (index >= 0)
            {
                RestoreInto(simulation, index);
            }

            return index;
        }

        private void ThrowIfDisposed()
        {
            if (stream == null)
            {
                throw new ObjectDisposedException(nameof(ParexCheckpointReader));
            }
        }

        public void Dispose()
        {
            if (scratch != null)
            {
                ParexSnapshotBridge.ReleaseAll(scratch);

                scratch = null;
            }

            if (reader != null)
            {
                reader.Dispose();

                reader = null;
                stream = null;
            }
        }
    }
}

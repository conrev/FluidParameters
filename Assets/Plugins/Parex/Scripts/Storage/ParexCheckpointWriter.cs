using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace Parex
{
    /// <summary>Streams simulation checkpoints into a single seekable binary container.
    ///
    /// Two properties matter here:
    ///
    /// - Lossless. Blob payloads are the exact GetRawTextureData() bytes handed over by
    ///   ParexSnapshotBridge, at the simulation's own texture precision. Deflate is applied only as a
    ///   reversible size reduction, and is skipped whenever it fails to shrink a blob.
    ///
    /// - Deduplicated by content, not by assumption. Every texture is hashed at every checkpoint; when the
    ///   bytes are unchanged the checkpoint stores a reference to the existing blob instead of a second
    ///   copy. This collapses whatever happens to be static in a given run (ground height when wetness is
    ///   off, colour and material when the fluid is uniform, particle slots when particles are disabled)
    ///   without needing to declare in advance which channels those are. If something presumed static does
    ///   evolve, it is simply stored -- there is no silent loss.
    ///
    /// The blob table and checkpoint index are written on Dispose, and the header's index offset is patched
    /// so a reader can seek straight to them.</summary>
    public sealed class ParexCheckpointWriter : IDisposable
    {
        private FileStream   stream;
        private BinaryWriter writer;
        private SHA256       hasher;

        private readonly ParexRunHeader header;
        private readonly bool           compress;
        private readonly bool           verifyDeduplication;

        private readonly List<ParexBlobRecord>       blobs      = new List<ParexBlobRecord>();
        private readonly List<ParexCheckpointRecord> checkpoints = new List<ParexCheckpointRecord>();

        private readonly Dictionary<string, List<int>> hashToBlobIds = new Dictionary<string, List<int>>();

        private long indexOffsetFieldPosition;
        private long rawBytesSeen;
        private long deduplicatedBytesSaved;

        /// <summary>Total bytes of texture data handed to the writer, before dedup and compression.</summary>
        public long RawBytesSeen { get { return rawBytesSeen; } }

        /// <summary>Bytes avoided by content deduplication.</summary>
        public long DeduplicatedBytesSaved { get { return deduplicatedBytesSaved; } }

        public int BlobCount { get { return blobs.Count; } }

        public int CheckpointCount { get { return checkpoints.Count; } }

        public string Path { get; private set; }

        /// <param name="compress">Lossless Deflate over blob payloads. Disable to trade size for write speed.</param>
        /// <param name="verifyDeduplication">Re-read and byte-compare on a hash match before reusing a blob.
        /// Cheap relative to simulation stepping, and removes any reliance on hash collision resistance.</param>
        public ParexCheckpointWriter(string path, ParexRunHeader runHeader, bool compress = true, bool verifyDeduplication = true)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("Parex: checkpoint path is required.", nameof(path));
            }

            this.header              = runHeader ?? throw new ArgumentNullException(nameof(runHeader));
            this.compress            = compress;
            this.verifyDeduplication = verifyDeduplication;

            Path = path;

            var directory = System.IO.Path.GetDirectoryName(path);

            if (string.IsNullOrEmpty(directory) == false)
            {
                Directory.CreateDirectory(directory);
            }

            stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            writer = new BinaryWriter(stream);
            hasher = SHA256.Create();

            writer.Write(ParexCheckpointFormat.Magic);
            writer.Write(ParexCheckpointFormat.Version);

            indexOffsetFieldPosition = stream.Position;

            writer.Write((long)0);

            ParexCheckpointIO.WriteHeader(writer, header);
        }

        /// <summary>Adds a texture payload, returning the id of either a newly written blob or an existing
        /// one with identical content.</summary>
        public int AddBlob(byte[] payload, RenderTextureFormat format, Vector2Int size)
        {
            ThrowIfDisposed();

            if (payload == null || payload.Length == 0)
            {
                return -1;
            }

            rawBytesSeen += payload.Length;

            var key = Convert.ToBase64String(hasher.ComputeHash(payload));

            if (hashToBlobIds.TryGetValue(key, out var candidates) == true)
            {
                for (var i = 0; i < candidates.Count; i++)
                {
                    var candidateId = candidates[i];

                    if (Matches(candidateId, payload, format, size) == true)
                    {
                        deduplicatedBytesSaved += payload.Length;

                        return candidateId;
                    }
                }
            }
            else
            {
                candidates = new List<int>();

                hashToBlobIds.Add(key, candidates);
            }

            var record = new ParexBlobRecord();

            record.RawLength = payload.Length;
            record.Format    = format;
            record.Width     = size.x;
            record.Height    = size.y;

            var stored = payload;

            record.Compression = ParexCompression.None;

            if (compress == true)
            {
                var compressed = ParexCheckpointIO.Compress(payload);

                if (compressed.Length < payload.Length)
                {
                    stored             = compressed;
                    record.Compression = ParexCompression.Deflate;
                }
            }

            stream.Seek(0, SeekOrigin.End);

            record.Offset       = stream.Position;
            record.StoredLength = stored.Length;

            stream.Write(stored, 0, stored.Length);

            var blobId = blobs.Count;

            blobs.Add(record);
            candidates.Add(blobId);

            return blobId;
        }

        /// <summary>Records one checkpoint referencing already-added blobs.</summary>
        public void AddCheckpoint(float simTime, long stepIndex, IList<ParexCheckpointEntry> entries)
        {
            ThrowIfDisposed();

            var record = new ParexCheckpointRecord();

            record.SimTime   = simTime;
            record.StepIndex = stepIndex;

            if (entries != null && entries.Count > 0)
            {
                record.Entries = new ParexCheckpointEntry[entries.Count];

                for (var i = 0; i < entries.Count; i++)
                {
                    record.Entries[i] = entries[i];
                }
            }

            checkpoints.Add(record);
        }

        private bool Matches(int blobId, byte[] payload, RenderTextureFormat format, Vector2Int size)
        {
            var record = blobs[blobId];

            if (record.RawLength != payload.Length ||
                record.Format    != format         ||
                record.Width     != size.x         ||
                record.Height    != size.y)
            {
                return false;
            }

            if (verifyDeduplication == false)
            {
                return true;
            }

            var resumePosition = stream.Position;

            try
            {
                var stored = new byte[record.StoredLength];

                // Ensure anything still buffered is on disk before we read it back.
                writer.Flush();
                stream.Flush();

                stream.Seek(record.Offset, SeekOrigin.Begin);

                var offset = 0;

                while (offset < stored.Length)
                {
                    var read = stream.Read(stored, offset, stored.Length - offset);

                    if (read <= 0)
                    {
                        return false;
                    }

                    offset += read;
                }

                var decoded = ParexCheckpointIO.Decode(stored, record.RawLength, record.Compression);

                return ParexCheckpointIO.BytesEqual(decoded, payload);
            }
            finally
            {
                stream.Seek(resumePosition, SeekOrigin.Begin);
            }
        }

        private void WriteIndex()
        {
            stream.Seek(0, SeekOrigin.End);

            var indexOffset = stream.Position;

            writer.Write(blobs.Count);

            for (var i = 0; i < blobs.Count; i++)
            {
                var record = blobs[i];

                writer.Write(record.Offset);
                writer.Write(record.StoredLength);
                writer.Write(record.RawLength);
                writer.Write((byte)record.Compression);
                writer.Write((int)record.Format);
                writer.Write(record.Width);
                writer.Write(record.Height);
            }

            writer.Write(checkpoints.Count);

            for (var i = 0; i < checkpoints.Count; i++)
            {
                var record = checkpoints[i];

                writer.Write(record.SimTime);
                writer.Write(record.StepIndex);

                var entries = record.Entries ?? Array.Empty<ParexCheckpointEntry>();

                writer.Write(entries.Length);

                for (var e = 0; e < entries.Length; e++)
                {
                    writer.Write((byte)entries[e].Texture);
                    writer.Write(entries[e].BlobId);
                }
            }

            writer.Flush();

            stream.Seek(indexOffsetFieldPosition, SeekOrigin.Begin);

            writer.Write(indexOffset);
            writer.Flush();
        }

        private void ThrowIfDisposed()
        {
            if (stream == null)
            {
                throw new ObjectDisposedException(nameof(ParexCheckpointWriter));
            }
        }

        public void Dispose()
        {
            if (stream == null)
            {
                return;
            }

            try
            {
                WriteIndex();
            }
            finally
            {
                writer.Dispose();
                hasher.Dispose();

                writer = null;
                stream = null;
                hasher = null;
            }
        }
    }
}

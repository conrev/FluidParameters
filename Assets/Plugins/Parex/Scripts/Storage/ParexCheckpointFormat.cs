using System;
using UnityEngine;

namespace Parex
{
    /// <summary>Identifies one of the twelve RenderTextures that make up a FLOW simulation state.
    /// The ordering deliberately mirrors FlowSnapshotData's internal indexing, so a ParexTexture value
    /// can be used interchangeably with that class's texture slots.</summary>
    public enum ParexTexture
    {
        /// <summary>Ground height (R) and wet height (G).</summary>
        FlowA = 0,

        /// <summary>Column velocity / outflow.</summary>
        FlowB = 1,

        /// <summary>Fluid depth (R).</summary>
        FlowC = 2,

        /// <summary>Fluid red, green, blue, alpha.</summary>
        FlowD = 3,

        /// <summary>Fluid emission, smoothness, metallic, viscosity.</summary>
        FlowE = 4,

        /// <summary>Fluid foam, custom1, custom2, custom3.</summary>
        FlowF = 5,

        ParticleA = 6,
        ParticleB = 7,
        ParticleC = 8,
        ParticleD = 9,
        ParticleE = 10,
        ParticleF = 11
    }

    /// <summary>How a stored blob's bytes were encoded. Both options are lossless -- Deflate is a pure
    /// byte-for-byte compression of the raw texture data, never a reduction in precision.</summary>
    public enum ParexCompression : byte
    {
        None    = 0,
        Deflate = 1
    }

    /// <summary>Constants and helpers describing the on-disk checkpoint container.
    ///
    /// Layout:
    ///   [magic][version][indexOffset][run header]
    ///   [blob payloads, streamed in write order]
    ///   [blob table + checkpoint index, at indexOffset]
    ///
    /// The index lives at the end (its size is not known until the run completes) and indexOffset in the
    /// header is patched on close, so a reader can seek straight to it.</summary>
    public static class ParexCheckpointFormat
    {
        /// <summary>ASCII "PRXC".</summary>
        public const uint Magic = 0x43585250;

        /// <summary>Version 2 added ParexRunHeader.WarmupDuration.</summary>
        public const int Version = 2;

        public const int TextureCount = 12;

        /// <summary>Textures 0-5: the fluid state.</summary>
        public const int FluidTextureMask = 0x03F;

        /// <summary>Textures 6-11: the particle state.</summary>
        public const int ParticleTextureMask = 0xFC0;

        public const int AllTextureMask = 0xFFF;

        public const string FileExtension = ".parex";

        public static bool IsParticle(ParexTexture texture)
        {
            return (int)texture >= (int)ParexTexture.ParticleA;
        }

        public static bool MaskContains(int mask, ParexTexture texture)
        {
            return (mask & (1 << (int)texture)) != 0;
        }

        public static int MaskWith(int mask, ParexTexture texture)
        {
            return mask | (1 << (int)texture);
        }
    }

    /// <summary>Run-level metadata written once at the top of a checkpoint file. This is everything a
    /// consumer needs to interpret the stored fields without access to the originating scene.</summary>
    [Serializable]
    public sealed class ParexRunHeader
    {
        public string RunName = string.Empty;

        /// <summary>Simulation grid dimensions, from FlowSimulation.ColumnCount (x and z).</summary>
        public int GridWidth;
        public int GridHeight;

        /// <summary>World-space distance between columns, from FlowSimulation.ColumnSeparation.</summary>
        public Vector3 ColumnSeparation;

        /// <summary>The delta passed to UpdateFluidTransport for every step of this run.</summary>
        public float FixedStepDelta;

        /// <summary>Total simulated seconds the run was stepped for, excluding warm-up.</summary>
        public float TotalSimulatedDuration;

        /// <summary>Simulated seconds stepped before the checkpoint schedule began, letting the boundary
        /// equilibrate so t=0 records a settled state rather than a filling transient. Recorded because a
        /// run's opening state is only interpretable if you know how it was reached.</summary>
        public float WarmupDuration;

        /// <summary>Parameter vector for this run. Kept as parallel name/value arrays rather than a fixed
        /// struct so the parameter space can grow beyond a single scalar without a format change.</summary>
        public string[] ParameterNames = Array.Empty<string>();
        public float[] ParameterValues = Array.Empty<float>();

        /// <summary>Bitmask of ParexTexture slots captured in this run.</summary>
        public int TextureMask = ParexCheckpointFormat.FluidTextureMask;

        public float GetParameter(string name, float fallback = 0f)
        {
            if (ParameterNames == null || ParameterValues == null)
            {
                return fallback;
            }

            var count = Mathf.Min(ParameterNames.Length, ParameterValues.Length);

            for (var i = 0; i < count; i++)
            {
                if (string.Equals(ParameterNames[i], name, StringComparison.Ordinal))
                {
                    return ParameterValues[i];
                }
            }

            return fallback;
        }
    }

    /// <summary>A single deduplicated payload in the blob table. Multiple checkpoints may reference the
    /// same blob id when a texture did not change between them.</summary>
    public struct ParexBlobRecord
    {
        public long Offset;

        /// <summary>Bytes actually occupied on disk (post-compression).</summary>
        public int StoredLength;

        /// <summary>Bytes after decoding -- the exact length of the original GetRawTextureData() array.</summary>
        public int RawLength;

        public ParexCompression Compression;

        public RenderTextureFormat Format;

        public int Width;
        public int Height;
    }

    /// <summary>Binds one texture slot of a checkpoint to the blob holding its bytes.</summary>
    public struct ParexCheckpointEntry
    {
        public ParexTexture Texture;
        public int BlobId;

        public ParexCheckpointEntry(ParexTexture texture, int blobId)
        {
            Texture = texture;
            BlobId  = blobId;
        }
    }

    /// <summary>One captured instant of simulation state.</summary>
    public sealed class ParexCheckpointRecord
    {
        /// <summary>Accumulated simulation seconds at capture time. This is simulation time, not wall-clock
        /// and not Time.time.</summary>
        public float SimTime;

        /// <summary>Number of completed physics steps at capture time.</summary>
        public long StepIndex;

        public ParexCheckpointEntry[] Entries = Array.Empty<ParexCheckpointEntry>();

        public bool TryGetBlobId(ParexTexture texture, out int blobId)
        {
            if (Entries != null)
            {
                for (var i = 0; i < Entries.Length; i++)
                {
                    if (Entries[i].Texture == texture)
                    {
                        blobId = Entries[i].BlobId;

                        return true;
                    }
                }
            }

            blobId = -1;

            return false;
        }
    }
}

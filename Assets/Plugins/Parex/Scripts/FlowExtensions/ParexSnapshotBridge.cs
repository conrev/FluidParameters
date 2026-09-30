using UnityEngine;
using FLOW;

namespace Parex
{
    /// <summary>Lossless capture and restore of FLOW simulation state.
    ///
    /// This is built directly on FlowSnapshotData's own conversion path -- SimulationToRaw, then
    /// ConvertRawToReadable, then ConvertReadableToSerializable (which is Texture2D.GetRawTextureData).
    /// The bytes produced here are therefore the exact bytes the stock FlowSnapshot writes, at the exact
    /// precision of the simulation's own RenderTexture formats. No quantization, no assumed value ranges,
    /// no reduction in precision. Restore is the same path in reverse, ending at RawToSimulation.
    ///
    /// It exists as a separate helper for two reasons:
    ///
    /// 1. FlowSnapshotData's loop helpers (ConvertRawToReadable, ConvertReadableToPng, ConvertReadableToRaw,
    ///    ConvertCompressedToReadable, Release, ReleaseRaw, ReleaseReadable) all iterate `i &lt; 11` while the
    ///    class holds twelve textures, so they silently skip CurrentParticleDataF. In the release paths that
    ///    leaks a pooled RenderTexture back into CwRenderTextureManager on every call, which over a long
    ///    batch will starve the live simulation. Everything here indexes the public per-texture fields
    ///    directly and covers all twelve slots.
    ///
    /// 2. Capturing a subset of textures requires per-slot control, which the loop helpers do not offer.
    ///
    /// Nothing in the FLOW plugin is modified -- FlowSnapshotData is only used through its public API.</summary>
    public static class ParexSnapshotBridge
    {
        /// <summary>Copies the whole simulation state into raw (GPU-side) form. This is a set of blits and
        /// does not stall the pipeline; the CPU readback happens later, per texture, in Serialize.</summary>
        public static void CaptureRaw(FlowSnapshotData data, FlowSimulation simulation)
        {
            if (data != null && simulation != null)
            {
                data.SimulationToRaw(simulation);
            }
        }

        /// <summary>Reads one texture back to the CPU and returns its raw bytes, or null when that slot is
        /// not present (for example the particle slots when particles are disabled).</summary>
        public static byte[] Serialize(FlowSnapshotData data, ParexTexture texture, out RenderTextureFormat format, out Vector2Int size)
        {
            format = RenderTextureFormat.ARGBFloat;
            size   = Vector2Int.zero;

            var slot = Get(data, texture);

            if (slot == null || slot.RawData == null)
            {
                return null;
            }

            slot.ConvertRawToReadable();
            slot.ConvertReadableToSerializable();

            if (slot.SerializableData == null || slot.SerializableData.Length == 0)
            {
                return null;
            }

            format = slot.SerializableFormat;
            size   = slot.SerializableSize;

            return slot.SerializableData;
        }

        /// <summary>Stages one texture's bytes back into raw (GPU-side) form, ready for ApplyToSimulation.</summary>
        public static void Restore(FlowSnapshotData data, ParexTexture texture, byte[] bytes, RenderTextureFormat format, Vector2Int size)
        {
            if (data == null || bytes == null || bytes.Length == 0)
            {
                return;
            }

            var slot = GetOrCreate(data, texture);

            slot.SerializableData   = bytes;
            slot.SerializableFormat = format;
            slot.SerializableSize   = size;

            slot.ConvertSerializableToReadable();
            slot.ConvertReadableToRaw();
        }

        /// <summary>Writes every staged raw texture back into the simulation. Slots that were not staged
        /// have a null RawData and are skipped by FlowSnapshotData, so a partial restore is safe.</summary>
        public static void ApplyToSimulation(FlowSnapshotData data, FlowSimulation simulation)
        {
            if (data != null && simulation != null)
            {
                data.RawToSimulation(simulation);
            }
        }

        /// <summary>Releases both the readable and raw copies of all twelve textures.
        /// Use this instead of FlowSnapshotData.Release, which skips slot 11 and leaks its pooled
        /// RenderTexture.</summary>
        public static void ReleaseAll(FlowSnapshotData data)
        {
            if (data == null)
            {
                return;
            }

            for (var i = 0; i < ParexCheckpointFormat.TextureCount; i++)
            {
                var slot = Get(data, (ParexTexture)i);

                if (slot != null)
                {
                    slot.ReleaseAll();
                }
            }
        }

        /// <summary>Releases the CPU-side Texture2D copies of all twelve textures while leaving the raw GPU
        /// copies intact. Worth calling after each capture so readback scratch does not accumulate.</summary>
        public static void ReleaseReadable(FlowSnapshotData data)
        {
            if (data == null)
            {
                return;
            }

            for (var i = 0; i < ParexCheckpointFormat.TextureCount; i++)
            {
                var slot = Get(data, (ParexTexture)i);

                if (slot != null)
                {
                    slot.ReleaseReadable();
                }
            }
        }

        /// <summary>Returns the TextureData for a slot, or null when it has not been populated.</summary>
        public static FlowSnapshotData.TextureData Get(FlowSnapshotData data, ParexTexture texture)
        {
            if (data == null)
            {
                return null;
            }

            switch (texture)
            {
                case ParexTexture.FlowA:     return data.CurrentFlowDataA;
                case ParexTexture.FlowB:     return data.CurrentFlowDataB;
                case ParexTexture.FlowC:     return data.CurrentFlowDataC;
                case ParexTexture.FlowD:     return data.CurrentFlowDataD;
                case ParexTexture.FlowE:     return data.CurrentFlowDataE;
                case ParexTexture.FlowF:     return data.CurrentFlowDataF;
                case ParexTexture.ParticleA: return data.CurrentParticleDataA;
                case ParexTexture.ParticleB: return data.CurrentParticleDataB;
                case ParexTexture.ParticleC: return data.CurrentParticleDataC;
                case ParexTexture.ParticleD: return data.CurrentParticleDataD;
                case ParexTexture.ParticleE: return data.CurrentParticleDataE;
                case ParexTexture.ParticleF: return data.CurrentParticleDataF;
            }

            return null;
        }

        public static FlowSnapshotData.TextureData GetOrCreate(FlowSnapshotData data, ParexTexture texture)
        {
            var existing = Get(data, texture);

            if (existing != null)
            {
                return existing;
            }

            var created = new FlowSnapshotData.TextureData();

            Set(data, texture, created);

            return created;
        }

        private static void Set(FlowSnapshotData data, ParexTexture texture, FlowSnapshotData.TextureData value)
        {
            if (data == null)
            {
                return;
            }

            switch (texture)
            {
                case ParexTexture.FlowA:     data.CurrentFlowDataA     = value; break;
                case ParexTexture.FlowB:     data.CurrentFlowDataB     = value; break;
                case ParexTexture.FlowC:     data.CurrentFlowDataC     = value; break;
                case ParexTexture.FlowD:     data.CurrentFlowDataD     = value; break;
                case ParexTexture.FlowE:     data.CurrentFlowDataE     = value; break;
                case ParexTexture.FlowF:     data.CurrentFlowDataF     = value; break;
                case ParexTexture.ParticleA: data.CurrentParticleDataA = value; break;
                case ParexTexture.ParticleB: data.CurrentParticleDataB = value; break;
                case ParexTexture.ParticleC: data.CurrentParticleDataC = value; break;
                case ParexTexture.ParticleD: data.CurrentParticleDataD = value; break;
                case ParexTexture.ParticleE: data.CurrentParticleDataE = value; break;
                case ParexTexture.ParticleF: data.CurrentParticleDataF = value; break;
            }
        }
    }
}

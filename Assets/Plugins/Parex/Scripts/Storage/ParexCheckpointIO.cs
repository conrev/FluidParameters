using System;
using System.IO;
using System.IO.Compression;

namespace Parex
{
    /// <summary>Shared byte-level helpers for the checkpoint container.
    /// Deflate is used purely as a lossless size reduction -- decoding always reproduces the original
    /// GetRawTextureData() bytes exactly, and a blob is stored uncompressed whenever compression fails to
    /// make it smaller.</summary>
    internal static class ParexCheckpointIO
    {
        public static byte[] Compress(byte[] data)
        {
            using (var buffer = new MemoryStream())
            {
                using (var deflate = new DeflateStream(buffer, CompressionLevel.Optimal, true))
                {
                    deflate.Write(data, 0, data.Length);
                }

                return buffer.ToArray();
            }
        }

        public static byte[] Decompress(byte[] data, int rawLength)
        {
            var result = new byte[rawLength];

            using (var buffer = new MemoryStream(data, false))
            using (var deflate = new DeflateStream(buffer, CompressionMode.Decompress))
            {
                var offset = 0;

                while (offset < rawLength)
                {
                    var read = deflate.Read(result, offset, rawLength - offset);

                    if (read <= 0)
                    {
                        throw new InvalidDataException(
                            $"Parex: checkpoint blob decoded to {offset} bytes but {rawLength} were expected.");
                    }

                    offset += read;
                }
            }

            return result;
        }

        public static byte[] Decode(byte[] stored, int rawLength, ParexCompression compression)
        {
            switch (compression)
            {
                case ParexCompression.None:
                {
                    if (stored.Length != rawLength)
                    {
                        throw new InvalidDataException(
                            $"Parex: uncompressed blob is {stored.Length} bytes but {rawLength} were expected.");
                    }

                    return stored;
                }

                case ParexCompression.Deflate: return Decompress(stored, rawLength);
            }

            throw new InvalidDataException($"Parex: unknown compression mode {compression}.");
        }

        public static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b))
            {
                return true;
            }

            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }

            for (var i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        public static void WriteStringArray(BinaryWriter writer, string[] values)
        {
            if (values == null)
            {
                writer.Write(0);

                return;
            }

            writer.Write(values.Length);

            for (var i = 0; i < values.Length; i++)
            {
                writer.Write(values[i] ?? string.Empty);
            }
        }

        public static string[] ReadStringArray(BinaryReader reader)
        {
            var count  = reader.ReadInt32();
            var values = new string[count];

            for (var i = 0; i < count; i++)
            {
                values[i] = reader.ReadString();
            }

            return values;
        }

        public static void WriteFloatArray(BinaryWriter writer, float[] values)
        {
            if (values == null)
            {
                writer.Write(0);

                return;
            }

            writer.Write(values.Length);

            for (var i = 0; i < values.Length; i++)
            {
                writer.Write(values[i]);
            }
        }

        public static float[] ReadFloatArray(BinaryReader reader)
        {
            var count  = reader.ReadInt32();
            var values = new float[count];

            for (var i = 0; i < count; i++)
            {
                values[i] = reader.ReadSingle();
            }

            return values;
        }

        public static void WriteHeader(BinaryWriter writer, ParexRunHeader header)
        {
            writer.Write(header.RunName ?? string.Empty);
            writer.Write(header.GridWidth);
            writer.Write(header.GridHeight);
            writer.Write(header.ColumnSeparation.x);
            writer.Write(header.ColumnSeparation.y);
            writer.Write(header.ColumnSeparation.z);
            writer.Write(header.FixedStepDelta);
            writer.Write(header.TotalSimulatedDuration);
            writer.Write(header.WarmupDuration);

            WriteStringArray(writer, header.ParameterNames);
            WriteFloatArray(writer, header.ParameterValues);

            writer.Write(header.TextureMask);
        }

        public static ParexRunHeader ReadHeader(BinaryReader reader)
        {
            var header = new ParexRunHeader();

            header.RunName          = reader.ReadString();
            header.GridWidth        = reader.ReadInt32();
            header.GridHeight       = reader.ReadInt32();
            header.ColumnSeparation = new UnityEngine.Vector3(
                reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            header.FixedStepDelta         = reader.ReadSingle();
            header.TotalSimulatedDuration = reader.ReadSingle();
            header.WarmupDuration         = reader.ReadSingle();
            header.ParameterNames         = ReadStringArray(reader);
            header.ParameterValues        = ReadFloatArray(reader);
            header.TextureMask            = reader.ReadInt32();

            return header;
        }
    }
}

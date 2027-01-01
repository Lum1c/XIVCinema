// SPDX-License-Identifier: GPL-3.0-only
// Adapted 2026-12-30 for XIVCinema (single textured, depth-tested screen).
// Source: https://github.com/SAD777A/PrismStage/blob/ef8797ad3e8127931c44056158826d95076924ec/src/PrismStage.Core/AvfxBinaryWriter.cs
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace XIVCinema.Core;

/// <summary>
/// Clean-room binary writer/reader for FFXIV AVFX chunk format:
/// 4-byte reversed ASCII tag (right-padded with 0x00) + int32 payload length + payload + 0..3 zero alignment bytes.
/// </summary>
internal static class AvfxBinaryWriter
{
    public static byte[] Encode(Action<BinaryWriter> writeAction)
    {
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);
        writeAction(writer);
        writer.Flush();
        return ms.ToArray();
    }

    public static void WriteTag(BinaryWriter writer, string tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length > 4)
            throw new ArgumentException($"AVFX tag must be 1..4 ASCII chars, got '{tag}'.", nameof(tag));

        Span<byte> buf = stackalloc byte[4];
        buf.Clear();
        for (int i = 0; i < tag.Length; i++)
        {
            char ch = tag[tag.Length - 1 - i];
            if (ch > 0x7F)
                throw new ArgumentException($"AVFX tag must be ASCII: '{tag}'.", nameof(tag));
            buf[i] = (byte)ch;
        }
        writer.Write(buf);
    }

    public static void WriteChunk(BinaryWriter writer, string tag, ReadOnlySpan<byte> payload)
    {
        WriteTag(writer, tag);
        writer.Write(payload.Length);
        writer.Write(payload);
        int pad = ComputePadding(payload.Length);
        for (int i = 0; i < pad; i++)
            writer.Write((byte)0);
    }

    public static void WriteInt(BinaryWriter writer, string tag, int value)
    {
        WriteTag(writer, tag);
        writer.Write(4);
        writer.Write(value);
    }

    public static void WriteFloat(BinaryWriter writer, string tag, float value)
    {
        WriteTag(writer, tag);
        writer.Write(4);
        writer.Write(value);
    }

    public static void WriteNested(BinaryWriter writer, string tag, Action<BinaryWriter> writeChildren)
    {
        byte[] payload = Encode(writeChildren);
        WriteChunk(writer, tag, payload);
    }

    public static void WriteHalf(BinaryWriter writer, float value)
    {
        Half half = (Half)value;
        writer.Write(BitConverter.HalfToUInt16Bits(half));
    }

    public static byte EncodeSignedNormalComponent(float value)
    {
        if (!float.IsFinite(value)) return 128;
        int encoded = (int)MathF.Round(Math.Clamp(value, -1f, 1f) * 127f) + 128;
        return (byte)Math.Clamp(encoded, 0, 255);
    }

    public static void WriteVertex(BinaryWriter writer, in MeshVertex vertex)
    {
        // Position: 4 x IEEE binary16 (8 bytes)
        WriteHalf(writer, vertex.Position.X);
        WriteHalf(writer, vertex.Position.Y);
        WriteHalf(writer, vertex.Position.Z);
        WriteHalf(writer, 1f);

        // Normal: 4 x uint8 offset-128 (4 bytes)
        writer.Write(EncodeSignedNormalComponent(vertex.Normal.X));
        writer.Write(EncodeSignedNormalComponent(vertex.Normal.Y));
        writer.Write(EncodeSignedNormalComponent(vertex.Normal.Z));
        writer.Write((byte)128);

        // Tangent: 4 x uint8 offset-128 (4 bytes)
        writer.Write(EncodeSignedNormalComponent(vertex.Tangent.X));
        writer.Write(EncodeSignedNormalComponent(vertex.Tangent.Y));
        writer.Write(EncodeSignedNormalComponent(vertex.Tangent.Z));
        writer.Write((byte)128);

        // Vertex Color RGBA: white (4 bytes)
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);

        // UV1..UV4: 4 x Half2 (16 bytes; total = 36 bytes/vertex)
        // Mirror native game AVFX Modl vertices by populating all 4 UV slots with primary UV.
        for (int i = 0; i < 4; i++)
        {
            WriteHalf(writer, vertex.Uv.X);
            WriteHalf(writer, vertex.Uv.Y);
        }
    }

    public static int ComputePadding(int length)
    {
        int rem = length & 3;
        return rem == 0 ? 0 : 4 - rem;
    }

    public readonly record struct ChunkEntry(string Tag, int PayloadLength, byte[] Payload);

    /// <summary>
    /// Reads sequential AVFX chunks from a byte span for verification and unit testing.
    /// </summary>
    public static List<ChunkEntry> ReadChunks(ReadOnlySpan<byte> data)
    {
        var result = new List<ChunkEntry>();
        int pos = 0;
        while (pos < data.Length)
        {
            if (pos + 8 > data.Length)
                throw new InvalidDataException($"Truncated AVFX chunk header at offset {pos}.");

            string tag = DecodeTag(data.Slice(pos, 4));
            int len = BitConverter.ToInt32(data.Slice(pos + 4, 4));
            pos += 8;

            if (len < 0 || len > data.Length - pos)
                throw new InvalidDataException($"Invalid AVFX chunk length {len} for '{tag}' at offset {pos - 8}.");

            byte[] payload = data.Slice(pos, len).ToArray();
            pos += len;

            int pad = ComputePadding(len);
            if (pad > data.Length - pos)
                throw new InvalidDataException($"Truncated AVFX padding ({pad} bytes) for '{tag}'.");
            pos += pad;

            result.Add(new ChunkEntry(tag, len, payload));
        }

        return result;
    }

    public static string DecodeTag(ReadOnlySpan<byte> fourBytes)
    {
        Span<char> chars = stackalloc char[4];
        int count = 0;
        for (int i = 3; i >= 0; i--)
        {
            byte b = fourBytes[i];
            if (b != 0)
                chars[count++] = (char)b;
        }
        return new string(chars.Slice(0, count));
    }
}

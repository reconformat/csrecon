// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Runtime.InteropServices;

namespace ReconFormat.Msgpack;

/// <summary>
/// Big-endian loads and stores, by hand: netstandard2.0 has no
/// BinaryPrimitives (D13). Callers check bounds first.
/// </summary>
internal static class BigEndian
{
    public static ushort ReadUInt16(byte[] b, int i) => (ushort)((b[i] << 8) | b[i + 1]);

    public static uint ReadUInt32(byte[] b, int i) =>
        ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];

    public static ulong ReadUInt64(byte[] b, int i) =>
        ((ulong)ReadUInt32(b, i) << 32) | ReadUInt32(b, i + 4);

    public static double ReadDouble(byte[] b, int i) => BitConverter.Int64BitsToDouble((long)ReadUInt64(b, i));

    public static float ReadSingle(byte[] b, int i) => new FloatBits { Bits = ReadUInt32(b, i) }.Value;

    public static void WriteUInt16(byte[] b, int i, ushort v)
    {
        b[i] = (byte)(v >> 8);
        b[i + 1] = (byte)v;
    }

    public static void WriteUInt32(byte[] b, int i, uint v)
    {
        b[i] = (byte)(v >> 24);
        b[i + 1] = (byte)(v >> 16);
        b[i + 2] = (byte)(v >> 8);
        b[i + 3] = (byte)v;
    }

    public static void WriteUInt64(byte[] b, int i, ulong v)
    {
        WriteUInt32(b, i, (uint)(v >> 32));
        WriteUInt32(b, i + 4, (uint)v);
    }

    public static void WriteDouble(byte[] b, int i, double v) => WriteUInt64(b, i, (ulong)BitConverter.DoubleToInt64Bits(v));

    public static void WriteSingle(byte[] b, int i, float v) => WriteUInt32(b, i, new FloatBits { Value = v }.Bits);

    /// <summary>
    /// Reinterprets a float's bits: netstandard2.0 has no
    /// BitConverter.SingleToInt32Bits. Same width, so byte order does not matter.
    /// </summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct FloatBits
    {
        [FieldOffset(0)] public uint Bits;
        [FieldOffset(0)] public float Value;
    }
}

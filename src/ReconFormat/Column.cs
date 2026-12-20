// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>How a decoded column holds its values.</summary>
internal enum ColumnKind
{
    /// <summary>All float 64: <see cref="Column.Doubles"/>.</summary>
    Float64,

    /// <summary>All float 32, widened: <see cref="Column.Doubles"/>; values box back to <see cref="float"/>.</summary>
    Float32,

    /// <summary>Anything else: <see cref="Column.Values"/>.</summary>
    Values,
}

/// <summary>
/// One variable's values as decoded, before any transform. Shared by every
/// variable that refers to it (aliases, cached reads): never changed, and
/// copied before it is handed out.
/// </summary>
internal sealed class Column
{
    private Column(ColumnKind kind, double[]? doubles, object?[]? values)
    {
        Kind = kind;
        Doubles = doubles;
        Values = values;
    }

    public ColumnKind Kind { get; }

    public double[]? Doubles { get; }

    public object?[]? Values { get; }

    public int Count => Doubles?.Length ?? Values!.Length;

    /// <summary>Roughly how many bytes the column holds, for the cache.</summary>
    public long Size => Doubles != null ? 8L * Doubles.Length : 24L * Values!.Length;

    public static Column FromDoubles(double[] doubles, bool float32) =>
        new(float32 ? ColumnKind.Float32 : ColumnKind.Float64, doubles, null);

    public static Column FromValues(object?[] values) => new(ColumnKind.Values, null, values);

    /// <summary>
    /// Decodes a msgpack array: in one pass when every element is a float of one
    /// width, else value by value. The array must fill the bytes exactly.
    /// </summary>
    public static Column Decode(byte[] bytes, int count, string what)
    {
        var reader = new MsgpackReader(bytes, 0, count);
        Column column;
        if (reader.IsAtEnd) throw new ReconTruncatedException(what + ": its block is empty");
        if (reader.TryReadFloat64Array(out double[] d))
        {
            column = FromDoubles(d, false);
        }
        else if (reader.TryReadFloat32Array(out float[] f))
        {
            var widened = new double[f.Length];
            for (int i = 0; i < f.Length; i++) widened[i] = f[i];
            column = FromDoubles(widened, true);
        }
        else if (reader.TryReadArrayHeader(out int n))
        {
            var values = new object?[n];
            for (int i = 0; i < n; i++) values[i] = reader.Read();
            column = FromValues(values);
        }
        else
        {
            throw new ReconFormatException(what + ": its block is not a msgpack array (CLARIFICATIONS.md 5.3.4)");
        }
        if (!reader.IsAtEnd) throw new ReconFormatException(what + ": bytes follow the array in its block");
        return column;
    }

    /// <summary>
    /// Reassembles a shuffled column (CLARIFICATIONS.md 7.7): an array header,
    /// then the byte planes of n float 64 (<c>CB</c>) or float 32 (<c>CA</c>) records.
    /// </summary>
    public static Column Unshuffle(byte[] b, int count, string what)
    {
        int n, head;
        byte first = count > 0 ? b[0] : (byte)0;
        if (first >= 0x90 && first <= 0x9f)
        {
            n = first & 0x0f;
            head = 1;
        }
        else if (first == 0xdc && count >= 3)
        {
            n = BigEndian.ReadUInt16(b, 1);
            head = 3;
        }
        else if (first == 0xdd && count >= 5)
        {
            uint u = BigEndian.ReadUInt32(b, 1);
            if (u > int.MaxValue) throw NotShuffled(what);
            n = (int)u;
            head = 5;
        }
        else
        {
            throw new ReconFormatException(what + ": its shuffled block does not start with a msgpack array header (CLARIFICATIONS.md 7.7)");
        }
        int body = count - head;
        if (n == 0)
        {
            if (body != 0) throw new ReconFormatException(what + ": bytes follow an empty shuffled column (CLARIFICATIONS.md 7.7)");
            return FromDoubles(Array.Empty<double>(), false);
        }
        int size;
        if ((long)n * 9 == body) size = 9;
        else if ((long)n * 5 == body) size = 5;
        else throw NotShuffled(what);
        byte marker = size == 9 ? (byte)0xcb : (byte)0xca;
        for (int k = head; k < head + n; k++)
        {
            if (b[k] != marker) throw NotShuffled(what);
        }
        var result = new double[n];
        if (size == 9)
        {
            for (int k = 0; k < n; k++)
            {
                ulong bits = 0;
                for (int p = 1; p < 9; p++) bits = (bits << 8) | b[head + (p * n) + k];
                result[k] = BitConverter.Int64BitsToDouble((long)bits);
            }
        }
        else
        {
            var record = new byte[4];
            for (int k = 0; k < n; k++)
            {
                for (int p = 1; p < 5; p++) record[p - 1] = b[head + (p * n) + k];
                result[k] = BigEndian.ReadSingle(record, 0);
            }
        }
        return FromDoubles(result, size == 5);
    }

    private static ReconFormatException NotShuffled(string what) =>
        new(what + ": its shuffled block is not a column of floats of one width (CLARIFICATIONS.md 7.7)");

    /// <summary>The values, transformed, as doubles: integers converted, nil as NaN.</summary>
    /// <exception cref="ReconFormatException">A value is not a number or nil.</exception>
    public double[] ToDoubles(Transform? transform, string what)
    {
        if (Doubles != null)
        {
            var copy = (double[])Doubles.Clone();
            transform?.ApplyInPlace(copy);
            return copy;
        }
        object?[] values = Values!;
        var result = new double[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            object? v = transform is null ? values[i] : transform.Apply(values[i]);
            result[i] = v switch
            {
                double x => x,
                float x => x,
                long x => x,
                ulong x => x,
                null => double.NaN,
                _ => throw new ReconFormatException(what + " holds " + Describe.TypeOf(v) + " values, which are not numbers"),
            };
        }
        return result;
    }

    /// <summary>The values, transformed, as the caller's own array.</summary>
    public object?[] ToValues(Transform? transform)
    {
        int n = Count;
        var result = new object?[n];
        if (Doubles != null)
        {
            double[] d = Doubles;
            if (Kind == ColumnKind.Float32)
            {
                for (int i = 0; i < n; i++) result[i] = Transform.Apply(transform, (float)d[i]);
            }
            else if (transform is null)
            {
                for (int i = 0; i < n; i++) result[i] = d[i];
            }
            else
            {
                for (int i = 0; i < n; i++) result[i] = transform.Apply(d[i]);
            }
            return result;
        }
        object?[] values = Values!;
        for (int i = 0; i < n; i++) result[i] = Transform.Apply(transform, Describe.Copy(values[i]));
        return result;
    }
}

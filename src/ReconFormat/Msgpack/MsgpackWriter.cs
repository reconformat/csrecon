// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ReconFormat.Msgpack;

/// <summary>
/// Writes msgpack values into a growing buffer.
/// </summary>
/// <remarks>
/// Integers use the smallest format that holds their value (as Python's
/// msgpack does); <see cref="double"/> is always float 64 and
/// <see cref="float"/> always float 32, so a column of doubles stays doubles
/// whatever its values (CLARIFICATIONS.md 2.2.2). Strings use the shortest str
/// format, str 8 included (2.1.3), and must be valid UTF-16 (an unpaired
/// surrogate has no UTF-8 form and is refused).
/// </remarks>
public sealed class MsgpackWriter
{
    /// <summary>How deeply <see cref="WriteValue(object)"/> follows nested collections before refusing (a cycle, most likely).</summary>
    public const int MaxDepth = 256;

    private byte[] _buffer;
    private int _length;

    /// <summary>Creates a writer.</summary>
    public MsgpackWriter(int capacity = 256)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new byte[Math.Max(capacity, 16)];
    }

    /// <summary>The number of bytes written.</summary>
    public int Length => _length;

    /// <summary>A copy of the bytes written.</summary>
    public byte[] ToArray()
    {
        var b = new byte[_length];
        Buffer.BlockCopy(_buffer, 0, b, 0, _length);
        return b;
    }

    /// <summary>Writes the bytes written so far to a stream.</summary>
    public void WriteTo(Stream stream)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        stream.Write(_buffer, 0, _length);
    }

    /// <summary>Forgets everything written, keeping the buffer.</summary>
    public void Clear() => _length = 0;

    /// <summary>Writes nil.</summary>
    public void WriteNil() => Put(0xc0);

    /// <summary>Writes a boolean.</summary>
    public void Write(bool value) => Put(value ? (byte)0xc3 : (byte)0xc2);

    /// <summary>Writes an integer in the smallest format that holds it.</summary>
    public void Write(long value)
    {
        if (value >= 0)
        {
            Write((ulong)value);
        }
        else if (value >= -32)
        {
            Put((byte)(sbyte)value);
        }
        else if (value >= sbyte.MinValue)
        {
            int at = Reserve(2);
            _buffer[at] = 0xd0;
            _buffer[at + 1] = (byte)(sbyte)value;
        }
        else if (value >= short.MinValue)
        {
            int at = Reserve(3);
            _buffer[at] = 0xd1;
            BigEndian.WriteUInt16(_buffer, at + 1, (ushort)(short)value);
        }
        else if (value >= int.MinValue)
        {
            int at = Reserve(5);
            _buffer[at] = 0xd2;
            BigEndian.WriteUInt32(_buffer, at + 1, (uint)(int)value);
        }
        else
        {
            int at = Reserve(9);
            _buffer[at] = 0xd3;
            BigEndian.WriteUInt64(_buffer, at + 1, (ulong)value);
        }
    }

    /// <summary>Writes an unsigned integer in the smallest format that holds it.</summary>
    public void Write(ulong value)
    {
        if (value <= 0x7f)
        {
            Put((byte)value);
        }
        else if (value <= byte.MaxValue)
        {
            int at = Reserve(2);
            _buffer[at] = 0xcc;
            _buffer[at + 1] = (byte)value;
        }
        else if (value <= ushort.MaxValue)
        {
            int at = Reserve(3);
            _buffer[at] = 0xcd;
            BigEndian.WriteUInt16(_buffer, at + 1, (ushort)value);
        }
        else if (value <= uint.MaxValue)
        {
            int at = Reserve(5);
            _buffer[at] = 0xce;
            BigEndian.WriteUInt32(_buffer, at + 1, (uint)value);
        }
        else
        {
            WriteUInt64Full(value);
        }
    }

    /// <summary>
    /// Writes an unsigned integer always as uint 64 (9 bytes), whatever its
    /// value: for meld offsets rewritten in place (CLARIFICATIONS.md 6.1).
    /// </summary>
    public void WriteUInt64Full(ulong value)
    {
        int at = Reserve(9);
        _buffer[at] = 0xcf;
        BigEndian.WriteUInt64(_buffer, at + 1, value);
    }

    /// <summary>Writes a float 32.</summary>
    public void Write(float value)
    {
        int at = Reserve(5);
        _buffer[at] = 0xca;
        BigEndian.WriteSingle(_buffer, at + 1, value);
    }

    /// <summary>Writes a float 64.</summary>
    public void Write(double value)
    {
        int at = Reserve(9);
        _buffer[at] = 0xcb;
        BigEndian.WriteDouble(_buffer, at + 1, value);
    }

    /// <summary>Writes a string as str, in the shortest format.</summary>
    /// <exception cref="ArgumentException">The string has an unpaired surrogate.</exception>
    public void Write(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        int n;
        try
        {
            n = Utf8.ByteCount(value);
        }
        catch (EncoderFallbackException e)
        {
            throw new ArgumentException("The string has an unpaired surrogate, which UTF-8 cannot encode", nameof(value), e);
        }
        WriteStringHeader(n);
        int at = Reserve(n);
        Utf8.Encode(value, _buffer, at);
    }

    /// <summary>Writes a str header for <paramref name="byteCount"/> bytes of UTF-8 that the caller writes next.</summary>
    public void WriteStringHeader(int byteCount)
    {
        if (byteCount < 0) throw new ArgumentOutOfRangeException(nameof(byteCount));
        if (byteCount <= 31) Put((byte)(0xa0 | byteCount));
        else if (byteCount <= byte.MaxValue) { int at = Reserve(2); _buffer[at] = 0xd9; _buffer[at + 1] = (byte)byteCount; }
        else if (byteCount <= ushort.MaxValue) { int at = Reserve(3); _buffer[at] = 0xda; BigEndian.WriteUInt16(_buffer, at + 1, (ushort)byteCount); }
        else { int at = Reserve(5); _buffer[at] = 0xdb; BigEndian.WriteUInt32(_buffer, at + 1, (uint)byteCount); }
    }

    /// <summary>Writes bytes as bin.</summary>
    public void WriteBinary(byte[] value) => WriteBinary(value ?? throw new ArgumentNullException(nameof(value)), 0, value.Length);

    /// <summary>Writes part of an array as bin.</summary>
    public void WriteBinary(byte[] value, int offset, int count)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (offset < 0 || offset > value.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 0 || count > value.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        if (count <= byte.MaxValue) { int h = Reserve(2); _buffer[h] = 0xc4; _buffer[h + 1] = (byte)count; }
        else if (count <= ushort.MaxValue) { int h = Reserve(3); _buffer[h] = 0xc5; BigEndian.WriteUInt16(_buffer, h + 1, (ushort)count); }
        else { int h = Reserve(5); _buffer[h] = 0xc6; BigEndian.WriteUInt32(_buffer, h + 1, (uint)count); }
        WriteRaw(value, offset, count);
    }

    /// <summary>Writes an ext value.</summary>
    public void WriteExt(MsgpackExt value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        int n = value.Data.Length;
        byte marker = n switch { 1 => 0xd4, 2 => 0xd5, 4 => 0xd6, 8 => 0xd7, 16 => 0xd8, _ => 0 };
        if (marker != 0) Put(marker);
        else if (n <= byte.MaxValue) { int h = Reserve(2); _buffer[h] = 0xc7; _buffer[h + 1] = (byte)n; }
        else if (n <= ushort.MaxValue) { int h = Reserve(3); _buffer[h] = 0xc8; BigEndian.WriteUInt16(_buffer, h + 1, (ushort)n); }
        else { int h = Reserve(5); _buffer[h] = 0xc9; BigEndian.WriteUInt32(_buffer, h + 1, (uint)n); }
        Put((byte)value.Type);
        WriteRaw(value.Data, 0, n);
    }

    /// <summary>Writes an array header; the caller writes that many values next.</summary>
    public void WriteArrayHeader(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count <= 15) Put((byte)(0x90 | count));
        else if (count <= ushort.MaxValue) { int at = Reserve(3); _buffer[at] = 0xdc; BigEndian.WriteUInt16(_buffer, at + 1, (ushort)count); }
        else { int at = Reserve(5); _buffer[at] = 0xdd; BigEndian.WriteUInt32(_buffer, at + 1, (uint)count); }
    }

    /// <summary>Writes a map header; the caller writes that many key/value pairs next.</summary>
    public void WriteMapHeader(int count)
    {
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count <= 15) Put((byte)(0x80 | count));
        else if (count <= ushort.MaxValue) { int at = Reserve(3); _buffer[at] = 0xde; BigEndian.WriteUInt16(_buffer, at + 1, (ushort)count); }
        else { int at = Reserve(5); _buffer[at] = 0xdf; BigEndian.WriteUInt32(_buffer, at + 1, (uint)count); }
    }

    /// <summary>Writes an array of float 64s in one pass.</summary>
    public void WriteFloat64Array(double[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        WriteArrayHeader(values.Length);
        int at = Reserve(checked(values.Length * 9));
        byte[] b = _buffer;
        foreach (double v in values)
        {
            b[at] = 0xcb;
            BigEndian.WriteDouble(b, at + 1, v);
            at += 9;
        }
    }

    /// <summary>Writes an array of float 32s in one pass.</summary>
    public void WriteFloat32Array(float[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        WriteArrayHeader(values.Length);
        int at = Reserve(checked(values.Length * 5));
        byte[] b = _buffer;
        foreach (float v in values)
        {
            b[at] = 0xca;
            BigEndian.WriteSingle(b, at + 1, v);
            at += 5;
        }
    }

    /// <summary>Copies bytes in as they are (already encoded msgpack, or a str's UTF-8).</summary>
    public void WriteRaw(byte[] bytes, int offset, int count)
    {
        if (bytes is null) throw new ArgumentNullException(nameof(bytes));
        if (offset < 0 || offset > bytes.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 0 || count > bytes.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        int at = Reserve(count);
        Buffer.BlockCopy(bytes, offset, _buffer, at, count);
    }

    /// <summary>
    /// Writes any value this library decodes, and the common .NET types:
    /// null; <see cref="bool"/>; every integer type; <see cref="float"/> and
    /// <see cref="double"/>; <see cref="string"/>; <see cref="T:byte[]"/> (bin);
    /// <see cref="MsgpackExt"/>; <see cref="ReconMap"/> and any
    /// <see cref="IDictionary"/> or <see cref="IEnumerable{T}"/> of key/value pairs
    /// with string keys (maps, in their enumeration order); any other
    /// <see cref="IEnumerable"/> (arrays; double[] and float[] in one pass).
    /// </summary>
    /// <exception cref="ArgumentException">A value of another type (char, decimal, ...), or nesting deeper than <see cref="MaxDepth"/>.</exception>
    public void WriteValue(object? value) => WriteValue(value, 0);

    private void WriteValue(object? value, int depth)
    {
        switch (value)
        {
            case null: WriteNil(); return;
            case bool b: Write(b); return;
            case long l: Write(l); return;
            case int i: Write((long)i); return;
            case short s: Write((long)s); return;
            case sbyte sb: Write((long)sb); return;
            case ulong ul: Write(ul); return;
            case uint ui: Write((ulong)ui); return;
            case ushort us: Write((ulong)us); return;
            case byte by: Write((ulong)by); return;
            case double d: Write(d); return;
            case float f: Write(f); return;
            case string str: Write(str); return;
            case byte[] bin: WriteBinary(bin); return;
            case double[] da: WriteFloat64Array(da); return;
            case float[] fa: WriteFloat32Array(fa); return;
            case MsgpackExt ext:
                if (RefuseExt) throw new ArgumentException("recon values may not be msgpack ext (CLARIFICATIONS.md 2.3.1)", nameof(value));
                WriteExt(ext);
                return;
        }
        if (depth >= MaxDepth) throw new ArgumentException("Values nested more than " + MaxDepth + " deep (a cycle?)", nameof(value));
        switch (value)
        {
            case ReconMap map:
                WriteMapHeader(map.Count);
                foreach (var kv in map)
                {
                    WriteValue(kv.Key, depth + 1);
                    WriteValue(kv.Value, depth + 1);
                }
                return;
            case IDictionary dict:
                WriteMapHeader(dict.Count);
                foreach (DictionaryEntry kv in dict)
                {
                    WriteValue(kv.Key, depth + 1);
                    WriteValue(kv.Value, depth + 1);
                }
                return;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                {
                    var list = new List<KeyValuePair<string, object?>>(pairs);
                    WriteMapHeader(list.Count);
                    foreach (var kv in list)
                    {
                        Write(kv.Key);
                        WriteValue(kv.Value, depth + 1);
                    }
                    return;
                }
            case ICollection coll:
                WriteArrayHeader(coll.Count);
                foreach (object? x in coll) WriteValue(x, depth + 1);
                return;
            case IEnumerable seq:
                {
                    var list = new List<object?>();
                    foreach (object? x in seq) list.Add(x);
                    WriteArrayHeader(list.Count);
                    foreach (object? x in list) WriteValue(x, depth + 1);
                    return;
                }
            default:
                throw new ArgumentException("Cannot write a value of type " + value.GetType().FullName + " as msgpack", nameof(value));
        }
    }

    /// <summary>Whether <see cref="WriteValue(object)"/> refuses ext values, as recon's writers do (2.3.1).</summary>
    internal bool RefuseExt { get; set; }

    /// <summary>The buffer itself (valid up to <see cref="Length"/>).</summary>
    internal byte[] GetBuffer() => _buffer;

    /// <summary>Forgets everything written after the first <paramref name="length"/> bytes.</summary>
    internal void Truncate(int length)
    {
        if (length < 0 || length > _length) throw new ArgumentOutOfRangeException(nameof(length));
        _length = length;
    }

    /// <summary>Overwrites 4 bytes already written with a big-endian unsigned 32-bit integer.</summary>
    internal void PatchUInt32(int at, uint value)
    {
        if (at < 0 || at > _length - 4) throw new ArgumentOutOfRangeException(nameof(at));
        BigEndian.WriteUInt32(_buffer, at, value);
    }

    /// <summary>
    /// Writes an array of float 64s shuffled (CLARIFICATIONS.md 7.7): the array
    /// header, then the first byte of every record (all CB), then the second
    /// byte of every record, and so on.
    /// </summary>
    internal void WriteFloat64ArrayShuffled(double[] values)
    {
        WriteArrayHeader(values.Length);
        int n = values.Length;
        int at = Reserve(checked(n * 9));
        byte[] b = _buffer;
        for (int k = 0; k < n; k++) b[at + k] = 0xcb;
        var record = new byte[8];
        for (int k = 0; k < n; k++)
        {
            BigEndian.WriteDouble(record, 0, values[k]);
            for (int p = 0; p < 8; p++) b[at + ((p + 1) * n) + k] = record[p];
        }
    }

    /// <summary>Writes an array of float 32s shuffled (7.7): records of CA and 4 bytes, split into planes.</summary>
    internal void WriteFloat32ArrayShuffled(float[] values)
    {
        WriteArrayHeader(values.Length);
        int n = values.Length;
        int at = Reserve(checked(n * 5));
        byte[] b = _buffer;
        for (int k = 0; k < n; k++) b[at + k] = 0xca;
        var record = new byte[4];
        for (int k = 0; k < n; k++)
        {
            BigEndian.WriteSingle(record, 0, values[k]);
            for (int p = 0; p < 4; p++) b[at + ((p + 1) * n) + k] = record[p];
        }
    }

    private void Put(byte b)
    {
        int at = Reserve(1);
        _buffer[at] = b;
    }

    /// <summary>Makes room for n more bytes and returns where they start.</summary>
    private int Reserve(int n)
    {
        int at = _length;
        long need = (long)at + n;
        if (need > _buffer.Length)
        {
            if (need > int.MaxValue - 64) throw new InvalidOperationException("msgpack output larger than 2 GiB");
            long size = Math.Max(need, Math.Min((long)_buffer.Length * 2, int.MaxValue - 64));
            var b = new byte[size];
            Buffer.BlockCopy(_buffer, 0, b, 0, _length);
            _buffer = b;
        }
        _length = at + n;
        return at;
    }
}

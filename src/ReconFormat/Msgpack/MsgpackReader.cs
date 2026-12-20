// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;

namespace ReconFormat.Msgpack;

/// <summary>
/// Reads msgpack values one after another from a range of a byte array.
/// </summary>
/// <remarks>
/// <para>Values decode to plain .NET objects:</para>
/// <list type="bullet">
/// <item>nil: <c>null</c>; booleans: <see cref="bool"/>;</item>
/// <item>integers of every format: <see cref="long"/>, or <see cref="ulong"/> only
/// above <see cref="long.MaxValue"/>, so the full 64-bit ranges are exact
/// (CLARIFICATIONS.md 2.2.3);</item>
/// <item>float 32: <see cref="float"/>; float 64: <see cref="double"/> (kept distinct, 2.2.1);</item>
/// <item>str (every format, and the legacy raw type): <see cref="string"/>, with
/// invalid UTF-8 replaced by U+FFFD (2.1.4);</item>
/// <item>bin: <see cref="T:byte[]"/> (a copy); array: <see cref="T:object[]"/>;
/// map: <see cref="ReconMap"/>; ext: <see cref="MsgpackExt"/> (opaque).</item>
/// </list>
/// <para>Every length is checked against the bytes left before anything is
/// allocated, so corrupt data cannot ask for a huge array, and nesting deeper
/// than <see cref="MaxDepth"/> is refused. Malformed data throws
/// <see cref="ReconFormatException"/>; data that ends inside a value throws
/// <see cref="ReconTruncatedException"/>. After an exception the position is
/// unspecified.</para>
/// </remarks>
public sealed class MsgpackReader
{
    /// <summary>The default <see cref="MaxDepth"/>.</summary>
    public const int DefaultMaxDepth = 256;

    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _end;
    private int _pos;

    /// <summary>Reads the whole array.</summary>
    public MsgpackReader(byte[] data) : this(data, 0, data?.Length ?? 0) { }

    /// <summary>Reads <paramref name="count"/> bytes of an array from <paramref name="offset"/>.</summary>
    public MsgpackReader(byte[] data, int offset, int count)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        _data = data;
        _start = offset;
        _end = offset + count;
        _pos = offset;
    }

    /// <summary>
    /// The position of the next byte to read, relative to the start of the
    /// range being read.
    /// </summary>
    public int Position
    {
        get => _pos - _start;
        set
        {
            if (value < 0 || value > _end - _start) throw new ArgumentOutOfRangeException(nameof(value));
            _pos = _start + value;
        }
    }

    /// <summary>The number of bytes not yet read.</summary>
    public int Remaining => _end - _pos;

    /// <summary>Whether every byte has been read.</summary>
    public bool IsAtEnd => _pos >= _end;

    /// <summary>How deeply arrays and maps may nest. Defaults to <see cref="DefaultMaxDepth"/>.</summary>
    public int MaxDepth { get; set; } = DefaultMaxDepth;

    /// <summary>The type of the next value, without reading it.</summary>
    public MsgpackType PeekType()
    {
        byte b = Peek();
        if (b <= 0x7f || b >= 0xe0) return MsgpackType.Integer;
        if (b <= 0x8f) return MsgpackType.Map;
        if (b <= 0x9f) return MsgpackType.Array;
        if (b <= 0xbf) return MsgpackType.String;
        switch (b)
        {
            case 0xc0: return MsgpackType.Nil;
            case 0xc2:
            case 0xc3: return MsgpackType.Boolean;
            case 0xc4:
            case 0xc5:
            case 0xc6: return MsgpackType.Binary;
            case 0xca: return MsgpackType.Float32;
            case 0xcb: return MsgpackType.Float64;
            case 0xd9:
            case 0xda:
            case 0xdb: return MsgpackType.String;
            case 0xdc:
            case 0xdd: return MsgpackType.Array;
            case 0xde:
            case 0xdf: return MsgpackType.Map;
            case 0xc1: throw Error("the reserved msgpack byte 0xc1", _pos);
            default:
                if (b >= 0xcc && b <= 0xd3) return MsgpackType.Integer;
                return MsgpackType.Extension;
        }
    }

    /// <summary>Reads the next value.</summary>
    public object? Read() => Read(0);

    private object? Read(int depth)
    {
        int at = _pos;
        byte b = Byte();
        if (b <= 0x7f) return (long)b;
        if (b >= 0xe0) return (long)(sbyte)b;
        if (b <= 0x8f) return ReadMap(b & 0x0f, depth);
        if (b <= 0x9f) return ReadArray(b & 0x0f, depth);
        if (b <= 0xbf) return ReadString(b & 0x1f);
        switch (b)
        {
            case 0xc0: return null;
            case 0xc2: return false;
            case 0xc3: return true;
            case 0xc4: return ReadBinary(Byte());
            case 0xc5: return ReadBinary(UInt16());
            case 0xc6: return ReadBinary(Length32());
            case 0xc7: return ReadExt(Byte());
            case 0xc8: return ReadExt(UInt16());
            case 0xc9: return ReadExt(Length32());
            case 0xca: return BigEndian.ReadSingle(_data, Advance(4));
            case 0xcb: return BigEndian.ReadDouble(_data, Advance(8));
            case 0xcc: return (long)Byte();
            case 0xcd: return (long)UInt16();
            case 0xce: return (long)BigEndian.ReadUInt32(_data, Advance(4));
            case 0xcf:
                {
                    ulong u = BigEndian.ReadUInt64(_data, Advance(8));
                    return u <= long.MaxValue ? (long)u : u;
                }
            case 0xd0: return (long)(sbyte)Byte();
            case 0xd1: return (long)(short)UInt16();
            case 0xd2: return (long)(int)BigEndian.ReadUInt32(_data, Advance(4));
            case 0xd3: return (long)BigEndian.ReadUInt64(_data, Advance(8));
            case 0xd4: return ReadExt(1);
            case 0xd5: return ReadExt(2);
            case 0xd6: return ReadExt(4);
            case 0xd7: return ReadExt(8);
            case 0xd8: return ReadExt(16);
            case 0xd9: return ReadString(Byte());
            case 0xda: return ReadString(UInt16());
            case 0xdb: return ReadString(Length32());
            case 0xdc: return ReadArray(UInt16(), depth);
            case 0xdd: return ReadArray(Length32(), depth);
            case 0xde: return ReadMap(UInt16(), depth);
            case 0xdf: return ReadMap(Length32(), depth);
            default: throw Error("the reserved msgpack byte 0xc1", at);
        }
    }

    /// <summary>
    /// Reads the next value if it is nil. Returns false, leaving it unread, otherwise.
    /// </summary>
    public bool TryReadNil()
    {
        if (Peek() != 0xc0) return false;
        _pos++;
        return true;
    }

    /// <summary>
    /// Reads an array header. Returns false, leaving the value unread, if the
    /// next value is not an array.
    /// </summary>
    public bool TryReadArrayHeader(out int count)
    {
        int at = _pos;
        byte b = Peek();
        if (b >= 0x90 && b <= 0x9f) { _pos++; count = b & 0x0f; }
        else if (b == 0xdc) { _pos++; count = UInt16(); }
        else if (b == 0xdd) { _pos++; count = Length32(); }
        else { count = 0; return false; }
        if (count > Remaining) { _pos = at; throw Truncated(); }
        return true;
    }

    /// <summary>
    /// Reads a map header. Returns false, leaving the value unread, if the next
    /// value is not a map.
    /// </summary>
    public bool TryReadMapHeader(out int count)
    {
        int at = _pos;
        byte b = Peek();
        if (b >= 0x80 && b <= 0x8f) { _pos++; count = b & 0x0f; }
        else if (b == 0xde) { _pos++; count = UInt16(); }
        else if (b == 0xdf) { _pos++; count = Length32(); }
        else { count = 0; return false; }
        if (count > Remaining / 2) { _pos = at; throw Truncated(); }
        return true;
    }

    /// <summary>
    /// Reads the next value if it is a string. Returns false, leaving it unread, otherwise.
    /// </summary>
    public bool TryReadString(out string value)
    {
        byte b = Peek();
        int n;
        if (b >= 0xa0 && b <= 0xbf) { _pos++; n = b & 0x1f; }
        else if (b == 0xd9) { _pos++; n = Byte(); }
        else if (b == 0xda) { _pos++; n = UInt16(); }
        else if (b == 0xdb) { _pos++; n = Length32(); }
        else { value = string.Empty; return false; }
        value = ReadString(n);
        return true;
    }

    /// <summary>
    /// Reads the next value, without boxing it, if it is a float 64. Returns
    /// false, leaving it unread, otherwise.
    /// </summary>
    public bool TryReadFloat64(out double value)
    {
        if (_pos < _end && _data[_pos] == 0xcb && _end - _pos >= 9)
        {
            value = BigEndian.ReadDouble(_data, _pos + 1);
            _pos += 9;
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>
    /// Reads the next value, without boxing it, if it is a float 32. Returns
    /// false, leaving it unread, otherwise.
    /// </summary>
    public bool TryReadFloat32(out float value)
    {
        if (_pos < _end && _data[_pos] == 0xca && _end - _pos >= 5)
        {
            value = BigEndian.ReadSingle(_data, _pos + 1);
            _pos += 5;
            return true;
        }
        value = 0;
        return false;
    }

    /// <summary>
    /// The fast path for a column of doubles: reads the next value if it is an
    /// array whose elements are all float 64, in one pass. Returns false,
    /// leaving the value unread, for anything else.
    /// </summary>
    public bool TryReadFloat64Array(out double[] values)
    {
        int at = _pos;
        values = Array.Empty<double>();
        if (!TryPeekArray(out int n, out int head)) return false;
        if ((long)n * 9 > _end - at - head) return false;
        var result = new double[n];
        byte[] d = _data;
        int p = at + head;
        for (int i = 0; i < n; i++, p += 9)
        {
            if (d[p] != 0xcb) return false;
            result[i] = BigEndian.ReadDouble(d, p + 1);
        }
        _pos = p;
        values = result;
        return true;
    }

    /// <summary>
    /// Reads the next value if it is an array whose elements are all float 32,
    /// in one pass. Returns false, leaving the value unread, for anything else.
    /// </summary>
    public bool TryReadFloat32Array(out float[] values)
    {
        int at = _pos;
        values = Array.Empty<float>();
        if (!TryPeekArray(out int n, out int head)) return false;
        if ((long)n * 5 > _end - at - head) return false;
        var result = new float[n];
        byte[] d = _data;
        int p = at + head;
        for (int i = 0; i < n; i++, p += 5)
        {
            if (d[p] != 0xca) return false;
            result[i] = BigEndian.ReadSingle(d, p + 1);
        }
        _pos = p;
        values = result;
        return true;
    }

    /// <summary>
    /// Reads the next value if it is an array of numbers that a double holds
    /// exactly: floats of either width and integers within ±2^53, in any mix
    /// of formats. Returns false, leaving the value unread, for anything else
    /// (nil, booleans and larger integers included).
    /// </summary>
    public bool TryReadNumberArray(out double[] values)
    {
        int at = _pos;
        values = Array.Empty<double>();
        if (!TryPeekArray(out int n, out int head)) return false;
        if (n > _end - at - head) return false;
        var result = new double[n];
        _pos = at + head;
        for (int i = 0; i < n; i++)
        {
            if (!TryReadExactDouble(out result[i]))
            {
                _pos = at;
                return false;
            }
        }
        values = result;
        return true;
    }

    private const long MaxExact = 1L << 53;

    private bool TryReadExactDouble(out double value)
    {
        value = 0;
        if (_pos >= _end) return false;
        byte b = _data[_pos];
        if (b <= 0x7f) { _pos++; value = b; return true; }
        if (b >= 0xe0) { _pos++; value = (sbyte)b; return true; }
        int left = _end - _pos - 1;
        switch (b)
        {
            case 0xca: if (left < 4) return false; value = BigEndian.ReadSingle(_data, _pos + 1); _pos += 5; return true;
            case 0xcb: if (left < 8) return false; value = BigEndian.ReadDouble(_data, _pos + 1); _pos += 9; return true;
            case 0xcc: if (left < 1) return false; value = _data[_pos + 1]; _pos += 2; return true;
            case 0xcd: if (left < 2) return false; value = BigEndian.ReadUInt16(_data, _pos + 1); _pos += 3; return true;
            case 0xce: if (left < 4) return false; value = BigEndian.ReadUInt32(_data, _pos + 1); _pos += 5; return true;
            case 0xd0: if (left < 1) return false; value = (sbyte)_data[_pos + 1]; _pos += 2; return true;
            case 0xd1: if (left < 2) return false; value = (short)BigEndian.ReadUInt16(_data, _pos + 1); _pos += 3; return true;
            case 0xd2: if (left < 4) return false; value = (int)BigEndian.ReadUInt32(_data, _pos + 1); _pos += 5; return true;
            case 0xcf:
                {
                    if (left < 8) return false;
                    ulong u = BigEndian.ReadUInt64(_data, _pos + 1);
                    if (u > MaxExact) return false;
                    value = u;
                    _pos += 9;
                    return true;
                }
            case 0xd3:
                {
                    if (left < 8) return false;
                    long l = (long)BigEndian.ReadUInt64(_data, _pos + 1);
                    if (l > MaxExact || l < -MaxExact) return false;
                    value = l;
                    _pos += 9;
                    return true;
                }
            default:
                return false;
        }
    }

    /// <summary>Skips the next value without decoding it (iteratively: any depth).</summary>
    public void Skip()
    {
        long pending = 1;
        while (pending > 0)
        {
            pending--;
            int at = _pos;
            byte b = Byte();
            if (b <= 0x7f || b >= 0xe0) continue;
            if (b <= 0x8f) { pending += 2 * (b & 0x0f); }
            else if (b <= 0x9f) { pending += b & 0x0f; }
            else if (b <= 0xbf) { Advance(b & 0x1f); }
            else
            {
                switch (b)
                {
                    case 0xc0:
                    case 0xc2:
                    case 0xc3: break;
                    case 0xc4:
                    case 0xd9: Advance(Byte()); break;
                    case 0xc5:
                    case 0xda: Advance(UInt16()); break;
                    case 0xc6:
                    case 0xdb: Advance(Length32()); break;
                    case 0xc7: { int n = Byte(); Advance(1 + n); break; }
                    case 0xc8: { int n = UInt16(); Advance(1 + n); break; }
                    case 0xc9: { int n = Length32(); Advance(1); Advance(n); break; }
                    case 0xcc:
                    case 0xd0: Advance(1); break;
                    case 0xcd:
                    case 0xd1: Advance(2); break;
                    case 0xca:
                    case 0xce:
                    case 0xd2: Advance(4); break;
                    case 0xcb:
                    case 0xcf:
                    case 0xd3: Advance(8); break;
                    case 0xd4: Advance(2); break;
                    case 0xd5: Advance(3); break;
                    case 0xd6: Advance(5); break;
                    case 0xd7: Advance(9); break;
                    case 0xd8: Advance(17); break;
                    case 0xdc: pending += UInt16(); break;
                    case 0xdd: pending += Length32(); break;
                    case 0xde: pending += 2L * UInt16(); break;
                    case 0xdf: pending += 2L * Length32(); break;
                    default: throw Error("the reserved msgpack byte 0xc1", at);
                }
            }
            // Each pending value takes at least one byte
            if (pending > Remaining) throw Truncated();
        }
    }

    private bool TryPeekArray(out int count, out int head)
    {
        count = 0;
        head = 0;
        if (_pos >= _end) return false;
        byte b = _data[_pos];
        int left = _end - _pos - 1;
        if (b >= 0x90 && b <= 0x9f) { count = b & 0x0f; head = 1; return true; }
        if (b == 0xdc && left >= 2) { count = BigEndian.ReadUInt16(_data, _pos + 1); head = 3; return true; }
        if (b == 0xdd && left >= 4)
        {
            uint n = BigEndian.ReadUInt32(_data, _pos + 1);
            if (n > int.MaxValue) return false;
            count = (int)n;
            head = 5;
            return true;
        }
        return false;
    }

    private object?[] ReadArray(int n, int depth)
    {
        if (n > Remaining) throw Truncated(); // each element takes at least one byte
        if (depth >= MaxDepth) throw Error("arrays and maps nested more than " + MaxDepth + " deep", _pos);
        var a = n == 0 ? Array.Empty<object?>() : new object?[n];
        for (int i = 0; i < n; i++) a[i] = Read(depth + 1);
        return a;
    }

    private ReconMap ReadMap(int n, int depth)
    {
        if (n > Remaining / 2) throw Truncated(); // each entry takes at least two bytes
        if (depth >= MaxDepth) throw Error("arrays and maps nested more than " + MaxDepth + " deep", _pos);
        var m = new ReconMap(n);
        for (int i = 0; i < n; i++)
        {
            object? key = Read(depth + 1);
            object? value = Read(depth + 1);
            m.Set(key, value);
        }
        return m;
    }

    private string ReadString(int n) => Utf8.Decode(_data, Advance(n), n);

    private byte[] ReadBinary(int n)
    {
        int at = Advance(n);
        var b = new byte[n];
        Buffer.BlockCopy(_data, at, b, 0, n);
        return b;
    }

    private MsgpackExt ReadExt(int n)
    {
        sbyte type = (sbyte)Byte();
        return new MsgpackExt(type, ReadBinary(n));
    }

    private byte Peek()
    {
        if (_pos >= _end) throw Truncated();
        return _data[_pos];
    }

    private byte Byte()
    {
        if (_pos >= _end) throw Truncated();
        return _data[_pos++];
    }

    private ushort UInt16() => BigEndian.ReadUInt16(_data, Advance(2));

    /// <summary>A 32-bit length, which must fit in the bytes left (so in an int).</summary>
    private int Length32()
    {
        uint n = BigEndian.ReadUInt32(_data, Advance(4));
        if (n > (uint)Remaining) throw Truncated();
        return (int)n;
    }

    /// <summary>Moves past n bytes and returns where they start.</summary>
    private int Advance(int n)
    {
        int at = _pos;
        if (n > _end - at) throw Truncated();
        _pos = at + n;
        return at;
    }

    private ReconTruncatedException Truncated() =>
        new("The msgpack data ends early (at byte " + (_pos - _start) + ")");

    private ReconFormatException Error(string what, int at) =>
        new("Found " + what + " at byte " + (at - _start));
}

/// <summary>The type of a msgpack value, as <see cref="MsgpackReader.PeekType"/> sees it.</summary>
public enum MsgpackType
{
    /// <summary>nil.</summary>
    Nil,
    /// <summary>true or false.</summary>
    Boolean,
    /// <summary>An integer of any format.</summary>
    Integer,
    /// <summary>float 32.</summary>
    Float32,
    /// <summary>float 64.</summary>
    Float64,
    /// <summary>str (or the legacy raw type).</summary>
    String,
    /// <summary>bin.</summary>
    Binary,
    /// <summary>An array.</summary>
    Array,
    /// <summary>A map.</summary>
    Map,
    /// <summary>An ext value.</summary>
    Extension,
}

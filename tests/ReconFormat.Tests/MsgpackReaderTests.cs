// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Linq;
using ReconFormat.Msgpack;
using Xunit;

namespace ReconFormat.Tests;

public class MsgpackReaderTests
{
    private static object? D(string hex) => MsgpackCodec.Decode(Hex.Bytes(hex));

    [Theory]
    [InlineData("00", 0L)]
    [InlineData("7f", 127L)]
    [InlineData("ff", -1L)]
    [InlineData("e0", -32L)]
    [InlineData("cc80", 128L)]
    [InlineData("ccff", 255L)]
    [InlineData("cd0100", 256L)]
    [InlineData("cdffff", 65535L)]
    [InlineData("ce00010000", 65536L)]
    [InlineData("ceffffffff", 4294967295L)]
    [InlineData("cf0000000100000000", 4294967296L)]
    [InlineData("cf7fffffffffffffff", long.MaxValue)]
    [InlineData("d080", -128L)]
    [InlineData("d07f", 127L)]
    [InlineData("d18000", -32768L)]
    [InlineData("d280000000", -2147483648L)]
    [InlineData("d38000000000000000", long.MinValue)]
    [InlineData("d3ffffffffffffffff", -1L)]
    public void IntegersDecodeToLong(string hex, long expected)
    {
        object? v = D(hex);
        Assert.IsType<long>(v);
        Assert.Equal(expected, (long)v!);
    }

    [Theory]
    [InlineData("cf8000000000000000", 9223372036854775808UL)]
    [InlineData("cfffffffffffffffff", ulong.MaxValue)]
    public void Uint64AboveLongMaxIsExactUlong(string hex, ulong expected)
    {
        object? v = D(hex);
        Assert.IsType<ulong>(v);
        Assert.Equal(expected, (ulong)v!);
    }

    [Fact]
    public void FloatWidthsStayDistinct()
    {
        Assert.Equal(1.5f, Assert.IsType<float>(D("ca3fc00000")));
        Assert.Equal(1.5, Assert.IsType<double>(D("cb3ff8000000000000")));
        Assert.Equal(0.1f, Assert.IsType<float>(D("ca3dcccccd")));
        Assert.Equal(0.1, Assert.IsType<double>(D("cb3fb999999999999a")));
        Assert.True(double.IsNaN((double)D("cb7ff8000000000000")!));
        Assert.Equal(double.NegativeInfinity, D("cbfff0000000000000"));
        Assert.True(BitConverter.DoubleToInt64Bits((double)D("cb8000000000000000")!) < 0); // -0.0
    }

    [Fact]
    public void NilAndBooleans()
    {
        Assert.Null(D("c0"));
        Assert.Equal(false, D("c2"));
        Assert.Equal(true, D("c3"));
    }

    [Fact]
    public void EveryStringFormat()
    {
        Assert.Equal("", D("a0"));
        Assert.Equal("abc", D("a3616263"));
        // str 8 (0xd9): what msgpack-c 0.5.6 could not read (CLARIFICATIONS.md 2.1.3)
        Assert.Equal("abc", D("d903616263"));
        Assert.Equal("abc", D("da0003616263"));
        Assert.Equal("abc", D("db00000003616263"));
        string s40 = new string('x', 40);
        Assert.Equal(s40, D("d928" + Hex.Of(Hex.Repeat(0x78, 40))));
        Assert.Equal("é€😀", D("a9" + "c3a9" + "e282ac" + "f09f9880"));
    }

    [Theory]
    // Expected strings computed with Python: bytes.decode("utf-8", "replace")
    [InlineData("ff", "�")]
    [InlineData("80", "�")]
    [InlineData("c080", "��")]
    [InlineData("c1bf", "��")]
    [InlineData("c2", "�")]
    [InlineData("c241", "�A")]
    [InlineData("e08080", "���")]
    [InlineData("e0a0", "�")]
    [InlineData("e0a041", "�A")]
    [InlineData("eda080", "���")]
    [InlineData("ed9fbf", "퟿")]
    [InlineData("f0808080", "����")]
    [InlineData("f09080", "�")]
    [InlineData("f0908041", "�A")]
    [InlineData("f4908080", "����")]
    [InlineData("f48fbfbf", "\U0010ffff")]
    [InlineData("f5808080", "����")]
    [InlineData("61e282ac62e282", "a€b�")]
    [InlineData("e282e282ac", "�€")]
    [InlineData("636166e9", "caf�")]
    [InlineData("f888808080", "�����")]
    [InlineData("61f18080e180c262806380bf64", "a���b�c��d")]
    public void InvalidUtf8IsReplacedAsPythonDoes(string utf8, string expected)
    {
        byte[] bytes = Hex.Bytes(utf8);
        byte[] packed = Hex.Concat(new byte[] { 0xd9, (byte)bytes.Length }, bytes);
        Assert.Equal(expected, MsgpackCodec.Decode(packed));
    }

    [Fact]
    public void BinaryIsACopy()
    {
        byte[] data = Hex.Bytes("c403010203");
        var b = Assert.IsType<byte[]>(MsgpackCodec.Decode(data));
        Assert.Equal(new byte[] { 1, 2, 3 }, b);
        data[2] = 99;
        Assert.Equal(1, b[0]);
        Assert.Equal(new byte[] { 1, 2 }, D("c500020102"));
        Assert.Equal(new byte[] { 1 }, D("c60000000101"));
        Assert.Empty((byte[])D("c400")!);
    }

    [Theory]
    [InlineData("d40501", 5, "01")]
    [InlineData("d5ff0102", -1, "0102")]
    [InlineData("d60101020304", 1, "01020304")]
    [InlineData("d7020102030405060708", 2, "0102030405060708")]
    [InlineData("d80300000000000000000000000000000000", 3, "00000000000000000000000000000000")]
    [InlineData("c703040a0b0c", 4, "0a0b0c")]
    [InlineData("c8000206aabb", 6, "aabb")]
    [InlineData("c90000000107ee", 7, "ee")]
    [InlineData("c70009", 9, "")]
    [InlineData("c7030a010203", 10, "010203")]
    public void ExtIsKeptOpaque(string hex, int type, string data)
    {
        var ext = Assert.IsType<MsgpackExt>(D(hex));
        Assert.Equal((sbyte)type, ext.Type);
        Assert.Equal(data, Hex.Of(ext.Data));
        Assert.Equal(ext, MsgpackCodec.Decode(MsgpackCodec.Encode(ext)));
    }

    [Fact]
    public void ExtUsesTheSmallestFormat()
    {
        Assert.Equal("d407ee", Hex.Of(MsgpackCodec.Encode(new MsgpackExt(7, new byte[] { 0xee }))));
        Assert.Equal("c7030a010203", Hex.Of(MsgpackCodec.Encode(new MsgpackExt(10, new byte[] { 1, 2, 3 }))));
        Assert.StartsWith("c8010001", Hex.Of(MsgpackCodec.Encode(new MsgpackExt(1, new byte[256]))));
        Assert.StartsWith("c90001000001", Hex.Of(MsgpackCodec.Encode(new MsgpackExt(1, new byte[65536]))));
    }

    [Fact]
    public void ReservedByteIsRefused()
    {
        var e = Assert.Throws<ReconFormatException>(() => D("c1"));
        Assert.IsNotType<ReconTruncatedException>(e);
        Assert.Throws<ReconFormatException>(() => D("92 01 c1"));
        Assert.Throws<ReconFormatException>(() => new MsgpackReader(Hex.Bytes("91c1")).Skip());
    }

    [Fact]
    public void ArraysAndMapsNest()
    {
        var a = Assert.IsType<object?[]>(D("93 01 a1 78 92 c0 c3"));
        Assert.Equal(3, a.Length);
        Assert.Equal(1L, a[0]);
        Assert.Equal("x", a[1]);
        var inner = Assert.IsType<object?[]>(a[2]);
        Assert.Null(inner[0]);
        Assert.Equal(true, inner[1]);

        var m = Assert.IsType<ReconMap>(D("82 a1 62 01 a1 61 92 02 03"));
        Assert.Equal(new object?[] { "b", "a" }, m.Keys.ToArray()); // file order
        Assert.Equal(1L, m["b"]);
        Assert.Equal(2, ((object?[])m["a"]!).Length);
        Assert.Empty(Assert.IsType<object?[]>(D("dc0000")));
        Assert.Equal(0, Assert.IsType<ReconMap>(D("de0000")).Count);
        Assert.Single(Assert.IsType<object?[]>(D("dd0000000101")));
        Assert.Single(Assert.IsType<ReconMap>(D("df000000010102")));
    }

    [Fact]
    public void RepeatedKeysKeepFirstPositionAndLastValue()
    {
        // {"a": 1, "b": 2, "a": 3} reads as Python's dict: {"a": 3, "b": 2}
        var m = Assert.IsType<ReconMap>(D("83 a161 01 a162 02 a161 03"));
        Assert.Equal(2, m.Count);
        Assert.Equal(new object?[] { "a", "b" }, m.Keys.ToArray());
        Assert.Equal(3L, m["a"]);
    }

    [Fact]
    public void NonStringKeysAreKeptAndComparedAsPythonDoes()
    {
        // {1: "x", 1.0: "y", true: "z", nil: 0, [1, 2]: 5, "1": 6}: 1, 1.0 and true are one key
        var m = Assert.IsType<ReconMap>(D("86 01 a178 cb3ff0000000000000 a179 c3 a17a c0 00 920102 05 a131 06"));
        Assert.Equal(4, m.Count);
        Assert.Equal(1L, m.Keys[0]);
        Assert.Equal("z", m[1L]);
        Assert.Equal("z", m[1.0]);
        Assert.Equal("z", m[true]);
        Assert.Equal(0L, m[null]);
        Assert.Equal(5L, m[new object?[] { 1L, 2L }]);
        Assert.Equal(6L, m["1"]);
        Assert.False(m.ContainsKey(2L));
        Assert.Throws<System.Collections.Generic.KeyNotFoundException>(() => m["missing"]);
    }

    [Fact]
    public void LargeMapsUseAnIndex()
    {
        var w = new MsgpackWriter();
        w.WriteMapHeader(100);
        for (int i = 0; i < 100; i++)
        {
            w.Write("k" + i);
            w.Write((long)i);
        }
        w.Write("k5"); // not part of the map
        var r = new MsgpackReader(w.ToArray());
        var m = Assert.IsType<ReconMap>(r.Read());
        Assert.Equal(100, m.Count);
        Assert.Equal(57L, m["k57"]);
        m.Set("k3", "x");
        Assert.Equal("k3", m.Keys[3]);
        Assert.Equal("x", m["k3"]);
        m.Set(1.5, "y");
        Assert.Equal("y", m[1.5f]);
        Assert.Equal("k5", r.Read());
    }

    [Theory]
    [InlineData("")]
    [InlineData("cd01")]
    [InlineData("cb3ff00000")]
    [InlineData("a3 6162")]
    [InlineData("d9")]
    [InlineData("d905 61")]
    [InlineData("c405 01")]
    [InlineData("92 01")]
    [InlineData("82 a161 01")]
    [InlineData("d6 01 0102")]
    // Lengths far beyond the data: refused before anything is allocated
    [InlineData("dbffffffff 61")]
    [InlineData("c6ffffffff 61")]
    [InlineData("ddffffffff 01")]
    [InlineData("dfffffffff 0101")]
    [InlineData("dc ffff 01")]
    [InlineData("c9ffffffff01 00")]
    public void TruncatedDataIsRefused(string hex)
    {
        Assert.Throws<ReconTruncatedException>(() => D(hex));
        Assert.Throws<ReconTruncatedException>(() => new MsgpackReader(Hex.Bytes(hex)).Skip());
    }

    [Fact]
    public void TrailingBytesAreRefusedByDecode()
    {
        var e = Assert.Throws<ReconFormatException>(() => D("01 02"));
        Assert.Contains("1 bytes follow", e.Message);
        var r = new MsgpackReader(Hex.Bytes("01 02"));
        Assert.Equal(1L, r.Read());
        Assert.Equal(2L, r.Read());
        Assert.True(r.IsAtEnd);
    }

    [Fact]
    public void ReadsARangeOfAnArray()
    {
        byte[] data = Hex.Bytes("ff ff 92 01 02 ff");
        Assert.Equal(2, ((object?[])MsgpackCodec.Decode(data, 2, 3)!).Length);
        var r = new MsgpackReader(data, 2, 3);
        Assert.Equal(0, r.Position);
        r.Read();
        Assert.Equal(3, r.Position);
        Assert.True(r.IsAtEnd);
        Assert.Throws<ReconTruncatedException>(() => r.Read()); // does not read past the range
        Assert.Throws<ArgumentOutOfRangeException>(() => new MsgpackReader(data, 4, 3));
    }

    [Fact]
    public void NestingDeeperThanTheLimitIsRefused()
    {
        byte[] deep = Hex.Concat(Hex.Repeat(0x91, 300), new byte[] { 0x01 });
        var e = Assert.Throws<ReconFormatException>(() => MsgpackCodec.Decode(deep));
        Assert.Contains("nested", e.Message);
        var r = new MsgpackReader(deep) { MaxDepth = 400 };
        Assert.IsType<object?[]>(r.Read());
        byte[] ok = Hex.Concat(Hex.Repeat(0x91, MsgpackReader.DefaultMaxDepth), new byte[] { 0x01 });
        Assert.IsType<object?[]>(MsgpackCodec.Decode(ok));
        byte[] maps = Hex.Concat(Enumerable.Repeat(new byte[] { 0x81, 0x01 }, 300).SelectMany(x => x).ToArray(), new byte[] { 0x01 });
        Assert.Throws<ReconFormatException>(() => MsgpackCodec.Decode(maps));
    }

    [Fact]
    public void SkipHandlesAnyDepthAndEveryType()
    {
        byte[] deep = Hex.Concat(Hex.Repeat(0x91, 100000), new byte[] { 0x01, 0x2a });
        var r = new MsgpackReader(deep);
        r.Skip();
        Assert.Equal(42L, r.Read());

        string all = "c0 c2 c3 05 e0 cc01 cd0102 ce01020304 cf0102030405060708 d001 d10102 d201020304 d30102030405060708"
            + " ca00000000 cb0000000000000000 a161 d90161 da000161 db0000000161 c40101 c5000101 c600000001 01"
            + " d40101 d5010101 d601 01020304 d701 0102030405060708 d801 00000000000000000000000000000000"
            + " c70101 01 c8000101 01 c90000000101 01 92 01 02 dc0001 01 dd00000001 01 81 01 02 de0001 01 02 df00000001 01 02";
        byte[] bytes = Hex.Concat(Hex.Bytes(all), new byte[] { 0x2a });
        var count = new MsgpackReader(bytes);
        int values = 0;
        while (count.Remaining > 1) { count.Skip(); values++; }
        Assert.Equal(42L, count.Read());
        // The same values decode, one by one, to the same positions
        var check = new MsgpackReader(bytes);
        for (int i = 0; i < values; i++) check.Read();
        Assert.Equal(42L, check.Read());
    }

    [Fact]
    public void PeekTypeDoesNotMove()
    {
        var r = new MsgpackReader(Hex.Bytes("c0 c3 01 ca00000000 cb0000000000000000 a0 c400 90 80 d40101 d1ffff"));
        var expected = new[]
        {
            MsgpackType.Nil, MsgpackType.Boolean, MsgpackType.Integer, MsgpackType.Float32, MsgpackType.Float64,
            MsgpackType.String, MsgpackType.Binary, MsgpackType.Array, MsgpackType.Map, MsgpackType.Extension, MsgpackType.Integer,
        };
        foreach (var t in expected)
        {
            int at = r.Position;
            Assert.Equal(t, r.PeekType());
            Assert.Equal(at, r.Position);
            r.Skip();
        }
        Assert.Throws<ReconFormatException>(() => new MsgpackReader(new byte[] { 0xc1 }).PeekType());
    }

    [Fact]
    public void HeadersAndStringsCanBeReadPieceByPiece()
    {
        var r = new MsgpackReader(Hex.Bytes("82 a4 74 61 62 73 c0 a1 78 93 01 02 03"));
        Assert.False(r.TryReadArrayHeader(out _));
        Assert.True(r.TryReadMapHeader(out int n));
        Assert.Equal(2, n);
        Assert.True(r.TryReadString(out string key));
        Assert.Equal("tabs", key);
        Assert.False(r.TryReadString(out _));
        Assert.True(r.TryReadNil());
        Assert.True(r.TryReadString(out _));
        Assert.False(r.TryReadNil());
        Assert.False(r.TryReadMapHeader(out _));
        Assert.True(r.TryReadArrayHeader(out int m));
        Assert.Equal(3, m);
        Assert.Throws<ReconTruncatedException>(() => new MsgpackReader(Hex.Bytes("dd0000000a01")).TryReadArrayHeader(out _));
        Assert.Throws<ReconTruncatedException>(() => new MsgpackReader(Hex.Bytes("de000a0101")).TryReadMapHeader(out _));
    }

    [Fact]
    public void Float64ArrayFastPath()
    {
        var values = new[] { 0.0, -1.5, Math.PI, double.MaxValue, double.Epsilon, double.NaN, -0.0 };
        var w = new MsgpackWriter();
        w.WriteFloat64Array(values);
        w.Write(7L);
        var r = new MsgpackReader(w.ToArray());
        Assert.True(r.TryReadFloat64Array(out double[] got));
        Assert.Equal(values.Select(BitConverter.DoubleToInt64Bits), got.Select(BitConverter.DoubleToInt64Bits));
        Assert.Equal(7L, r.Read());

        // dc and dd headers too
        var big = Enumerable.Range(0, 70000).Select(i => i * 0.5).ToArray();
        Assert.True(new MsgpackReader(MsgpackCodec.Encode(big)).TryReadFloat64Array(out double[] gotBig));
        Assert.Equal(big, gotBig);
        Assert.True(new MsgpackReader(Hex.Bytes("90")).TryReadFloat64Array(out double[] empty));
        Assert.Empty(empty);
    }

    [Theory]
    [InlineData("92 cb3ff0000000000000 01")]               // an integer
    [InlineData("92 cb3ff0000000000000 ca3f800000")]       // float 32
    [InlineData("92 cb3ff0000000000000 c0")]               // nil
    [InlineData("92 cb3ff0000000000000 cb3ff00000")]       // cut short
    [InlineData("01")]                                     // not an array
    [InlineData("")]
    public void Float64ArrayFastPathLeavesAnythingElseUnread(string hex)
    {
        var r = new MsgpackReader(Hex.Bytes(hex));
        Assert.False(r.TryReadFloat64Array(out double[] got));
        Assert.Empty(got);
        Assert.Equal(0, r.Position);
    }

    [Fact]
    public void Float32ArrayFastPath()
    {
        var values = new[] { 1.5f, -0.25f, float.MaxValue };
        var r = new MsgpackReader(MsgpackCodec.Encode(values));
        Assert.True(r.TryReadFloat32Array(out float[] got));
        Assert.Equal(values, got);
        var mixed = new MsgpackReader(Hex.Bytes("92 ca3f800000 cb3ff0000000000000"));
        Assert.False(mixed.TryReadFloat32Array(out _));
        Assert.Equal(0, mixed.Position);
    }

    [Fact]
    public void NumberArrayTakesAnyExactNumber()
    {
        // 1, -1, 200, -200, 70000, -70000, 2^32, 2^53, -2^53, 1.5f, 2.5, uint8, uint16, int8, int16
        string hex = "9f 01 ff ccc8 d1ff38 ce00011170 d2fffeee90 cf0000000100000000 cf0020000000000000 d3ffe0000000000000"
            + " ca3fc00000 cb4004000000000000 cc05 cd0006 d0f9 d1fff8";
        var r = new MsgpackReader(Hex.Bytes(hex));
        Assert.True(r.TryReadNumberArray(out double[] got));
        Assert.Equal(new[] { 1, -1, 200, -200, 70000, -70000, 4294967296, 9007199254740992, -9007199254740992, 1.5, 2.5, 5, 6, -7, -8 }, got);
        Assert.True(r.IsAtEnd);
    }

    [Theory]
    [InlineData("92 01 cf0020000000000001")] // 2^53 + 1: a double cannot hold it
    [InlineData("92 01 d3ffdfffffffffffff")] // -(2^53 + 1)
    [InlineData("92 01 c3")]
    [InlineData("92 01 c0")]
    [InlineData("92 01 a0")]
    [InlineData("92 01 cd00")]
    public void NumberArrayLeavesAnythingElseUnread(string hex)
    {
        var r = new MsgpackReader(Hex.Bytes(hex));
        Assert.False(r.TryReadNumberArray(out _));
        Assert.Equal(0, r.Position);
    }
}

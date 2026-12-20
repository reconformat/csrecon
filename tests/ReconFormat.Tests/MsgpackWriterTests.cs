// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Linq;
using ReconFormat.Msgpack;
using Xunit;

namespace ReconFormat.Tests;

public class MsgpackWriterTests
{
    private static string E(object? value) => Hex.Of(MsgpackCodec.Encode(value));

    [Theory]
    // The smallest format for each value, as Python's msgpack packs it
    [InlineData(0L, "00")]
    [InlineData(127L, "7f")]
    [InlineData(128L, "cc80")]
    [InlineData(255L, "ccff")]
    [InlineData(256L, "cd0100")]
    [InlineData(65535L, "cdffff")]
    [InlineData(65536L, "ce00010000")]
    [InlineData(4294967295L, "ceffffffff")]
    [InlineData(4294967296L, "cf0000000100000000")]
    [InlineData(long.MaxValue, "cf7fffffffffffffff")]
    [InlineData(-1L, "ff")]
    [InlineData(-32L, "e0")]
    [InlineData(-33L, "d0df")]
    [InlineData(-128L, "d080")]
    [InlineData(-129L, "d1ff7f")]
    [InlineData(-32768L, "d18000")]
    [InlineData(-32769L, "d2ffff7fff")]
    [InlineData(-2147483648L, "d280000000")]
    [InlineData(-2147483649L, "d3ffffffff7fffffff")]
    [InlineData(long.MinValue, "d38000000000000000")]
    public void IntegersUseTheSmallestFormat(long value, string hex)
    {
        Assert.Equal(hex, E(value));
        Assert.Equal(value, MsgpackCodec.Decode(Hex.Bytes(hex)));
    }

    [Fact]
    public void EveryIntegerTypeAndUlong()
    {
        Assert.Equal("cfffffffffffffffff", E(ulong.MaxValue));
        Assert.Equal("cf8000000000000000", E(9223372036854775808UL));
        Assert.Equal("05", E((byte)5));
        Assert.Equal("fb", E((sbyte)-5));
        Assert.Equal("cd0100", E((short)256));
        Assert.Equal("cdffff", E(ushort.MaxValue));
        Assert.Equal("d280000000", E(int.MinValue));
        Assert.Equal("ceffffffff", E(uint.MaxValue));
        var w = new MsgpackWriter();
        w.WriteUInt64Full(5);
        Assert.Equal("cf0000000000000005", Hex.Of(w.ToArray()));
    }

    [Fact]
    public void FloatsKeepTheirWidth()
    {
        Assert.Equal("cb3ff0000000000000", E(1.0));   // a whole double is still float 64
        Assert.Equal("cb0000000000000000", E(0.0));
        Assert.Equal("ca3fc00000", E(1.5f));
        Assert.Equal("cb8000000000000000", E(-0.0));
        Assert.Equal(1.0, Assert.IsType<double>(MsgpackCodec.Decode(MsgpackCodec.Encode(1.0))));
        Assert.Equal(1.5f, Assert.IsType<float>(MsgpackCodec.Decode(MsgpackCodec.Encode(1.5f))));
    }

    [Theory]
    [InlineData(0, "a0")]
    [InlineData(31, "bf")]
    [InlineData(32, "d920")]
    [InlineData(255, "d9ff")]
    [InlineData(256, "da0100")]
    [InlineData(65535, "daffff")]
    [InlineData(65536, "db00010000")]
    public void StringsUseTheShortestFormat(int length, string header)
    {
        string s = new string('a', length);
        byte[] b = MsgpackCodec.Encode(s);
        Assert.StartsWith(header, Hex.Of(b.Take(header.Length / 2).ToArray()));
        Assert.Equal(header.Length / 2 + length, b.Length);
        Assert.Equal(s, MsgpackCodec.Decode(b));
    }

    [Fact]
    public void StringsAreUtf8AndUnpairedSurrogatesAreRefused()
    {
        Assert.Equal("a9c3a9e282acf09f9880", E("é€😀"));
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode("a\ud800b"));
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode("\udc00"));
    }

    [Fact]
    public void BinaryFormats()
    {
        Assert.Equal("c403010203", E(new byte[] { 1, 2, 3 }));
        Assert.Equal("c400", E(Array.Empty<byte>()));
        Assert.StartsWith("c50100", E(new byte[256]));
        Assert.StartsWith("c600010000", E(new byte[65536]));
    }

    [Fact]
    public void CollectionsAndMaps()
    {
        Assert.Equal("93010203", E(new object?[] { 1L, 2, (byte)3 }));
        Assert.Equal("92c0c3", E(new List<object?> { null, true }));
        Assert.StartsWith("dc0010", E(new long[16]));
        Assert.StartsWith("dd00010000", E(new int[65536]));
        Assert.Equal("92cb3ff0000000000000cb4000000000000000", E(new[] { 1.0, 2.0 }));
        Assert.Equal("91ca3f800000", E(new[] { 1.0f }));
        Assert.Equal("90", E(Enumerable.Empty<int>()));
        Assert.Equal("9201a0", E(Enumerable.Range(1, 1).Select(i => (object)i).Concat(new object[] { "" })));

        var map = new ReconMap { { "b", 1L }, { "a", new ReconMap { { 1L, "x" } } } };
        Assert.Equal("82a16201a1618101a178", E(map));
        var dict = new Dictionary<string, object?> { ["k"] = null };
        Assert.Equal("81a16bc0", E(dict));
        var sorted = new SortedDictionary<string, object?> { ["b"] = 2, ["a"] = 1 };
        Assert.Equal("82a16101a16202", E(sorted));
        Assert.Equal("de0010", E(Enumerable.Range(0, 16).ToDictionary(i => "k" + i, i => (object?)i)).Substring(0, 6));
    }

    [Fact]
    public void OtherTypesAreRefused()
    {
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode('c'));
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode(1.5m));
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode(new object()));
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode(DateTime.Now));
        var cycle = new List<object?>();
        cycle.Add(cycle);
        Assert.Throws<ArgumentException>(() => MsgpackCodec.Encode(cycle));
    }

    [Fact]
    public void RoundTripsEverythingTheReaderProduces()
    {
        var value = new ReconMap
        {
            { "nil", null },
            { "bools", new object?[] { true, false } },
            { "ints", new object?[] { 0L, -1L, long.MinValue, long.MaxValue, ulong.MaxValue } },
            { "floats", new object?[] { 1.5f, 2.5, double.NaN, double.PositiveInfinity } },
            { "text", "Grüße, 世界" },
            { "bin", new byte[] { 0, 255 } },
            { "ext", new MsgpackExt(3, new byte[] { 9, 9, 9 }) },
            { 42L, new ReconMap { { null, new object?[0] } } },
        };
        byte[] once = MsgpackCodec.Encode(value);
        object? back = MsgpackCodec.Decode(once);
        Assert.Equal(Hex.Of(once), Hex.Of(MsgpackCodec.Encode(back)));
        var m = Assert.IsType<ReconMap>(back);
        Assert.Equal(ulong.MaxValue, ((object?[])m["ints"]!)[4]);
        Assert.IsType<float>(((object?[])m["floats"]!)[0]);
        Assert.Equal("Grüße, 世界", m["text"]);
    }

    [Fact]
    public void LowLevelWritesAndBuffer()
    {
        var w = new MsgpackWriter(0);
        w.WriteMapHeader(1);
        w.WriteStringHeader(3);
        w.WriteRaw(new byte[] { 0x61, 0x62, 0x63, 0x64 }, 0, 3);
        w.WriteArrayHeader(2);
        w.WriteNil();
        w.WriteBinary(new byte[] { 1, 2, 3 }, 1, 2);
        Assert.Equal("81a3616263 92c0c4020203".Replace(" ", ""), Hex.Of(w.ToArray()));
        Assert.Equal(11, w.Length);
        using var ms = new System.IO.MemoryStream();
        w.WriteTo(ms);
        Assert.Equal(11, ms.Length);
        w.Clear();
        Assert.Equal(0, w.Length);
        for (int i = 0; i < 100000; i++) w.Write((long)i);
        Assert.True(w.Length > 100000);
    }
}

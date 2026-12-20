// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ReconFormat.Codecs;
using ReconFormat.IO;
using ReconFormat.Msgpack;
using Xunit;

namespace ReconFormat.Tests;

/// <summary>The wall and meld writers, read back by this library's readers.</summary>
public sealed class WriterTests
{
    // ---- A file with everything, written both ways ----

    /// <summary>
    /// Values of every type the format holds, one per row of the "any" signal.
    /// Without <paramref name="binary"/>, no bin value and no map with non-string
    /// keys: Python's json (the reference reader's output) cannot write them.
    /// </summary>
    internal static object?[] AnyValues(bool binary = true) => new object?[]
    {
        null, true, false, 0L, -1L, 127L, -33L, 65535L, long.MinValue, long.MaxValue, ulong.MaxValue,
        1.5f, 0.1, double.NaN, double.PositiveInfinity, -0.0, "", "héllo \U0001F600",
        new string('x', 40), binary ? new byte[] { 1, 2, 255 } : "no bin", new object?[] { 1L, "a", null },
        binary ? new ReconMap { { "k", 1L }, { 2L, "two" }, { null, true } } : new ReconMap { { "k", 1L } },
    };

    internal static ReconMap Meta(string k, object? v) => new() { { k, v } };

    /// <summary>Declares the sample content on either writer through the shared calls.</summary>
    private static void DeclareWall(WallWriter w)
    {
        w.AddTable("T", Meta("tm", "table"))
            .AddSignal("time", Meta("units", "s"))
            .AddSignal("x")
            .AddSignal("any", new Dictionary<string, object?> { ["nested"] = new ReconMap { { "a", 1L } } })
            .AddAlias("neg", "x", "inv", Meta("am", 1L))
            .AddAlias("aff", "time", "aff(2, 0.5)")
            .AddAlias("plain", "x");
        w.AddTable("Empty").AddSignal("e");
        w.AddObject("O", Meta("om", "o"));
        w.AddObject("Never");
    }

    internal static byte[] SampleWall(bool binary = true)
    {
        var ms = new MemoryStream();
        using (var w = new WallWriter(ms, new WallWriterOptions { Metadata = Meta("title", "sample"), LeaveOpen = true }))
        {
            DeclareWall(w);
            object?[] any = AnyValues(binary);
            for (int i = 0; i < any.Length; i++) w.Tables[0].AddRow((double)i, (long)i * 3, any[i]);
            w.Objects[0].AddFields(new ReconMap { { "a", 1L }, { "b", "x" } });
            w.Objects[0].SetField("a", new object?[] { 2.5 });
        }
        return ms.ToArray();
    }

    internal static byte[] SampleMeld(MeldWriterOptions? options = null, bool binary = true)
    {
        options ??= new MeldWriterOptions();
        options.Metadata = Meta("title", "sample");
        options.LeaveOpen = true;
        var ms = new MemoryStream();
        using (var m = new MeldWriter(ms, options))
        {
            m.AddTable("T", Meta("tm", "table"))
                .AddSignal("time", Meta("units", "s"))
                .AddSignal("x")
                .AddSignal("any", new Dictionary<string, object?> { ["nested"] = new ReconMap { { "a", 1L } } })
                .AddAlias("neg", "x", "inv", Meta("am", 1L))
                .AddAlias("aff", "time", "aff(2, 0.5)")
                .AddAlias("plain", "x");
            m.AddTable("Empty").AddSignal("e");
            m.AddObject("O", Meta("om", "o"));
            m.AddObject("Never");
            object?[] any = AnyValues(binary);
            m.Tables[0].Write("any", any);
            m.Tables[0].Write("time", Enumerable.Range(0, any.Length).Select(i => (double)i).ToArray());
            m.Tables[0].Write("x", Enumerable.Range(0, any.Length).Select(i => (object?)((long)i * 3)).ToArray());
            m.Tables[1].Write("e", new double[0]);
            m.Objects[0].Write(new ReconMap { { "a", new object?[] { 2.5 } }, { "b", "x" } });
            m.Objects[1].Write(new ReconMap());
            m.Close();
        }
        return ms.ToArray();
    }

    private static Dictionary<string, object?> Read(byte[] file)
    {
        using var r = ReconReader.Open(file);
        return Canonical.Of(r);
    }

    private static void SameContent(byte[] a, byte[] b)
    {
        var ca = Read(a);
        var cb = Read(b);
        ca.Remove("format");
        cb.Remove("format");
        Assert.Empty(Canonical.Compare(ca, cb));
    }

    [Fact]
    public void WallReadsBackEveryValueType()
    {
        byte[] file = SampleWall();
        using var r = WallReader.Open(file);
        Assert.False(r.IsTruncated);
        Assert.Equal("sample", r.Metadata["title"]);
        var t = (WallTable)r.GetTable("T");
        Assert.Equal(new[] { "time", "x", "any" }, t.Signals);
        Assert.Equal(new[] { "neg", "aff", "plain" }, t.Aliases);
        Assert.Equal("table", t.Metadata["tm"]);
        Assert.Equal("s", t.GetVariableMetadata("time")["units"]);
        Assert.Equal(1L, t.GetVariableMetadata("neg")["am"]);
        Assert.Equal(0, t.GetVariableMetadata("x").Count);
        object?[] any = t.GetValues("any");
        Assert.Empty(Canonical.Compare(Canonical.Value(AnyValues()), Canonical.Value(any)));
        Assert.IsType<float>(any[11]);
        Assert.IsType<ulong>(any[10]);
        Assert.Equal(-3.0 * 4, Convert.ToDouble(t.GetValues("neg")[4]));
        Assert.Equal(new[] { 0.5, 2.5, 4.5 }, t.GetDoubles("aff").Take(3));
        Assert.Null(t.GetTransform("plain"));
        Assert.Equal(0, ((WallTable)r.GetTable("Empty")).RowCount);
        ReconMap o = r.GetObject("O").GetFields();
        Assert.Equal(new object?[] { 2.5 }, (object?[])o["a"]!);
        Assert.Equal("x", o["b"]);
        Assert.Equal("o", r.GetObject("O").Metadata["om"]);
        Assert.Equal(0, r.GetObject("Never").GetFields().Count);
    }

    [Theory]
    [InlineData(MeldCodec.Gzip, true, false)]
    [InlineData(MeldCodec.Gzip, false, false)]
    [InlineData(MeldCodec.None, true, false)]
    [InlineData(MeldCodec.Gzip, true, true)]
    public void MeldHoldsWhatTheWallHolds(MeldCodec codec, bool shuffle, bool viaWall2Meld)
    {
        byte[] wall = SampleWall();
        byte[] meld;
        if (viaWall2Meld)
        {
            var ms = new MemoryStream();
            using var w = WallReader.Open(wall);
            WallToMeld.Convert(w, ms, new MeldWriterOptions { Codec = codec, Shuffle = shuffle, LeaveOpen = true });
            meld = ms.ToArray();
        }
        else
        {
            meld = SampleMeld(new MeldWriterOptions { Codec = codec, Shuffle = shuffle });
        }
        using (var r = MeldReader.Open(meld))
        {
            Assert.Equal(codec == MeldCodec.Gzip ? "gzip" : null, r.Codec);
            var t = (MeldTable)r.GetTable("T");
            Assert.Equal(codec == MeldCodec.Gzip && shuffle ? "shuffle" : null, t.GetFilter("time"));
            Assert.Equal(t.GetFilter("time"), t.GetFilter("aff"));
            Assert.Null(t.GetFilter("x"));
            Assert.Null(t.GetFilter("any"));
            Assert.IsType<float>(t.GetValues("any")[11]);
        }
        SameContent(wall, meld);
    }

    [Fact]
    public void MeldAliasesShareTheirSignalsBlock()
    {
        byte[] meld = SampleMeld();
        using var r = MeldReader.Open(meld);
        var header = (ReconMap)MsgpackCodec.Decode(meld, 18, (int)BigEndian.ReadUInt32(meld, 14))!;
        var toff = (ReconMap)((ReconMap)((ReconMap)header["tabs"]!)["T"]!)["toff"]!;
        var x = (ReconMap)toff["x"]!;
        var neg = (ReconMap)toff["neg"]!;
        Assert.Equal(x["i"], neg["i"]);
        Assert.Equal(x["l"], neg["l"]);
        Assert.Equal("inv", neg["t"]);
        Assert.False(x.ContainsKey("t"));
        Assert.Equal(new object?[] { "time", "x", "any", "neg", "aff", "plain" }, (object?[])((ReconMap)((ReconMap)header["tabs"]!)["T"]!)["vars"]!);
        Assert.Equal("gzip", header["comp"]);
    }

    [Fact]
    public void HeaderShrinksWhenColumnsAreNotShuffled()
    {
        byte[] meld = SampleMeld();
        int hlen = (int)BigEndian.ReadUInt32(meld, 14);
        var header = (ReconMap)MsgpackCodec.Decode(meld, 18, hlen)!;
        var toff = (ReconMap)((ReconMap)((ReconMap)header["tabs"]!)["T"]!)["toff"]!;
        // Every offset is a 9-byte uint 64; the first block follows the reserved header
        long first = long.MaxValue;
        foreach (var kv in toff) first = Math.Min(first, Convert.ToInt64(((ReconMap)kv.Value!)["i"]));
        Assert.True(first > 18 + hlen);
        for (long k = 18 + hlen; k < first; k++) Assert.Equal(0, meld[k]);
        // x, any, plain, neg and the empty column lost "f": "shuffle" (10 bytes each, with its key)
        Assert.Equal(5 * 10, first - 18 - hlen);
    }

    [Fact]
    public void UncompressedMeldKeepsItsHeaderLength()
    {
        byte[] meld = SampleMeld(new MeldWriterOptions { Codec = MeldCodec.None });
        int hlen = (int)BigEndian.ReadUInt32(meld, 14);
        var header = (ReconMap)MsgpackCodec.Decode(meld, 18, hlen)!;
        Assert.Equal(false, header["comp"]);
        var o = (ReconMap)((ReconMap)header["objs"]!)["O"]!;
        Assert.Equal(18 + hlen, Convert.ToInt64(((ReconMap)((ReconMap)((ReconMap)header["tabs"]!)["T"]!)["toff"]!).Values.Cast<ReconMap>().Min(v => Convert.ToInt64(v["i"]))));
        Assert.True(Convert.ToInt64(o["i"]) > 18 + hlen);
    }

    [Fact]
    public void SingleStoresFloat32()
    {
        byte[] meld = SampleMeld(new MeldWriterOptions { Single = true });
        using var r = MeldReader.Open(meld);
        var t = r.GetTable("T");
        Assert.All(t.GetValues("time"), v => Assert.IsType<float>(v));
        Assert.Equal("shuffle", ((MeldTable)t).GetFilter("time"));
        // Objects keep float 64
        Assert.IsType<double>(((object?[])r.GetObject("O").GetFields()["a"]!)[0]);
    }

    [Fact]
    public void Float32ColumnsAreShuffledAsFloat32()
    {
        var ms = new MemoryStream();
        using (var m = new MeldWriter(ms, new MeldWriterOptions { LeaveOpen = true }))
        {
            var t = m.AddTable("t").AddSignal("f").AddSignal("g").AddAlias("a", "f", "aff(2,1)");
            t.Write("f", new[] { 0.1f, 1.5f, -2f });
            t.Write("g", new object?[] { 1f, 2f, 3f });
        }
        using var r = MeldReader.Open(ms.ToArray());
        var table = (MeldTable)r.GetTable("t");
        Assert.Equal(new object?[] { 0.1f, 1.5f, -2f }, table.GetValues("f"));
        Assert.Equal(new object?[] { 1f, 2f, 3f }, table.GetValues("g"));
        Assert.Equal("shuffle", table.GetFilter("g"));
        Assert.Equal(((double)0.1f * 2) + 1, table.GetDoubles("a")[0]);
    }

    // ---- Missing data and interrupted writers ----

    [Fact]
    public void AnInterruptedMeldReadsAsMissingData()
    {
        var ms = new MemoryStream();
        var m = new MeldWriter(ms, new MeldWriterOptions { LeaveOpen = true });
        var t = m.AddTable("t").AddSignal("a").AddSignal("b");
        m.AddObject("o");
        t.Write("a", new[] { 1.0, 2.0 });
        // Never closed: the header keeps its placeholders
        using var r = MeldReader.Open(ms.ToArray());
        Assert.False(r.GetTable("t").IsAvailable("a"));
        Assert.Throws<MissingDataException>(() => r.GetTable("t").GetValues("a"));
        Assert.Throws<MissingDataException>(() => r.GetObject("o").GetFields());
        m.Dispose();
    }

    [Fact]
    public void CloseRefusesMissingDataUnlessAllowed()
    {
        var ms = new MemoryStream();
        var m = new MeldWriter(ms, new MeldWriterOptions { LeaveOpen = true });
        var t = m.AddTable("t").AddSignal("a").AddSignal("b").AddAlias("c", "b", "inv");
        t.Write("a", new[] { 1.0, 2.0 });
        var e = Assert.Throws<InvalidOperationException>(() => m.Close());
        Assert.Contains("t.b", e.Message);
        Assert.False(MeldReader.Open(ms.ToArray()).GetTable("t").IsAvailable("a"));

        ms = new MemoryStream();
        using (m = new MeldWriter(ms, new MeldWriterOptions { LeaveOpen = true }))
        {
            t = m.AddTable("t").AddSignal("a").AddSignal("b").AddAlias("c", "b", "inv");
            t.Write("a", new[] { 1.0, 2.0 });
            m.Close(allowMissing: true);
        }
        using var r = MeldReader.Open(ms.ToArray());
        Assert.Equal(new[] { 1.0, 2.0 }, r.GetTable("t").GetDoubles("a"));
        Assert.Throws<MissingDataException>(() => r.GetTable("t").GetValues("b"));
        Assert.Throws<MissingDataException>(() => r.GetTable("t").GetValues("c"));
    }

    [Fact]
    public void DisposeKeepsWhatWasWritten()
    {
        var ms = new MemoryStream();
        using (var m = new MeldWriter(ms, new MeldWriterOptions { LeaveOpen = true }))
        {
            var t = m.AddTable("t").AddSignal("a").AddSignal("b");
            t.Write("b", new object?[] { "x" });
        }
        using var r = MeldReader.Open(ms.ToArray());
        Assert.Equal(new object?[] { "x" }, r.GetTable("t").GetValues("b"));
        Assert.False(r.GetTable("t").IsAvailable("a"));
    }

    // ---- 4 GiB ----

    /// <summary>A file of which only some ranges were written; the rest reads as zeros.</summary>
    private sealed class SparseFile : RandomAccessSource
    {
        public readonly SortedDictionary<long, byte[]> Chunks = new();
        public long End;

        public void Write(long at, byte[] b, int i, int n)
        {
            var copy = new byte[n];
            Buffer.BlockCopy(b, i, copy, 0, n);
            Chunks[at] = copy;
            End = Math.Max(End, at + n);
        }

        public override long? GetLength() => End;

        protected override int ReadCore(long offset, byte[] buffer, int index, int count)
        {
            int n = (int)Math.Max(0, Math.Min(count, End - offset));
            Array.Clear(buffer, index, n);
            foreach (var kv in Chunks)
            {
                long s = Math.Max(kv.Key, offset), e = Math.Min(kv.Key + kv.Value.Length, offset + n);
                if (s < e) Buffer.BlockCopy(kv.Value, (int)(s - kv.Key), buffer, index + (int)(s - offset), (int)(e - s));
            }
            return n;
        }
    }

    [Fact]
    public void OffsetsPast4GiB()
    {
        var file = new SparseFile();
        using (var m = new MeldWriter(file.Write))
        {
            var t = m.AddTable("t").AddSignal("a").AddSignal("b");
            m.AddObject("o");
            m.WriteHeader();
            t.Write("a", new[] { 1.0, 2.0 });
            m.SkipForTesting(5L << 30);
            t.Write("b", new object?[] { "far", "away" });
            m.Objects[0].Write(new ReconMap { { "k", 1L } });
            Assert.True(m.Length > 5L << 30);
        }
        using var r = MeldReader.Open(file, new ReconReaderOptions { LeaveOpen = true });
        Assert.Equal(new[] { 1.0, 2.0 }, r.GetTable("t").GetDoubles("a"));
        Assert.Equal(new object?[] { "far", "away" }, r.GetTable("t").GetValues("b"));
        Assert.Equal(1L, r.GetObject("o").GetFields()["k"]);
    }

    // ---- Walls written while read ----

    [Fact]
    public void AWallCanBeReadWhileItIsWritten()
    {
        string path = Path.Combine(Path.GetTempPath(), "csrecon-live-" + Guid.NewGuid().ToString("N") + ".wll");
        try
        {
            using (var w = new WallWriter(path))
            {
                var t = w.AddTable("t").AddSignal("time").AddSignal("y");
                for (int i = 0; i < 10; i++) t.AddRow(new[] { (double)i, i * 0.5 });
                w.Flush();
                using (var r = WallReader.Open(path))
                {
                    Assert.False(r.IsTruncated);
                    Assert.Equal(10, ((WallTable)r.GetTable("t")).RowCount);
                }
                for (int i = 10; i < 5000; i++) t.AddRow(new[] { (double)i, i * 0.5 });
                // Entries reach the file whole, in 64 KiB batches: never a partial row
                using (var r = WallReader.Open(path))
                {
                    Assert.False(r.IsTruncated);
                    Assert.InRange(((WallTable)r.GetTable("t")).RowCount, 10, 5000);
                }
            }
            using (var r = WallReader.Open(path))
            {
                Assert.Equal(5000, ((WallTable)r.GetTable("t")).RowCount);
                Assert.Equal(2499.5, r.GetTable("t").GetDoubles("y")[4999]);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WallThroughACallback()
    {
        var chunks = new List<byte[]>();
        using (var w = new WallWriter((b, i, n) => chunks.Add(b.Skip(i).Take(n).ToArray()), new WallWriterOptions { BufferSize = 0 }))
        {
            var t = w.AddTable("t").AddSignal("v");
            t.AddRow(1L);
            t.AddRow("two");
        }
        Assert.Equal(2, chunks.Count); // header with the first row, then the second
        using var r = WallReader.Open(chunks.SelectMany(c => c).ToArray());
        Assert.Equal(new object?[] { 1L, "two" }, r.GetTable("t").GetValues("v"));
    }

    [Fact]
    public void AnEmptyWallHasOnlyAHeader()
    {
        var ms = new MemoryStream();
        new WallWriter(ms, new WallWriterOptions { LeaveOpen = true }).Dispose();
        byte[] b = ms.ToArray();
        Assert.Equal(18 + (int)BigEndian.ReadUInt32(b, 14), b.Length);
        var header = (ReconMap)MsgpackCodec.Decode(b, 18, b.Length - 18)!;
        Assert.Equal(new object?[] { "fmeta", "tabs", "objs" }, header.Keys.ToArray());
        using var r = WallReader.Open(b);
        Assert.Empty(r.Tables);
    }

    // ---- Refusals ----

    [Fact]
    public void BadDeclarationsAreRefused()
    {
        using var w = new WallWriter(new MemoryStream());
        var t = w.AddTable("t").AddSignal("s");
        Assert.Throws<ArgumentException>(() => w.AddTable("t"));
        Assert.Throws<ArgumentException>(() => w.AddObject("t"));
        Assert.Throws<ArgumentException>(() => w.AddTable(""));
        Assert.Throws<ArgumentException>(() => w.AddTable("\ud800"));
        Assert.Throws<ArgumentException>(() => t.AddSignal("s"));
        Assert.Throws<ArgumentException>(() => t.AddAlias("s", "s"));
        Assert.Throws<ArgumentException>(() => t.AddAlias("a", "nope"));
        t.AddAlias("a", "s", "  ");
        Assert.Throws<ArgumentException>(() => t.AddAlias("b", "a"));
        Assert.Throws<InvalidTransformException>(() => t.AddAlias("c", "s", "aff(1,inf)"));
        Assert.Throws<InvalidTransformException>(() => t.AddAlias("c", "s", "neg"));
        Assert.Throws<ArgumentException>(() => t.AddSignal("m", new ReconMap { { 1L, "x" } }));
        Assert.Throws<ArgumentException>(() => t.AddSignal("m", "not a map"));
        Assert.Throws<ArgumentException>(() => w.AddObject("o", new ReconMap { { "e", new MsgpackExt(1, new byte[1]) } }));
        Assert.Throws<ArgumentException>(() => t.AddRow(1.0, 2.0));
        t.AddRow(1.0);
        Assert.Throws<InvalidOperationException>(() => w.AddTable("late"));
        Assert.Throws<InvalidOperationException>(() => t.AddSignal("late"));
    }

    [Fact]
    public void ARowThatCannotBeWrittenLeavesNothing()
    {
        var ms = new MemoryStream();
        using (var w = new WallWriter(ms, new WallWriterOptions { LeaveOpen = true }))
        {
            var t = w.AddTable("t").AddSignal("a").AddSignal("b");
            t.AddRow(1L, 2L);
            Assert.Throws<ArgumentException>(() => t.AddRow(3L, 'c'));
            Assert.Throws<ArgumentException>(() => t.AddRow(3L, new MsgpackExt(1, new byte[2])));
            t.AddRow(5L, 6L);
            Assert.Equal(2, t.RowCount);
        }
        using var r = WallReader.Open(ms.ToArray());
        Assert.Equal(new object?[] { 1L, 5L }, r.GetTable("t").GetValues("a"));
    }

    [Fact]
    public void BadMeldWritesAreRefused()
    {
        Assert.Throws<UnsupportedCodecException>(() => new MeldWriter(new MemoryStream(), new MeldWriterOptions { Codec = MeldCodec.Bzip2 }));
        Assert.Throws<ArgumentException>(() => new MeldWriter(new TrickleStream(new byte[0], 1)));
        using var m = new MeldWriter(new MemoryStream());
        var t = m.AddTable("t").AddSignal("a").AddSignal("b").AddAlias("c", "a");
        t.Write("a", new[] { 1.0, 2.0 });
        Assert.Throws<InvalidOperationException>(() => t.Write("a", new[] { 1.0, 2.0 }));
        Assert.Throws<ArgumentException>(() => t.Write("b", new[] { 1.0 }));
        Assert.Throws<ArgumentException>(() => t.Write("c", new[] { 1.0, 2.0 }));
        Assert.Throws<ArgumentException>(() => t.Write("zzz", new[] { 1.0, 2.0 }));
        Assert.Throws<ArgumentException>(() => t.Write("b", new object?[] { 1L, new MsgpackExt(1, new byte[1]) }));
        Assert.Throws<InvalidOperationException>(() => m.AddTable("late"));
        t.Write("b", new object?[] { 1L, 2L });
        Assert.Equal(2, t.RowCount);
    }

    // ---- gzip ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100000)]
    public void GzipMembersAreDeterministicAndValid(int size)
    {
        var data = new byte[size];
        new Random(size).NextBytes(data);
        for (int i = 0; i < size / 2; i++) data[i] = (byte)(i % 7);
        byte[] a = GzipWriter.Compress(data, 0, size);
        byte[] b = GzipWriter.Compress(data, 0, size);
        Assert.Equal(a, b);
        Assert.Equal(new byte[] { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0xff }, a.Take(10).ToArray());
        byte[] back = Gzip.Decompress(a, 0, a.Length, int.MaxValue, out int n);
        Assert.Equal(size, n);
        Assert.Equal(data, back.Take(n).ToArray());
    }

    // ---- The conformance fixtures, converted and re-written ----

    private static IEnumerable<Dictionary<string, object?>> Fixtures()
    {
        var index = (Dictionary<string, object?>)Canonical.ParseJson(File.ReadAllText(TestData.Fixture("index.json")))!;
        return ((List<object?>)index["fixtures"]!).Cast<Dictionary<string, object?>>()
            .Where(f => !(f.TryGetValue("error", out object? e) && e is true));
    }

    public static IEnumerable<object[]> WallFixtures() =>
        Fixtures().Where(f => ((string)f["file"]!).EndsWith(".wll", StringComparison.Ordinal)).Select(f => new object[] { (string)f["file"]! });

    public static IEnumerable<object[]> MeldFixtures() =>
        Fixtures().Where(f => ((string)f["file"]!).EndsWith(".mld", StringComparison.Ordinal)).Select(f => new object[] { (string)f["file"]! });

    [Theory]
    [MemberData(nameof(WallFixtures))]
    public void EveryWallFixtureConverts(string file)
    {
        byte[] wall = File.ReadAllBytes(TestData.Fixture(file));
        var expected = Read(wall);
        foreach (var options in new[]
        {
            new MeldWriterOptions(), new MeldWriterOptions { Shuffle = false }, new MeldWriterOptions { Codec = MeldCodec.None },
        })
        {
            var ms = new MemoryStream();
            var warnings = new List<string>();
            using (var w = WallReader.Open(wall))
            {
                options.LeaveOpen = true;
                WallToMeld.Convert(w, ms, options, warnings.Add);
            }
            var actual = Read(ms.ToArray());
            expected["format"] = "meld";
            Assert.Empty(Canonical.Compare(expected, actual));
        }
    }

    [Theory]
    [MemberData(nameof(MeldFixtures))]
    public void EveryMeldFixtureRewrites(string file)
    {
        byte[] original = File.ReadAllBytes(TestData.Fixture(file));
        var ms = new MemoryStream();
        using (var r = MeldReader.Open(original))
        using (var m = new MeldWriter(ms, new MeldWriterOptions { Metadata = r.Metadata, LeaveOpen = true }))
        {
            foreach (ReconTable t in r.Tables)
            {
                var tw = m.AddTable(t.Name, t.Metadata);
                foreach (string v in t.Variables) tw.AddSignal(v, t.GetVariableMetadata(v));
            }
            foreach (ReconObject o in r.Objects) m.AddObject(o.Name, o.Metadata);
            foreach (ReconTable t in r.Tables)
            {
                // Every variable as a signal holding its values as read (transformed)
                foreach (string v in t.Variables) m.Tables.Single(x => x.Name == t.Name).Write(v, t.GetValues(v));
            }
            foreach (ReconObject o in r.Objects) m.Objects.Single(x => x.Name == o.Name).Write(o.GetFields());
            m.Close();
        }
        Assert.Empty(Canonical.Compare(Read(original), Read(ms.ToArray())));
    }

    [Fact]
    public void Wall2MeldLeavesOutAliasesItCannotStore()
    {
        var header = new ReconMap
        {
            { "tabs", new ReconMap { { "t", new ReconMap
            {
                { "sigs", new object?[] { "s" } },
                { "als", new ReconMap
                {
                    { "bad", new ReconMap { { "s", "s" }, { "t", "sqrt" } } },
                    { "orphan", new ReconMap { { "s", "nope" } } },
                    { "good", new ReconMap { { "s", "s" }, { "t", " aff( 2 , 1 ) " } } },
                } },
            } } } },
            { "objs", new ReconMap() },
        };
        byte[] wall = TestFiles.Wall(header, TestFiles.Encode(TestFiles.One("t", new object?[] { 3L })));
        var ms = new MemoryStream();
        var warnings = new List<string>();
        using (var w = WallReader.Open(wall)) WallToMeld.Convert(w, ms, new MeldWriterOptions { LeaveOpen = true }, warnings.Add);
        Assert.Equal(2, warnings.Count);
        using var r = MeldReader.Open(ms.ToArray());
        Assert.Equal(new[] { "s", "good" }, r.GetTable("t").Variables);
        Assert.Equal(new object?[] { 7.0 }, r.GetTable("t").GetValues("good"));
        Assert.Equal(new object?[] { 3L }, r.GetTable("t").GetValues("s"));
    }
}

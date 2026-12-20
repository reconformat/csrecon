// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ReconFormat.IO;
using ReconFormat.Msgpack;
using Xunit;
using static ReconFormat.Tests.TestFiles;

namespace ReconFormat.Tests;

public sealed class MeldReaderTests
{
    private static readonly double[] X = { 0.0, 0.5, 1.0, 1.5 };

    /// <summary>A table with a signal, two aliases of it and a column of integers; an object.</summary>
    private static byte[] Basic(object? comp = null, Func<byte[], byte[]>? pack = null)
    {
        pack ??= b => b;
        return Meld(loc => Header(
            new ReconMap
            {
                { "T", Table(new ReconMap
                    {
                        { "x", Loc(loc(0)) },
                        { "neg", Loc(loc(0), "inv") },
                        { "kelvin", Loc(loc(0), "aff(2, 273.15)") },
                        { "n", Loc(loc(1)) },
                    },
                    new ReconMap { { "x", new ReconMap { { "units", "s" } } } }) },
            },
            new ReconMap { { "o", new ReconMap { { "i", loc(2).Offset }, { "l", loc(2).Length }, { "ometa", new ReconMap { { "k", 1L } } } } } },
            comp),
            pack(Encode(X)), pack(Encode(new object?[] { 1L, -2L, long.MaxValue, 4L })), pack(Encode(new ReconMap { { "a", 1.5 }, { "b", "text" } })));
    }

    [Fact]
    public void ReadsColumnsAliasesAndObjects()
    {
        using var reader = MeldReader.Open(Basic());
        Assert.Equal(ReconFileFormat.Meld, reader.Format);
        Assert.Null(reader.Codec);
        Assert.False(reader.IsCompressed);
        var t = (MeldTable)reader.GetTable("T");
        Assert.Equal(new[] { "x", "neg", "kelvin", "n" }, t.Variables);
        Assert.Null(t.RowCount);
        Assert.Equal(X, t.GetDoubles("x"));
        Assert.Equal(4, t.RowCount);
        Assert.Equal(X.Select(v => -v), t.GetDoubles("neg"));
        Assert.Equal(X.Select(v => (v * 2) + 273.15), t.GetDoubles("kelvin"));
        Assert.Equal("aff(2, 273.15)", t.GetTransform("kelvin"));
        Assert.Null(t.GetTransform("x"));
        Assert.Equal("s", t.GetVariableMetadata("x")["units"]);
        Assert.Empty(t.GetVariableMetadata("n"));

        object?[] n = t.GetValues("n");
        Assert.Equal(new object?[] { 1L, -2L, long.MaxValue, 4L }, n);
        Assert.Equal(new[] { 1.0, -2.0, long.MaxValue, 4.0 }, t.GetDoubles("n"));
        Assert.IsType<double>(t.GetValues("x")[1]);

        ReconObject o = reader.GetObject("o");
        Assert.True(o.IsAvailable);
        Assert.Equal(1L, o.Metadata["k"]);
        ReconMap fields = o.GetFields();
        Assert.Equal(1.5, fields["a"]);
        Assert.Equal("text", fields["b"]);

        Assert.Throws<KeyNotFoundException>(() => t.GetDoubles("nope"));
        Assert.Throws<KeyNotFoundException>(() => reader.GetTable("nope"));
        Assert.False(reader.TryGetObject("nope", out _));
    }

    [Fact]
    public void AliasesShareTheirSignalsBlock()
    {
        var source = new CountingSource(Basic());
        using var reader = MeldReader.Open(source);
        int afterOpen = source.Reads;
        ReconTable t = reader.GetTable("T");
        t.GetDoubles("x");
        Assert.Equal(afterOpen + 1, source.Reads);
        t.GetDoubles("neg");
        t.GetValues("kelvin");
        t.GetDoubles("x");
        Assert.Equal(afterOpen + 1, source.Reads);
        reader.ClearCache();
        t.GetDoubles("neg");
        Assert.Equal(afterOpen + 2, source.Reads);
    }

    [Fact]
    public void ResultsAreTheCallersOwn()
    {
        using var reader = MeldReader.Open(Basic());
        ReconTable t = reader.GetTable("T");
        double[] a = t.GetDoubles("x");
        a[0] = 99;
        Assert.Equal(X, t.GetDoubles("x"));
        object?[] v = t.GetValues("n");
        v[0] = "changed";
        Assert.Equal(1L, t.GetValues("n")[0]);
    }

    [Fact]
    public void CacheCanBeOff()
    {
        var source = new CountingSource(Basic());
        using var reader = MeldReader.Open(source, new ReconReaderOptions { CacheSize = 0 });
        int afterOpen = source.Reads;
        reader.GetTable("T").GetDoubles("x");
        reader.GetTable("T").GetDoubles("x");
        Assert.Equal(afterOpen + 2, source.Reads);
    }

    [Fact]
    public void OpeningReadsOnlyTheHeader()
    {
        var source = new CountingSource(Basic());
        using var reader = MeldReader.Open(source);
        Assert.Equal(2, source.Reads); // the fixed bytes, then the header
    }

    [Fact]
    public void Float32ColumnsKeepTheirType()
    {
        byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "f", Loc(loc(0)) }, { "g", Loc(loc(0), "inv") } }) } }),
            Encode(new[] { 0.1f, 2.5f }));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Equal(new object?[] { 0.1f, 2.5f }, t.GetValues("f"));
        Assert.Equal(new object?[] { -0.1f, -2.5f }, t.GetValues("g"));
        Assert.Equal(new[] { (double)0.1f, 2.5 }, t.GetDoubles("f"));
    }

    [Fact]
    public void MixedAndOtherValues()
    {
        byte[] file = Meld(loc => Header(new ReconMap
            {
                { "T", Table(new ReconMap { { "m", Loc(loc(0)) }, { "s", Loc(loc(1)) }, { "b", Loc(loc(2), "inv") } }) },
            }),
            Encode(new object?[] { 1.5, 2.5f, 3L, null }),
            Encode(new object?[] { "a", "b", "c", "d" }),
            Encode(new object?[] { true, false, true, false }));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Equal(new object?[] { 1.5, 2.5f, 3L, null }, t.GetValues("m"));
        double[] d = t.GetDoubles("m");
        Assert.Equal(new[] { 1.5, 2.5, 3.0 }, d.Take(3));
        Assert.True(double.IsNaN(d[3]));
        Assert.Equal(new object?[] { "a", "b", "c", "d" }, t.GetValues("s"));
        Assert.Throws<ReconFormatException>(() => t.GetDoubles("s"));
        Assert.Equal(new object?[] { false, true, false, true }, t.GetValues("b"));
        Assert.Throws<ReconFormatException>(() => t.GetDoubles("b"));
    }

    [Theory]
    [InlineData("____")]          // pyrecon's 4-character placeholder
    [InlineData(-1L)]
    [InlineData(1.5)]
    [InlineData(true)]
    public void PlaceholdersMeanMissingData(object placeholder)
    {
        byte[] file = Meld(loc => Header(
            new ReconMap { { "T", Table(new ReconMap { { "ok", Loc(loc(0)) }, { "lost", new ReconMap { { "i", placeholder }, { "l", 4L } } } }) } },
            new ReconMap { { "o", new ReconMap { { "i", loc(0).Offset }, { "l", placeholder } } } }),
            Encode(X));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.True(t.IsAvailable("ok"));
        Assert.False(t.IsAvailable("lost"));
        Assert.Throws<MissingDataException>(() => t.GetValues("lost"));
        Assert.Equal(X, t.GetDoubles("ok"));
        Assert.False(reader.GetObject("o").IsAvailable);
        Assert.Throws<MissingDataException>(() => reader.GetObject("o").GetFields());
    }

    [Fact]
    public void AVariableWithNoLocationIsMissing()
    {
        byte[] file = Meld(loc => Header(new ReconMap
        {
            { "T", new ReconMap { { "vars", new object?[] { "a", "b" } }, { "toff", new ReconMap { { "a", Loc(loc(0)) }, { "extra", Loc(loc(0)) } } } } },
        }), Encode(X));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Equal(new[] { "a", "b" }, t.Variables); // toff keys not in vars are ignored
        Assert.False(t.IsAvailable("b"));
        Assert.Throws<MissingDataException>(() => t.GetValues("b"));
    }

    [Fact]
    public void BlocksMustLieAfterTheHeaderAndInsideTheFile()
    {
        byte[] file = Meld(loc => Header(new ReconMap
        {
            { "T", Table(new ReconMap
                {
                    { "ok", Loc(loc(0)) },
                    { "inHeader", Loc((10, 4)) },
                    { "pastEnd", Loc((loc(0).Offset, 1000)) },
                    { "huge", new ReconMap { { "i", ulong.MaxValue }, { "l", 1L } } },
                }) },
        }), Encode(X));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Contains("1.3.3", Assert.Throws<ReconFormatException>(() => t.GetValues("inHeader")).Message);
        Assert.Throws<ReconTruncatedException>(() => t.GetValues("pastEnd"));
        Assert.ThrowsAny<ReconFormatException>(() => t.GetValues("huge"));
        Assert.Equal(X, t.GetDoubles("ok"));
    }

    [Fact]
    public void ColumnsMustBeArraysOfOneLength()
    {
        byte[] trailing = Encode(X).Concat(new byte[] { 0xc0 }).ToArray();
        byte[] file = Meld(loc => Header(new ReconMap
        {
            { "T", Table(new ReconMap { { "a", Loc(loc(0)) }, { "short", Loc(loc(1)) }, { "map", Loc(loc(2)) }, { "trailing", Loc(loc(3)) }, { "empty", Loc((loc(3).Offset, 0)) } }) },
        }), Encode(X), Encode(new[] { 1.0 }), Encode(new ReconMap { { "k", 1L } }), trailing);
        using var reader = MeldReader.Open(file);
        var t = (MeldTable)reader.GetTable("T");
        Assert.Equal(X, t.GetDoubles("a"));
        Assert.Contains("5.3.4", Assert.Throws<ReconFormatException>(() => t.GetDoubles("short")).Message);
        Assert.Throws<ReconFormatException>(() => t.GetDoubles("map"));
        Assert.Throws<ReconFormatException>(() => t.GetDoubles("trailing"));
        Assert.Throws<ReconTruncatedException>(() => t.GetDoubles("empty"));
        Assert.Equal(4, t.RowCount);
    }

    [Fact]
    public void ObjectBlocksMustBeMaps()
    {
        byte[] file = Meld(loc => Header(new ReconMap(), new ReconMap { { "o", Loc(loc(0)) } }), Encode(X));
        using var reader = MeldReader.Open(file);
        Assert.Contains("5.4", Assert.Throws<ReconFormatException>(() => reader.GetObject("o").GetFields()).Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public void FalseAndNilCompAreUncompressed(object? comp)
    {
        using var reader = MeldReader.Open(Basic(comp));
        Assert.Null(reader.Codec);
        Assert.Equal(X, reader.GetTable("T").GetDoubles("x"));
    }

    [Theory]
    [InlineData("zstd", "zstd")]
    [InlineData(1L, "1")]
    [InlineData("GZIP", "GZIP")]
    public void UnknownCodecsRefuseDataButNotTheHeader(object comp, string shown)
    {
        using var reader = MeldReader.Open(Basic(comp));
        Assert.True(reader.IsCompressed);
        Assert.Equal(shown, reader.Codec);
        ReconTable t = reader.GetTable("T");
        Assert.Equal("s", t.GetVariableMetadata("x")["units"]);
        Assert.Equal(shown, Assert.Throws<UnsupportedCodecException>(() => t.GetDoubles("x")).Codec);
        Assert.Throws<UnsupportedCodecException>(() => reader.GetObject("o").GetFields());
    }

    [Fact]
    public void Gzip()
    {
        using var reader = MeldReader.Open(Basic("gzip", GzipTests.Compress));
        Assert.Equal("gzip", reader.Codec);
        ReconTable t = reader.GetTable("T");
        Assert.Equal(X.Select(v => -v), t.GetDoubles("neg"));
        Assert.Equal(long.MaxValue, t.GetValues("n")[2]);
        Assert.Equal("text", reader.GetObject("o").GetFields()["b"]);
    }

    [Fact]
    public void DamagedGzipBlocksAreRefused()
    {
        using var reader = MeldReader.Open(Basic("gzip", b =>
        {
            byte[] gz = GzipTests.Compress(b);
            gz[gz.Length - 6] ^= 0xff; // the CRC
            return gz;
        }));
        Assert.Throws<ReconFormatException>(() => reader.GetTable("T").GetDoubles("x"));
    }

    [Fact]
    public void Bzip2()
    {
        byte[] bz = File.ReadAllBytes(TestData.Bzip2("doubles.bz2")); // 20 000 doubles, raw bytes: not msgpack
        byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "x", Loc(loc(0)) } }) } }, comp: true), bz);
        using var reader = MeldReader.Open(file);
        Assert.Equal("bzip2", reader.Codec);
        // The bytes decompress (and are then refused as not one msgpack array)
        Assert.Throws<ReconFormatException>(() => reader.GetTable("T").GetDoubles("x"));
    }

    [Fact]
    public void ShuffleWithGzip()
    {
        double[] y = Enumerable.Range(0, 300).Select(i => Math.Sin(i * 0.1)).ToArray();
        float[] f = { 1.5f, -0.25f, 3e-8f };
        byte[] file = Meld(loc => Header(new ReconMap
            {
                { "T", Table(new ReconMap
                    {
                        { "y", Loc(loc(0), f: "shuffle") },
                        { "minusY", Loc(loc(0), "inv", "shuffle") },
                        { "f", Loc(loc(1), f: "shuffle") },
                        { "empty", Loc(loc(2), f: "shuffle") },
                    }) },
                { "U", Table(new ReconMap { { "plain", Loc(loc(3)) }, { "same", Loc(loc(3), f: "shuffle") } }) },
            }, comp: "gzip"),
            GzipTests.Compress(Shuffle(y)), GzipTests.Compress(Shuffle(f.Select(v => (double)v).ToArray(), true)),
            GzipTests.Compress(Shuffle(Array.Empty<double>())), GzipTests.Compress(Encode(y.Take(3).ToArray())));
        using var reader = MeldReader.Open(file);
        var t = (MeldTable)reader.GetTable("T");
        Assert.Equal("shuffle", t.GetFilter("y"));
        Assert.Null(((MeldTable)reader.GetTable("U")).GetFilter("plain"));
        Assert.Equal(y, t.GetDoubles("y"));
        Assert.Equal(y.Select(v => -v), t.GetDoubles("minusY"));

        var u = reader.GetTable("U");
        // The cache tells a shuffled read of a block from a plain one
        Assert.Equal(y.Take(3), u.GetDoubles("plain"));
        Assert.Throws<ReconFormatException>(() => u.GetDoubles("same"));

        using var reader2 = MeldReader.Open(file);
        ReconTable t2 = reader2.GetTable("T");
        Assert.Equal(f.Select(v => (object?)v), t2.GetValues("f"));
        using var reader3 = MeldReader.Open(file);
        Assert.Empty(reader3.GetTable("T").GetDoubles("empty"));
    }

    [Theory]
    [InlineData(null, "shuffle")]  // no comp: filters need a string comp
    [InlineData(true, "shuffle")]  // bzip2
    [InlineData("gzip", "lz4")]
    [InlineData("gzip", 1L)]
    public void FiltersAreRefusedUnlessKnownAndAllowed(object? comp, object filter)
    {
        Func<byte[], byte[]> pack = comp is "gzip" ? GzipTests.Compress : b => b;
        byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "x", Loc(loc(0), f: filter) }, { "ok", Loc(loc(1)) } }) } }, comp: comp),
            pack(Shuffle(X)), comp is true ? File.ReadAllBytes(TestData.Bzip2("empty.bz2")) : pack(Encode(X)));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        var e = Assert.Throws<UnsupportedFilterException>(() => t.GetDoubles("x"));
        Assert.Equal("T.x", e.Variable);
        Assert.Equal(filter is string s ? s : "1", e.Filter);
        Assert.True(t.IsAvailable("x"));
    }

    [Fact]
    public void MalformedShuffleIsRefused()
    {
        byte[] good = Shuffle(X);
        var cases = new List<byte[]>
        {
            good.Take(good.Length - 1).ToArray(),                     // not n records
            Encode("not an array"),
            Shuffle(new double[0]).Concat(new byte[] { 1 }).ToArray(), // bytes after an empty column
        };
        byte[] marker = (byte[])good.Clone();
        marker[2] = 0xca;                                             // a record that is not float 64
        cases.Add(marker);
        byte[] ints = Encode(new long[] { 1, 2, 3 });
        cases.Add(ints);
        foreach (byte[] bad in cases)
        {
            byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "x", Loc(loc(0), f: "shuffle") } }) } }, comp: "gzip"),
                GzipTests.Compress(bad));
            using var reader = MeldReader.Open(file);
            Assert.Throws<ReconFormatException>(() => reader.GetTable("T").GetDoubles("x"));
        }
    }

    [Fact]
    public void InvalidTransformsRefuseOnlyTheirVariable()
    {
        byte[] file = Meld(loc => Header(new ReconMap
            {
                { "T", Table(new ReconMap { { "x", Loc(loc(0)) }, { "bad", Loc(loc(0), "aff(1;2)") }, { "spaces", Loc(loc(0), "   ") }, { "num", new ReconMap { { "i", loc(0).Offset }, { "l", loc(0).Length }, { "t", 5L } } } }) },
            }), Encode(X));
        using var reader = MeldReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Equal("aff(1;2)", Assert.Throws<InvalidTransformException>(() => t.GetDoubles("bad")).Transform);
        Assert.Throws<InvalidTransformException>(() => t.GetValues("bad"));
        Assert.Throws<InvalidTransformException>(() => t.GetValues("num"));
        Assert.Equal("aff(1;2)", t.GetTransform("bad"));
        Assert.Null(t.GetTransform("spaces"));
        Assert.Equal(X, t.GetDoubles("spaces"));
        Assert.Equal(X, t.GetDoubles("x"));
    }

    [Fact]
    public void BlocksLargerThanTheLimitAreRefused()
    {
        double[] big = new double[1000];
        using var reader = MeldReader.Open(Basic("gzip", b => GzipTests.Compress(Encode(big))), new ReconReaderOptions { MaxBlockSize = 2000 });
        Assert.Contains("MaxBlockSize", Assert.Throws<ReconFormatException>(() => reader.GetTable("T").GetDoubles("x")).Message);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReconReaderOptions { MaxBlockSize = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ReconReaderOptions { CacheSize = -1 });
    }

    [Fact]
    public void HeaderErrors()
    {
        Assert.Throws<ReconTruncatedException>(() => MeldReader.Open(System.Text.Encoding.ASCII.GetBytes("recon:meld:v01\0\0")));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(System.Text.Encoding.ASCII.GetBytes("recon:wall:v01\0\0\0\0")));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(Array.Empty<byte>()));
        byte[] noMap = Meld(_ => new ReconMap(), Array.Empty<byte[]>());
        noMap[Recon.HeaderOffset] = 0x90; // an empty array, not a map
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(noMap));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(Meld(_ => new ReconMap { { "tabs", "no" } })));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(Meld(_ => new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap { { "toff", new ReconMap() } } } } } })));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(Meld(_ => new ReconMap { { "fmeta", 3L } })));
        // Absent tabs and objs are empty (3)
        using var empty = MeldReader.Open(Meld(_ => new ReconMap { { "fmeta", null }, { "future", 1L } }));
        Assert.Empty(empty.Tables);
        Assert.Empty(empty.Objects);
        Assert.Empty(empty.Metadata);
    }

    [Fact]
    public void DisposingClosesOwnedSourcesOnly()
    {
        var owned = new CountingSource(Basic());
        var reader = MeldReader.Open(owned);
        ReconTable t = reader.GetTable("T");
        reader.Dispose();
        Assert.True(owned.Disposed);
        Assert.Throws<ObjectDisposedException>(() => t.GetDoubles("x"));
        Assert.Throws<ObjectDisposedException>(() => reader.GetObject("o").GetFields());

        var kept = new CountingSource(Basic());
        using (var r = MeldReader.Open(kept, new ReconReaderOptions { LeaveOpen = true })) r.GetTable("T").GetDoubles("x");
        Assert.False(kept.Disposed);

        // A source that is not a meld is disposed when opening fails, unless left open
        var bad = new CountingSource(new byte[40]);
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(bad));
        Assert.True(bad.Disposed);
    }

    [Fact]
    public void Streams()
    {
        byte[] file = Basic("gzip", GzipTests.Compress);
        var trickle = new TrickleStream(file);
        using (var reader = MeldReader.Open(trickle)) Assert.Equal(X, reader.GetTable("T").GetDoubles("x"));
        Assert.True(trickle.Disposed);
        using (var reader = (MeldReader)ReconReader.Open(new TrickleStream(file))) Assert.Equal(X, reader.GetTable("T").GetDoubles("x"));
        var seekable = new MemoryStream(file);
        using (var reader = ReconReader.Open(seekable, new ReconReaderOptions { LeaveOpen = true })) Assert.Equal(X, reader.GetTable("T").GetDoubles("x"));
        Assert.True(seekable.CanRead);
    }

    [Fact]
    public async Task Asynchronously()
    {
        using var reader = await MeldReader.OpenAsync(RandomAccessSource.FromBytes(Basic("gzip", GzipTests.Compress)));
        ReconTable t = reader.GetTable("T");
        Assert.Equal(X.Select(v => -v), await t.GetDoublesAsync("neg"));
        Assert.Equal(4L, (await t.GetValuesAsync("n"))[3]);
        Assert.Equal("text", (await reader.GetObject("o").GetFieldsAsync())["b"]);
        await Assert.ThrowsAsync<MissingDataException>(async () =>
        {
            byte[] file = Meld(_ => Header(new ReconMap { { "T", Table(new ReconMap { { "x", new ReconMap { { "i", "____" }, { "l", "____" } } } }) } }));
            using var r = await ReconReader.OpenAsync(RandomAccessSource.FromBytes(file));
            await r.GetTable("T").GetDoublesAsync("x");
        });
    }

    [Fact]
    public void OverHttpEachBlockIsOneRequest()
    {
        double[] big = Enumerable.Range(0, 20_000).Select(i => i * 0.25).ToArray(); // 180 KB: past the 64 KiB prefetch
        byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "a", Loc(loc(0)) }, { "b", Loc(loc(1)) }, { "c", Loc(loc(1), "inv") } }) } }),
            Encode(big), Encode(Enumerable.Reverse(big).ToArray()));
        using var server = new TestHttpServer(file);
        using var reader = ReconReader.Open(server.Uri);
        Assert.Equal(1, server.RequestCount); // the header, in the prefetch
        ReconTable t = reader.GetTable("T");
        Assert.Equal(big, t.GetDoubles("a"));
        Assert.Equal(2, server.RequestCount);
        Assert.Equal(Enumerable.Reverse(big), t.GetDoubles("b"));
        Assert.Equal(Enumerable.Reverse(big).Select(v => -v), t.GetDoubles("c"));
        Assert.Equal(3, server.RequestCount);
    }

    [Fact]
    public void SafeFromSeveralThreads()
    {
        double[] y = Enumerable.Range(0, 5000).Select(i => i * 1.5).ToArray();
        byte[] file = Meld(loc => Header(new ReconMap { { "T", Table(new ReconMap { { "y", Loc(loc(0)) }, { "z", Loc(loc(0), "inv") } }) } }, comp: "gzip"),
            GzipTests.Compress(Encode(y)));
        using var reader = MeldReader.Open(file, new ReconReaderOptions { CacheSize = 50_000 });
        ReconTable t = reader.GetTable("T");
        Parallel.For(0, 200, i =>
        {
            if (i % 10 == 0) reader.ClearCache();
            double[] r = t.GetDoubles(i % 2 == 0 ? "y" : "z");
            Assert.Equal(i % 2 == 0 ? y[4999] : -y[4999], r[4999]);
        });
    }

    [Fact]
    public void Fixtures()
    {
        // Shared blocks in a fixture are read once
        using var reader = MeldReader.Open(TestData.Fixture("meld-gzip-shuffle/shuffle.mld"));
        foreach (ReconTable t in reader.Tables)
        {
            foreach (string v in t.Variables) Assert.True(t.IsAvailable(v));
        }
    }
}

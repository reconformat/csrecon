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

public sealed class WallReaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "csrecon-wall-" + Guid.NewGuid().ToString("N"));

    public WallReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static ReconMap BasicHeader() => new()
    {
        { "fmeta", new ReconMap { { "tool", "test" } } },
        { "tabs", new ReconMap
            {
                { "T", new ReconMap
                    {
                        { "sigs", new object?[] { "t", "x" } },
                        { "als", new ReconMap
                            {
                                { "negX", new ReconMap { { "s", "x" }, { "t", "inv" } } },
                                { "xAgain", new ReconMap { { "s", "x" } } },
                                { "lost", new ReconMap { { "s", "nothing" } } },
                                { "ofAlias", new ReconMap { { "s", "negX" } } },
                            } },
                        { "vmeta", new ReconMap { { "x", new ReconMap { { "units", "m" } } } } },
                    } },
                { "U", new ReconMap { { "sigs", new object?[] { "v" } } } },
            } },
        { "objs", new ReconMap { { "o", null }, { "p", new ReconMap { { "k", 1L } } } } },
    };

    private static byte[] Basic() => Wall(BasicHeader(),
        One("T", new object?[] { 0.0, 1.5 }),
        One("o", new ReconMap { { "a", 1L }, { "b", new ReconMap { { "deep", 1L } } } }),
        One("U", new object?[] { "first" }),
        One("unknown", 5L),
        One("T", new object?[] { 0.5, 2.5 }),
        One("o", new ReconMap { { "b", new ReconMap { { "other", 2L } } }, { "c", null } }),
        One("T", new object?[] { 1.0, -1.0 }));

    [Fact]
    public void ReadsRowsAliasesAndObjects()
    {
        using var reader = WallReader.Open(Basic());
        Assert.Equal(ReconFileFormat.Wall, reader.Format);
        Assert.False(reader.IsTruncated);
        Assert.Equal("test", reader.Metadata["tool"]);
        var t = (WallTable)reader.GetTable("T");
        Assert.Equal(new[] { "t", "x", "negX", "xAgain", "lost", "ofAlias" }, t.Variables);
        Assert.Equal(new[] { "t", "x" }, t.Signals);
        Assert.Equal(new[] { "negX", "xAgain", "lost", "ofAlias" }, t.Aliases);
        Assert.Equal(3, t.RowCount);
        Assert.Equal(new[] { 0.0, 0.5, 1.0 }, t.GetDoubles("t"));
        Assert.Equal(new[] { -1.5, -2.5, 1.0 }, t.GetDoubles("negX"));
        Assert.Equal(new object?[] { 1.5, 2.5, -1.0 }, t.GetValues("xAgain"));
        Assert.Equal("inv", t.GetTransform("negX"));
        Assert.Equal("m", t.GetVariableMetadata("x")["units"]);

        Assert.True(t.TryGetAlias("negX", out string? s));
        Assert.Equal("x", s);
        Assert.False(t.TryGetAlias("x", out _));

        // 5.2.1: an alias of no signal, or of an alias, has no data
        Assert.False(t.IsAvailable("lost"));
        Assert.False(t.IsAvailable("ofAlias"));
        Assert.Throws<MissingDataException>(() => t.GetValues("lost"));
        Assert.Throws<MissingDataException>(() => t.GetDoubles("ofAlias"));

        Assert.Equal(new object?[] { "first" }, reader.GetTable("U").GetValues("v"));

        // 5.1.5: field by field in file order; nested maps are replaced, nil is a value
        ReconMap o = reader.GetObject("o").GetFields();
        Assert.Equal(new object?[] { "a", "b", "c" }, o.Keys);
        Assert.Equal(1L, o["a"]);
        Assert.Equal(2L, ((ReconMap)o["b"]!)["other"]);
        Assert.False(((ReconMap)o["b"]!).ContainsKey("deep"));
        Assert.True(o.ContainsKey("c"));
        Assert.Null(o["c"]);
        Assert.Empty(reader.GetObject("o").Metadata);
        Assert.Equal(1L, reader.GetObject("p").Metadata["k"]);
        Assert.Empty(reader.GetObject("p").GetFields());

        // The caller's own copy
        ((ReconMap)o["b"]!).Set("other", 99L);
        Assert.Equal(2L, ((ReconMap)reader.GetObject("o").GetFields()["b"]!)["other"]);
    }

    [Fact]
    public void ColumnsKeepTheirTypes()
    {
        byte[] file = Wall(new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap { { "sigs", new object?[] { "a", "b", "c" } } } } } }, { "objs", new ReconMap() } },
            One("T", new object?[] { 1.5, 0.5f, true }),
            One("T", new object?[] { 2L, 1.5f, false }),
            One("T", new object?[] { 0.25f, 2L, null }));
        using var reader = WallReader.Open(file);
        ReconTable t = reader.GetTable("T");
        Assert.Equal(new object?[] { 1.5, 2L, 0.25f }, t.GetValues("a"));
        Assert.Equal(new object?[] { 0.5f, 1.5f, 2L }, t.GetValues("b"));
        Assert.Equal(new object?[] { true, false, null }, t.GetValues("c"));
        Assert.Equal(new[] { 1.5, 2.0, 0.25 }, t.GetDoubles("a"));
        Assert.Throws<ReconFormatException>(() => t.GetDoubles("c"));
    }

    [Fact]
    public void EveryTruncationGivesTheCompleteRows()
    {
        byte[] file = Basic();
        using var full = WallReader.Open(file);
        var allT = full.GetTable("T").GetDoubles("x");
        int headerEnd = Recon.HeaderOffset + (int)BigEndian.ReadUInt32(file, Recon.IdentifierLength);
        var boundaries = new HashSet<int>();
        for (int p = headerEnd; p <= file.Length; p += 4 + (int)BigEndian.ReadUInt32(file, p))
        {
            boundaries.Add(p);
            if (p == file.Length) break;
        }
        for (int n = 0; n <= file.Length; n++)
        {
            byte[] cut = file.Take(n).ToArray();
            if (n < headerEnd)
            {
                Assert.ThrowsAny<ReconFormatException>(() => WallReader.Open(cut));
                continue;
            }
            using var reader = WallReader.Open(cut);
            Assert.Equal(!boundaries.Contains(n), reader.IsTruncated);
            var t = (WallTable)reader.GetTable("T");
            double[] x = t.GetDoubles("x");
            Assert.Equal(allT.Take(x.Length), x);
            Assert.Equal(x.Length, t.GetDoubles("t").Length);
            Assert.Equal(x.Length, t.RowCount);
        }
    }

    [Fact]
    public void AnUndecodableEntryStopsReading()
    {
        using var file = new MemoryStream();
        byte[] start = Wall(BasicHeader(), One("T", new object?[] { 0.0, 1.0 }));
        file.Write(start, 0, start.Length);
        WallEntry(file, new byte[] { 0xc1 });                                   // not msgpack
        WallEntry(file, Encode(One("T", new object?[] { 2.0, 3.0 })));
        using var reader = WallReader.Open(file.ToArray());
        Assert.True(reader.IsTruncated);
        Assert.Equal(new[] { 1.0 }, reader.GetTable("T").GetDoubles("x"));

        // An empty entry (legacy-crecon-broken-wall) and one with bytes after its value, too
        foreach (byte[] bad in new[] { Array.Empty<byte>(), Encode(One("T", new object?[] { 2.0, 3.0 })).Concat(new byte[] { 0xc0 }).ToArray() })
        {
            using var f = new MemoryStream();
            f.Write(start, 0, start.Length);
            WallEntry(f, bad);
            using var r = WallReader.Open(f.ToArray());
            Assert.True(r.IsTruncated);
            Assert.Equal(1, ((WallTable)r.GetTable("T")).RowCount);
        }
    }

    [Fact]
    public void EntriesThatBreakTheFormatAreRefused()
    {
        ReconMap h = BasicHeader();
        Assert.Contains("5.1.1", Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(h, new ReconMap { { "T", new object?[] { 1.0, 2.0 } }, { "U", new object?[] { 1.0 } } }))).Message);
        Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(h, 5L)));
        Assert.Contains("5.1.2", Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(h, One("T", new object?[] { 1.0 })))).Message);
        Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(h, One("T", 1.0))));
        Assert.Contains("5.1.3", Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(h, One("o", new object?[] { 1L })))).Message);
        // Keys that are not names of anything are ignored
        using var r = WallReader.Open(Wall(h, new ReconMap { { 3L, 4L } }, One("nobody", null)));
        Assert.False(r.IsTruncated);
    }

    [Fact]
    public void HeaderErrors()
    {
        Assert.Throws<ReconFormatException>(() => WallReader.Open(System.Text.Encoding.ASCII.GetBytes("recon:meld:v01\0\0\0\0")));
        Assert.Throws<ReconFormatException>(() => WallReader.Open(System.Text.Encoding.ASCII.GetBytes("recon:wx")));
        Assert.Throws<ReconTruncatedException>(() => WallReader.Open(System.Text.Encoding.ASCII.GetBytes("recon:wall")));
        Assert.Throws<ReconTruncatedException>(() => WallReader.Open(Array.Empty<byte>()));
        Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap() } } } })));
        Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap { { "sigs", new object?[] { 1L } } } } } } })));
        Assert.Throws<ReconFormatException>(() => WallReader.Open(Wall(new ReconMap { { "objs", new ReconMap { { "o", 5L } } } })));
        byte[] cutHeader = Wall(BasicHeader()).Take(40).ToArray();
        Assert.Throws<ReconTruncatedException>(() => WallReader.Open(cutHeader));
        using var empty = WallReader.Open(Wall(new ReconMap()));
        Assert.Empty(empty.Tables);
        Assert.False(empty.IsTruncated);
    }

    [Fact]
    public void EntriesLargerThanTheLimit()
    {
        var big = new double[1000];
        byte[] file = Wall(new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap { { "sigs", new object?[] { "a" } } } } } } },
            One("T", new object?[] { 1.0 }), One("T", new object?[] { big }));
        var options = new ReconReaderOptions { MaxBlockSize = 1000 };
        Assert.Contains("MaxBlockSize", Assert.Throws<ReconFormatException>(() => WallReader.Open(file, options)).Message);
        Assert.Throws<ReconFormatException>(() => WallReader.Open(new TrickleStream(file, 100), options));
        // Cut inside it, it is only a truncated last entry
        using var cut = WallReader.Open(new TrickleStream(file.Take(file.Length - 10).ToArray(), 100), options);
        Assert.True(cut.IsTruncated);
        Assert.Equal(1, ((WallTable)cut.GetTable("T")).RowCount);
        using var bigEnough = WallReader.Open(file);
        Assert.Equal(2, ((WallTable)bigEnough.GetTable("T")).RowCount);
    }

    [Fact]
    public void SourcesAndStreams()
    {
        ReconMap header = BasicHeader();
        var als = (ReconMap)((ReconMap)((ReconMap)header["tabs"]!)["T"]!)["als"]!;
        var good = new ReconMap { { "negX", als["negX"] }, { "xAgain", als["xAgain"] } };
        ((ReconMap)((ReconMap)header["tabs"]!)["T"]!).Set("als", good);
        byte[] file = Wall(header, One("T", new object?[] { 0.0, 1.5 }), One("o", new ReconMap { { "a", 1L } }), One("T", new object?[] { 0.5, 2.5 }), One("T", new object?[] { 1.0, -1.0 }));
        string path = Path.Combine(_dir, "basic.wll");
        File.WriteAllBytes(path, file);
        var expected = Canonical.Of(WallReader.Open(file));
        using (var r = WallReader.Open(path)) Assert.Empty(Canonical.Compare(expected, Canonical.Of(r)));
        using (var r = ReconReader.Open(path)) Assert.Empty(Canonical.Compare(expected, Canonical.Of(r)));
        var trickle = new TrickleStream(file, 3);
        using (var r = WallReader.Open(trickle)) Assert.Empty(Canonical.Compare(expected, Canonical.Of(r)));
        Assert.True(trickle.Disposed);
        using (var r = ReconReader.Open(new TrickleStream(file, 5))) Assert.Empty(Canonical.Compare(expected, Canonical.Of(r)));
        var source = new CountingSource(file);
        using (var r = WallReader.Open(source)) Assert.Empty(Canonical.Compare(expected, Canonical.Of(r)));
        Assert.True(source.Disposed); // read once at opening, then closed
        var kept = new CountingSource(file);
        using (var r = WallReader.Open(kept, new ReconReaderOptions { LeaveOpen = true })) Assert.Equal(3, ((WallTable)r.GetTable("T")).RowCount);
        Assert.False(kept.Disposed);
    }

    [Fact]
    public async Task Asynchronously()
    {
        byte[] file = Basic();
        using var r1 = await WallReader.OpenAsync(RandomAccessSource.FromBytes(file));
        Assert.Equal(new[] { -1.5, -2.5, 1.0 }, await r1.GetTable("T").GetDoublesAsync("negX"));
        Assert.Equal(1L, (await r1.GetObject("o").GetFieldsAsync())["a"]);
        using var r2 = await WallReader.OpenAsync(new TrickleStream(file, 11));
        Assert.Equal(3, ((WallTable)r2.GetTable("T")).RowCount);
        using var r3 = await ReconReader.OpenAsync(RandomAccessSource.FromBytes(file));
        Assert.IsType<WallReader>(r3);
    }

    [Fact]
    public void AFileStillBeingWritten()
    {
        string path = Path.Combine(_dir, "growing.wll");
        byte[] file = Basic();
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        writer.Write(file, 0, file.Length - 5);
        writer.Flush();
        using (var r = WallReader.Open(path))
        {
            Assert.True(r.IsTruncated);
            Assert.Equal(2, ((WallTable)r.GetTable("T")).RowCount);
        }
        writer.Write(file, file.Length - 5, 5);
        writer.Flush();
        using (var r = WallReader.Open(path))
        {
            Assert.False(r.IsTruncated);
            Assert.Equal(3, ((WallTable)r.GetTable("T")).RowCount);
        }
    }

    [Fact]
    public void OverHttp()
    {
        double[] many = Enumerable.Range(0, 30_000).Select(i => (double)i).ToArray();
        byte[] file = Wall(new ReconMap { { "tabs", new ReconMap { { "T", new ReconMap { { "sigs", new object?[] { "a" } } } } } } },
            many.Select(v => (object?)One("T", new object?[] { v })).ToArray());
        using var server = new TestHttpServer(file);
        using var reader = ReconReader.Open(server.Uri);
        Assert.Equal(many, reader.GetTable("T").GetDoubles("a"));
    }

    [Fact]
    public void DisposedReadersRefuse()
    {
        var reader = WallReader.Open(Basic());
        ReconTable t = reader.GetTable("T");
        reader.Dispose();
        Assert.Throws<ObjectDisposedException>(() => t.GetDoubles("x"));
        Assert.Throws<ObjectDisposedException>(() => reader.GetObject("o").GetFields());
    }
}

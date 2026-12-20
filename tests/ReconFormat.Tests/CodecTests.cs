// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ReconFormat.Codecs;
using Xunit;

namespace ReconFormat.Tests;

public sealed class Bzip2Tests
{
    private const int Max = 64 * 1024 * 1024;

    public static IEnumerable<object[]> Cases()
    {
        var cases = (List<object?>)Canonical.ParseJson(File.ReadAllText(TestData.Bzip2("cases.json")))!;
        foreach (Dictionary<string, object?> c in cases.Cast<Dictionary<string, object?>>())
        {
            yield return new object[] { (string)c["name"]!, (long)c["length"]!, (string)c["sha256"]! };
        }
    }

    internal static byte[] Decode(byte[] data, int max = Max)
    {
        byte[] buffer = Bzip2.Decompress(data, 0, data.Length, max, out int length);
        var result = new byte[length];
        Buffer.BlockCopy(buffer, 0, result, 0, length);
        return result;
    }

    private static string Sha256(byte[] data)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(data).Select(b => b.ToString("x2")));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void DecodesWhatLibbzip2Wrote(string name, long length, string sha256)
    {
        byte[] output = Decode(File.ReadAllBytes(TestData.Bzip2(name + ".bz2")));
        Assert.Equal(length, output.Length);
        Assert.Equal(sha256, Sha256(output));
    }

    private static byte[] Vector(string name) => File.ReadAllBytes(TestData.Bzip2(name + ".bz2"));

    [Theory]
    [InlineData("hello")]
    [InlineData("run-259")]
    [InlineData("concatenated")]
    [InlineData("empty")]
    public void EveryTruncationIsRefused(string name)
    {
        byte[] data = Vector(name);
        // Cut right after a stream, the rest is complete bzip2
        int second = name == "concatenated" ? Encoding.ASCII.GetString(data).IndexOf("BZh", 1, StringComparison.Ordinal) : -1;
        for (int n = 0; n < data.Length; n++)
        {
            if (n == second) continue;
            Assert.Throws<ReconFormatException>(() => Decode(data.Take(n).ToArray()));
        }
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("all-bytes")]
    [InlineData("concatenated")]
    public void FlippedBitsAreRefusedOrHarmless(string name)
    {
        byte[] data = Vector(name);
        byte[] expected = Decode(data);
        for (int i = 0; i < data.Length; i++)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                byte[] damaged = (byte[])data.Clone();
                damaged[i] ^= (byte)(1 << bit);
                try
                {
                    // Only padding bits at the end of a stream can change without the CRCs noticing
                    Assert.Equal(expected, Decode(damaged));
                }
                catch (ReconFormatException)
                {
                }
            }
        }
    }

    [Fact]
    public void BytesAfterTheLastStreamAreRefused()
    {
        byte[] data = Vector("hello");
        Assert.Throws<ReconFormatException>(() => Decode(data.Concat(new byte[] { 0 }).ToArray()));
        Assert.Throws<ReconFormatException>(() => Decode(data.Concat(Encoding.ASCII.GetBytes("BZh9")).ToArray()));
        Assert.Throws<ReconFormatException>(() => Decode(Encoding.ASCII.GetBytes("not bzip2")));
        Assert.Throws<ReconFormatException>(() => Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void OutputIsBounded()
    {
        byte[] bomb = Vector("zeros-multiblock"); // 49 bytes → 2 MB
        Assert.Equal(2_000_000, Decode(bomb).Length);
        Assert.Equal(2_000_000, Decode(bomb, 2_000_000).Length);
        var e = Assert.Throws<ReconFormatException>(() => Decode(bomb, 1_999_999));
        Assert.Contains("MaxBlockSize", e.Message);
        Assert.Throws<ReconFormatException>(() => Decode(Vector("random-level-1"), 100_000));
    }

    [Fact]
    public void RandomisedBlocksAreRefused()
    {
        byte[] data = Vector("hello");
        // BZh9 (4), block magic (6), block CRC (4), then the randomised bit
        data[14] |= 0x80;
        var e = Assert.Throws<ReconFormatException>(() => Decode(data));
        Assert.Contains("randomised", e.Message);
    }

    [Fact]
    public void BadLevelIsRefused()
    {
        byte[] data = Vector("hello");
        data[3] = (byte)'0';
        Assert.Throws<ReconFormatException>(() => Decode(data));
    }
}

public sealed class GzipTests
{
    private const int Max = 64 * 1024 * 1024;

    /// <summary>A member holding nothing (GZipStream writes no bytes at all when given none).</summary>
    internal static readonly byte[] EmptyMember = { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 255, 3, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    internal static byte[] Compress(byte[] data)
    {
        if (data.Length == 0) return (byte[])EmptyMember.Clone();
        using var output = new MemoryStream();
        using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true)) gz.Write(data, 0, data.Length);
        return output.ToArray();
    }

    internal static byte[] RawDeflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var d = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true)) d.Write(data, 0, data.Length);
        return output.ToArray();
    }

    internal static byte[] Decode(byte[] data, int max = Max)
    {
        byte[] buffer = Gzip.Decompress(data, 0, data.Length, max, out int length);
        var result = new byte[length];
        Buffer.BlockCopy(buffer, 0, result, 0, length);
        return result;
    }

    private static byte[] Text(int n) => Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, n).Select(i => "row " + i + ";")));

    [Fact]
    public void OneMember()
    {
        foreach (int n in new[] { 0, 1, 10, 1000, 100_000 })
        {
            byte[] data = Text(n);
            Assert.Equal(data, Decode(Compress(data)));
        }
        var random = new byte[300_000];
        new Random(5).NextBytes(random);
        Assert.Equal(random, Decode(Compress(random)));
    }

    [Fact]
    public void EveryMember()
    {
        // .NET Framework's GZipStream would stop after the first
        byte[] a = Text(100), b = Text(3000), c = Array.Empty<byte>();
        byte[] all = Compress(a).Concat(Compress(b)).Concat(Compress(c)).Concat(Compress(a)).ToArray();
        Assert.Equal(a.Concat(b).Concat(c).Concat(a).ToArray(), Decode(all));
        // Two identical members: the first member's trailer matches the last one's
        byte[] twice = Compress(a).Concat(Compress(a)).ToArray();
        Assert.Equal(a.Concat(a).ToArray(), Decode(twice));
    }

    [Fact]
    public void ZeroPaddingIsSkippedOtherBytesRefused()
    {
        byte[] data = Text(50);
        byte[] gz = Compress(data);
        Assert.Equal(data, Decode(gz.Concat(new byte[7]).ToArray()));
        Assert.Equal(data.Concat(data).ToArray(), Decode(gz.Concat(new byte[3]).Concat(gz).ToArray()));
        Assert.Throws<ReconFormatException>(() => Decode(gz.Concat(new byte[] { 1 }).ToArray()));
        Assert.Throws<ReconFormatException>(() => Decode(gz.Concat(new byte[] { 0x1f, 0x8b }).ToArray()));
        Assert.Throws<ReconFormatException>(() => Decode(Encoding.ASCII.GetBytes("plain")));
        Assert.Throws<ReconFormatException>(() => Decode(Array.Empty<byte>()));
    }

    [Fact]
    public void HeaderFields()
    {
        byte[] data = Text(20);
        byte[] deflate = RawDeflate(data);
        uint crc = Crc32.Gzip(data, 0, data.Length);
        var gz = new List<byte> { 0x1f, 0x8b, 8, 4 | 8 | 16 | 2, 0, 0, 0, 0, 0, 255 };
        gz.AddRange(new byte[] { 3, 0, 1, 2, 3 });              // FEXTRA
        gz.AddRange(Encoding.ASCII.GetBytes("name.bin\0"));    // FNAME
        gz.AddRange(Encoding.ASCII.GetBytes("a comment\0"));   // FCOMMENT
        gz.AddRange(new byte[] { 0x12, 0x34 });                // FHCRC (not checked, as Python)
        gz.AddRange(deflate);
        gz.AddRange(BitConverter.GetBytes(crc));
        gz.AddRange(BitConverter.GetBytes((uint)data.Length));
        Assert.Equal(data, Decode(gz.ToArray()));

        byte[] bad = gz.ToArray();
        bad[2] = 7; // not deflate
        Assert.Throws<ReconFormatException>(() => Decode(bad));
    }

    [Fact]
    public void TrailerIsChecked()
    {
        byte[] gz = Compress(Text(30));
        byte[] crc = (byte[])gz.Clone();
        crc[crc.Length - 8] ^= 1;
        Assert.Contains("CRC", Assert.Throws<ReconFormatException>(() => Decode(crc)).Message);
        byte[] size = (byte[])gz.Clone();
        size[size.Length - 4] ^= 1;
        Assert.Throws<ReconFormatException>(() => Decode(size));
    }

    [Fact]
    public void EveryTruncationIsRefused()
    {
        byte[] gz = Compress(Text(40)).Concat(Compress(Text(5))).ToArray();
        for (int n = 0; n < gz.Length; n++)
        {
            byte[] cut = gz.Take(n).ToArray();
            // Cut right after the first member it is a complete gzip file
            if (n == Compress(Text(40)).Length) continue;
            Assert.Throws<ReconFormatException>(() => Decode(cut));
        }
    }

    [Fact]
    public void FlippedBitsAreRefusedOrHarmless()
    {
        byte[] data = Text(60);
        byte[] gz = Compress(data);
        for (int i = 0; i < gz.Length; i++)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                byte[] damaged = (byte[])gz.Clone();
                damaged[i] ^= (byte)(1 << bit);
                try
                {
                    // Header bytes such as MTIME, XFL and OS can change harmlessly
                    Assert.Equal(data, Decode(damaged));
                }
                catch (ReconFormatException)
                {
                }
            }
        }
    }

    [Fact]
    public void OutputIsBounded()
    {
        byte[] zeros = new byte[10_000_000];
        byte[] bomb = Compress(zeros);
        Assert.True(bomb.Length < 20_000);
        Assert.Equal(zeros.Length, Decode(bomb).Length);
        var e = Assert.Throws<ReconFormatException>(() => Decode(bomb, 1_000_000));
        Assert.Contains("MaxBlockSize", e.Message);
        Assert.Equal(zeros.Length, Decode(bomb, zeros.Length).Length);
    }

    [Fact]
    public void Crc32MatchesKnownValues()
    {
        byte[] check = Encoding.ASCII.GetBytes("123456789");
        Assert.Equal(0xCBF43926u, Crc32.Gzip(check, 0, check.Length));
        uint c = 0xFFFFFFFFu;
        foreach (byte b in check) c = Crc32.Bzip2Update(c, b);
        Assert.Equal(0xFC891918u, ~c);
    }
}

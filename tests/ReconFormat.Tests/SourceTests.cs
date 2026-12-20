// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ReconFormat.IO;
using Xunit;

namespace ReconFormat.Tests;

public sealed class SourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "csrecon-tests-" + Guid.NewGuid().ToString("N"));

    public SourceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    internal static byte[] Data(int n) => Enumerable.Range(0, n).Select(i => (byte)(i * 7)).ToArray();

    internal static void CheckContract(RandomAccessSource source, byte[] data)
    {
        Assert.Equal(data.Length, source.GetLength());
        Assert.Equal(data.Skip(3).Take(5), source.Read(3, 5));
        Assert.Equal(data.Skip(data.Length - 2), source.Read(data.Length - 2, 10)); // short only at the end
        Assert.Empty(source.Read(data.Length, 4));
        Assert.Empty(source.Read(data.Length + 100, 4));
        Assert.Empty(source.Read(0, 0));
        Assert.Equal(data, source.ReadExactly(0, data.Length));
        var e = Assert.Throws<ReconTruncatedException>(() => source.ReadExactly(data.Length - 2, 3));
        Assert.Contains("ends at byte " + data.Length, e.Message);
        var buffer = new byte[10];
        Assert.Equal(4, source.Read(1, buffer, 6, 4));
        Assert.Equal(data.Skip(1).Take(4), buffer.Skip(6));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Read(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Read(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Read(0, buffer, 8, 3));
        Assert.Throws<ArgumentNullException>(() => source.Read(0, null!, 0, 0));
    }

    internal static async Task CheckContractAsync(RandomAccessSource source, byte[] data)
    {
        Assert.Equal(data.Length, await source.GetLengthAsync());
        Assert.Equal(data.Skip(3).Take(5), await source.ReadAsync(3, 5));
        Assert.Equal(data.Skip(data.Length - 2), await source.ReadAsync(data.Length - 2, 10));
        Assert.Empty(await source.ReadAsync(data.Length, 4));
        Assert.Equal(data, await source.ReadExactlyAsync(0, data.Length));
        await Assert.ThrowsAsync<ReconTruncatedException>(() => source.ReadExactlyAsync(data.Length - 2, 3));
    }

    [Fact]
    public async Task Bytes()
    {
        byte[] data = Data(100);
        using var source = RandomAccessSource.FromBytes(data);
        CheckContract(source, data);
        await CheckContractAsync(source, data);

        using var part = RandomAccessSource.FromBytes(data, 10, 20);
        Assert.Equal(20, part.GetLength());
        Assert.Equal(data.Skip(10).Take(20), part.Read(0, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => RandomAccessSource.FromBytes(data, 90, 20));
    }

    [Fact]
    public async Task Stream()
    {
        byte[] data = Data(100);
        using var source = RandomAccessSource.FromStream(new MemoryStream(data));
        CheckContract(source, data);
        await CheckContractAsync(source, data);
    }

    [Fact]
    public void StreamMustSeekAndIsDisposedUnlessLeftOpen()
    {
        Assert.Throws<ArgumentException>(() => RandomAccessSource.FromStream(new NonSeekable()));
        var ms = new MemoryStream(Data(10));
        RandomAccessSource.FromStream(ms, leaveOpen: true).Dispose();
        Assert.True(ms.CanRead);
        RandomAccessSource.FromStream(ms).Dispose();
        Assert.False(ms.CanRead);
    }

    [Fact]
    public void StreamThatGrowsIsSeenToGrow()
    {
        var ms = new MemoryStream();
        ms.Write(Data(10), 0, 10);
        using var source = RandomAccessSource.FromStream(ms, leaveOpen: true);
        Assert.Equal(10, source.GetLength());
        Assert.Empty(source.Read(10, 5));
        ms.Seek(0, SeekOrigin.End);
        ms.Write(new byte[] { 1, 2, 3 }, 0, 3);
        Assert.Equal(13, source.GetLength());
        Assert.Equal(new byte[] { 1, 2, 3 }, source.Read(10, 5));
    }

    [Fact]
    public async Task File()
    {
        byte[] data = Data(5000);
        string path = Path.Combine(_dir, "a.bin");
        System.IO.File.WriteAllBytes(path, data);
        using var source = RandomAccessSource.FromFile(path);
        CheckContract(source, data);
        await CheckContractAsync(source, data);
        Assert.Throws<FileNotFoundException>(() => RandomAccessSource.FromFile(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void FileBeingWrittenCanBeRead()
    {
        // A simulation still writing its wall holds the file open for writing
        string path = Path.Combine(_dir, "growing.wll");
        using var writer = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        writer.Write(Data(10), 0, 10);
        writer.Flush();
        using var source = RandomAccessSource.FromFile(path);
        Assert.Equal(10, source.GetLength());
        writer.Write(new byte[] { 9, 9 }, 0, 2);
        writer.Flush();
        Assert.Equal(12, source.GetLength());
        Assert.Equal(new byte[] { 9, 9 }, source.Read(10, 2));
    }

    [Fact]
    public void ConcurrentReadsGetTheirOwnBytes()
    {
        byte[] data = Data(1 << 16);
        string path = Path.Combine(_dir, "b.bin");
        System.IO.File.WriteAllBytes(path, data);
        using var source = RandomAccessSource.FromFile(path);
        Parallel.For(0, 2000, i =>
        {
            int offset = (i * 7919) % (data.Length - 100);
            byte[] got = source.Read(offset, 100);
            Assert.Equal(data.Skip(offset).Take(100), got);
        });
    }

    [Fact]
    public void DisposedSourcesRefuseReads()
    {
        var source = RandomAccessSource.FromBytes(Data(10));
        source.Dispose();
        source.Dispose(); // twice is fine
        Assert.Throws<ObjectDisposedException>(() => source.Read(0, 1));
        var stream = RandomAccessSource.FromStream(new MemoryStream(Data(10)));
        stream.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stream.GetLength());
    }

    private sealed class NonSeekable : MemoryStream
    {
        public override bool CanSeek => false;
    }
}

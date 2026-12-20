// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ReconFormat.IO;
using ReconFormat.Msgpack;

namespace ReconFormat.Tests;

/// <summary>Builds small wall and meld files byte by byte for the reader tests.</summary>
internal static class TestFiles
{
    /// <summary>A block's location, for a header being built.</summary>
    internal delegate (long Offset, long Length) Locator(int block);

    /// <summary>
    /// A meld: the header the factory makes (given where each block is), then the
    /// blocks in order. The header is first sized with 9-byte offsets and padded
    /// after with zeros, as jrecon writes.
    /// </summary>
    public static byte[] Meld(Func<Locator, ReconMap> header, params byte[][] blocks)
    {
        byte[] sizing = MsgpackCodec.Encode(header(_ => (1L << 40, 1L << 40)));
        long dataStart = Recon.HeaderOffset + sizing.Length;
        var offsets = new long[blocks.Length];
        long at = dataStart;
        for (int k = 0; k < blocks.Length; k++)
        {
            offsets[k] = at;
            at += blocks[k].Length;
        }
        byte[] real = MsgpackCodec.Encode(header(k => (offsets[k], blocks[k].Length)));
        using var file = new MemoryStream();
        Lead(file, Recon.MeldIdentifier, real.Length);
        file.Write(real, 0, real.Length);
        file.Write(new byte[sizing.Length - real.Length], 0, sizing.Length - real.Length);
        foreach (byte[] b in blocks) file.Write(b, 0, b.Length);
        return file.ToArray();
    }

    /// <summary>A meld header's table: <c>vars</c> and <c>toff</c>.</summary>
    public static ReconMap Table(ReconMap toff, ReconMap? vmeta = null)
    {
        var vars = new List<object?>();
        foreach (var e in toff) vars.Add(e.Key);
        var t = new ReconMap { { "vars", vars.ToArray() }, { "toff", toff } };
        if (vmeta != null) t.Set("vmeta", vmeta);
        return t;
    }

    /// <summary>A <c>toff</c> entry or object location.</summary>
    public static ReconMap Loc((long Offset, long Length) block, string? t = null, object? f = null)
    {
        var m = new ReconMap { { "i", block.Offset }, { "l", block.Length } };
        if (t != null) m.Set("t", t);
        if (f != null) m.Set("f", f);
        return m;
    }

    public static ReconMap Header(ReconMap tabs, ReconMap? objs = null, object? comp = null, bool withComp = false)
    {
        var h = new ReconMap { { "tabs", tabs }, { "objs", objs ?? new ReconMap() } };
        if (withComp || comp != null) h.Set("comp", comp);
        return h;
    }

    public static byte[] Encode(object? value) => MsgpackCodec.Encode(value);

    /// <summary>A shuffled column (CLARIFICATIONS.md 7.7) of float 64s, or float 32s.</summary>
    public static byte[] Shuffle(double[] values, bool float32 = false)
    {
        int n = values.Length;
        var w = new MsgpackWriter();
        w.WriteArrayHeader(n);
        byte[] head = w.ToArray();
        int size = float32 ? 5 : 9;
        var records = new byte[n * size];
        for (int k = 0; k < n; k++)
        {
            var r = new MsgpackWriter();
            if (float32) r.Write((float)values[k]);
            else r.Write(values[k]);
            Buffer.BlockCopy(r.ToArray(), 0, records, k * size, size);
        }
        var result = new byte[head.Length + records.Length];
        Buffer.BlockCopy(head, 0, result, 0, head.Length);
        for (int p = 0; p < size; p++)
        {
            for (int k = 0; k < n; k++) result[head.Length + (p * n) + k] = records[(k * size) + p];
        }
        return result;
    }

    /// <summary>A wall: the header, then each entry (a one-key map) with its length.</summary>
    public static byte[] Wall(ReconMap header, params object?[] entries)
    {
        using var file = new MemoryStream();
        byte[] h = MsgpackCodec.Encode(header);
        Lead(file, Recon.WallIdentifier, h.Length);
        file.Write(h, 0, h.Length);
        foreach (object? e in entries) WallEntry(file, e is byte[] raw ? raw : MsgpackCodec.Encode(e));
        return file.ToArray();
    }

    public static void WallEntry(Stream file, byte[] entry)
    {
        var len = new byte[4];
        len[0] = (byte)(entry.Length >> 24);
        len[1] = (byte)(entry.Length >> 16);
        len[2] = (byte)(entry.Length >> 8);
        len[3] = (byte)entry.Length;
        file.Write(len, 0, 4);
        file.Write(entry, 0, entry.Length);
    }

    private static void Lead(Stream file, string identifier, int headerLength)
    {
        byte[] id = Encoding.ASCII.GetBytes(identifier);
        file.Write(id, 0, id.Length);
        file.WriteByte((byte)(headerLength >> 24));
        file.WriteByte((byte)(headerLength >> 16));
        file.WriteByte((byte)(headerLength >> 8));
        file.WriteByte((byte)headerLength);
    }

    /// <summary>A one-key map: a wall entry.</summary>
    public static ReconMap One(string key, object? value) => new() { { key, value } };
}

/// <summary>A source that counts reads and whether it was disposed.</summary>
internal sealed class CountingSource : RandomAccessSource
{
    private readonly byte[] _data;
    private int _reads;

    public CountingSource(byte[] data) => _data = data;

    public int Reads => _reads;

    public bool Disposed { get; private set; }

    public override long? GetLength() => _data.Length;

    protected override int ReadCore(long offset, byte[] buffer, int index, int count)
    {
        System.Threading.Interlocked.Increment(ref _reads);
        if (offset >= _data.Length) return 0;
        int n = (int)Math.Min(count, _data.Length - offset);
        Buffer.BlockCopy(_data, (int)offset, buffer, index, n);
        return n;
    }

    protected override void Dispose(bool disposing) => Disposed = true;
}

/// <summary>A stream that cannot seek and returns at most a few bytes per read.</summary>
internal sealed class TrickleStream : Stream
{
    private readonly byte[] _data;
    private readonly int _chunk;
    private int _pos;

    public TrickleStream(byte[] data, int chunk = 7)
    {
        _data = data;
        _chunk = chunk;
    }

    public bool Disposed { get; private set; }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int n = Math.Min(Math.Min(count, _chunk), _data.Length - _pos);
        Buffer.BlockCopy(_data, _pos, buffer, offset, n);
        _pos += n;
        return n;
    }

    protected override void Dispose(bool disposing)
    {
        Disposed = true;
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

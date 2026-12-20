// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.IO.Compression;

namespace ReconFormat.Codecs;

/// <summary>
/// Decompresses gzip (RFC 1952): every concatenated member, each header parsed
/// and each trailer (CRC-32 and length) checked here, with only the deflate data
/// inflated by <see cref="DeflateStream"/>.
/// </summary>
/// <remarks>
/// <para>.NET Framework's <see cref="GZipStream"/> stops after the first member,
/// and neither runtime's stream says where a member ends or reports deflate data
/// that is cut short. So the members are walked here. To find where one ends, the
/// deflate data is fed to <see cref="DeflateStream"/> through a stream that hands
/// over the byte just before the expected trailer on its own: if the inflater asks
/// for that byte and then finishes without asking for more, the deflate data ends
/// exactly there. If not (several members, trailing bytes, damage), the member is
/// inflated again one input byte at a time, which gives its exact end.</para>
/// <para>As Python's <c>gzip.decompress</c> (the reference), zero bytes between
/// and after members are skipped; anything else must be another member.</para>
/// </remarks>
internal static class Gzip
{
    /// <summary>Deflate's largest expansion is about 1032:1; this much more is allowed for headers.</summary>
    private const int Slack = 4096;

    /// <summary>
    /// Decompresses a gzip block, refusing to produce more than
    /// <paramref name="maxOutput"/> bytes (and never more than deflate's maximum
    /// ratio allows). Returns the output and its length.
    /// </summary>
    /// <exception cref="ReconFormatException">The block is not complete, valid gzip, or expands past the limit.</exception>
    public static byte[] Decompress(byte[] data, int offset, int count, int maxOutput, out int length)
    {
        long limit = Math.Min(maxOutput, (1032L * count) + Slack);
        var output = new OutputBuffer((int)Math.Min(limit, Math.Max(256L, 4L * count)), (int)limit);
        int pos = offset, end = offset + count;
        if (count < 2 || data[offset] != 0x1f || data[offset + 1] != 0x8b)
        {
            throw new ReconFormatException("A block is not gzip: it does not start 1F 8B (CLARIFICATIONS.md 7.1)");
        }
        while (true)
        {
            int body = ParseHeader(data, pos, end);
            int outStart = output.Length;
            int deflateEnd = Inflate(data, body, end, output);
            if (end - deflateEnd < 8) throw Damaged("it ends inside a member's trailer");
            uint crc = ReadUInt32LE(data, deflateEnd);
            uint size = ReadUInt32LE(data, deflateEnd + 4);
            if (Crc32.Gzip(output.Buffer, outStart, output.Length - outStart) != crc) throw Damaged("a member's CRC-32 does not match");
            if ((uint)(output.Length - outStart) != size) throw Damaged("a member's length does not match its trailer");
            pos = deflateEnd + 8;
            while (pos < end && data[pos] == 0) pos++;
            if (pos == end) break;
        }
        length = output.Length;
        return output.Buffer;
    }

    private static ReconFormatException Damaged(string why) => new("A gzip block is damaged: " + why);

    private static uint ReadUInt32LE(byte[] b, int i) =>
        (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));

    /// <summary>Checks a member header and returns where its deflate data starts.</summary>
    private static int ParseHeader(byte[] d, int pos, int end)
    {
        if (end - pos < 10) throw Damaged("it ends inside a member header");
        if (d[pos] != 0x1f || d[pos + 1] != 0x8b) throw Damaged("bytes that are not a gzip member follow a member");
        if (d[pos + 2] != 8) throw Damaged("a member uses compression method " + d[pos + 2] + ", not deflate");
        int flags = d[pos + 3];
        int p = pos + 10;
        if ((flags & 4) != 0)
        {
            if (end - p < 2) throw Damaged("it ends inside a member header");
            int xlen = d[p] | (d[p + 1] << 8);
            p += 2;
            if (end - p < xlen) throw Damaged("it ends inside a member header");
            p += xlen;
        }
        for (int bit = 8; bit <= 16; bit <<= 1)
        {
            if ((flags & bit) == 0) continue;
            while (p < end && d[p] != 0) p++;
            if (p == end) throw Damaged("it ends inside a member header");
            p++;
        }
        if ((flags & 2) != 0)
        {
            if (end - p < 2) throw Damaged("it ends inside a member header");
            p += 2;
        }
        return p;
    }

    /// <summary>Inflates one member's deflate data into the output; returns where that data ends.</summary>
    private static int Inflate(byte[] data, int start, int end, OutputBuffer output)
    {
        int outStart = output.Length;
        int expected = end - 8;
        if (expected > start)
        {
            // Fast: assume the data ends at the trailer that ends the block.
            var feed = new FeedStream(data, start, end, expected - 1);
            if (Run(feed, output) && feed.Position == expected && !feed.AskedPast) return expected;
            output.Length = outStart;
        }
        // Exact: one input byte at a time, so the inflater's end is the data's end.
        var exact = new FeedStream(data, start, end, start);
        if (!Run(exact, output)) throw Damaged("its deflate data is cut short");
        return (int)exact.Position;
    }

    /// <summary>Runs the inflater to its end; false if it ran out of input first.</summary>
    private static bool Run(FeedStream feed, OutputBuffer output)
    {
        try
        {
            using var inflater = new DeflateStream(feed, CompressionMode.Decompress, leaveOpen: true);
            while (true)
            {
                output.EnsureSpace();
                int n = inflater.Read(output.Buffer, output.Length, output.Buffer.Length - output.Length);
                if (n <= 0) break;
                output.Length += n;
            }
        }
        catch (InvalidDataException e)
        {
            throw new ReconFormatException("A gzip block is damaged: " + e.Message, e);
        }
        return !feed.RanOut;
    }

    /// <summary>
    /// Hands bytes to the inflater: in chunks up to <c>single</c>, then one at a time.
    /// Records whether it was asked for bytes past the end, or past the byte at
    /// <c>single</c> while that is the last before the expected trailer.
    /// </summary>
    private sealed class FeedStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _end;
        private readonly int _single;
        private int _pos;

        public FeedStream(byte[] data, int start, int end, int single)
        {
            _data = data;
            _pos = start;
            _end = end;
            _single = single;
        }

        /// <summary>The inflater asked for more after every byte was handed over.</summary>
        public bool RanOut { get; private set; }

        /// <summary>The inflater asked for a byte after the one at <c>single</c>.</summary>
        public bool AskedPast { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (count <= 0) return 0;
            if (_pos >= _end)
            {
                RanOut = true;
                return 0;
            }
            if (_pos > _single) AskedPast = true;
            int n = _pos < _single ? Math.Min(Math.Min(count, _single - _pos), 1 << 16) : 1;
            Buffer.BlockCopy(_data, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>A growing output buffer with a hard limit.</summary>
internal sealed class OutputBuffer
{
    private readonly int _limit;

    public OutputBuffer(int initial, int limit)
    {
        _limit = limit;
        Buffer = new byte[Math.Max(1, Math.Min(initial, limit + 1))];
    }

    public byte[] Buffer { get; private set; }

    public int Length { get; set; }

    /// <summary>
    /// Makes room for at least one more byte. The buffer may grow to one byte
    /// past the limit, so that output beyond it is seen and refused.
    /// </summary>
    public void EnsureSpace()
    {
        if (Length > _limit) throw TooLarge();
        if (Length < Buffer.Length) return;
        long size = Math.Min(Math.Max(2L * Buffer.Length, 256), (long)_limit + 1);
        var bigger = new byte[size];
        System.Buffer.BlockCopy(Buffer, 0, bigger, 0, Length);
        Buffer = bigger;
    }

    /// <summary>Makes room for <paramref name="count"/> more bytes, or refuses if that passes the limit.</summary>
    public void EnsureSpace(int count)
    {
        if ((long)Length + count > _limit) throw TooLarge();
        if (Length + count <= Buffer.Length) return;
        long size = Math.Min(Math.Max(2L * Buffer.Length, (long)Length + count), _limit);
        var bigger = new byte[size];
        System.Buffer.BlockCopy(Buffer, 0, bigger, 0, Length);
        Buffer = bigger;
    }

    private ReconFormatException TooLarge() =>
        new("A compressed block expands to more than " + _limit + " bytes, the most allowed (ReconReaderOptions.MaxBlockSize, or the codec's largest ratio)");
}

// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System.IO;
using System.IO.Compression;

namespace ReconFormat.Codecs;

/// <summary>
/// Compresses one block as one gzip member (RFC 1952, CLARIFICATIONS.md 7.1).
/// </summary>
/// <remarks>
/// The member header is written here, with no time stamp (MTIME 0), no flags,
/// XFL 0 and OS 255 ("unknown"), so it is the same on every platform; only the
/// deflate data comes from <see cref="DeflateStream"/>. Every runtime's
/// <see cref="DeflateStream"/> is zlib underneath (.NET Framework 4.5 and later
/// bundle it; .NET 8 uses its own zlib build, .NET 9 and later zlib-ng), so the
/// output is valid deflate everywhere and identical for identical input on one
/// runtime, but the compressed bytes may differ between runtimes and versions.
/// </remarks>
internal static class GzipWriter
{
    private static readonly byte[] Header = { 0x1f, 0x8b, 8, 0, 0, 0, 0, 0, 0, 0xff };

    /// <summary>The empty deflate stream: one final fixed-Huffman block holding only end-of-block.</summary>
    private static readonly byte[] EmptyDeflate = { 0x03, 0x00 };

    public static byte[] Compress(byte[] data, int offset, int count)
    {
        var output = new MemoryStream((count / 2) + 64);
        output.Write(Header, 0, Header.Length);
        long start = output.Length;
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            deflate.Write(data, offset, count);
        }
        // Given no bytes, DeflateStream may write nothing at all, which is not a valid member
        if (output.Length == start) output.Write(EmptyDeflate, 0, EmptyDeflate.Length);
        uint crc = Crc32.Gzip(data, offset, count);
        WriteUInt32LE(output, crc);
        WriteUInt32LE(output, (uint)count);
        return output.ToArray();
    }

    private static void WriteUInt32LE(Stream s, uint v)
    {
        s.WriteByte((byte)v);
        s.WriteByte((byte)(v >> 8));
        s.WriteByte((byte)(v >> 16));
        s.WriteByte((byte)(v >> 24));
    }
}

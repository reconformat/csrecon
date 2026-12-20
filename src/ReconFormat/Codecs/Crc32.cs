// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
namespace ReconFormat.Codecs;

/// <summary>
/// The two CRC-32s the codecs check. Both use the polynomial 0x04C11DB7, start
/// from all ones and are inverted at the end; gzip (RFC 1952) processes bits
/// least significant first, bzip2 most significant first.
/// </summary>
internal static class Crc32
{
    private static readonly uint[] Reflected = MakeReflected();
    private static readonly uint[] Normal = MakeNormal();

    private static uint[] MakeReflected()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint[] MakeNormal()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n << 24;
            for (int k = 0; k < 8; k++) c = (c & 0x80000000u) != 0 ? (c << 1) ^ 0x04C11DB7u : c << 1;
            table[n] = c;
        }
        return table;
    }

    /// <summary>The gzip CRC-32 of a range of bytes.</summary>
    public static uint Gzip(byte[] data, int offset, int count)
    {
        uint[] t = Reflected;
        uint c = 0xFFFFFFFFu;
        int end = offset + count;
        for (int i = offset; i < end; i++) c = t[(c ^ data[i]) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    /// <summary>Feeds one byte into a running bzip2 CRC (start from <c>0xFFFFFFFF</c>, invert at the end).</summary>
    public static uint Bzip2Update(uint crc, byte b) => (crc << 8) ^ Normal[(crc >> 24) ^ b];

    /// <summary>Feeds <paramref name="count"/> copies of one byte into a running bzip2 CRC.</summary>
    public static uint Bzip2Update(uint crc, byte b, int count)
    {
        uint[] t = Normal;
        for (int i = 0; i < count; i++) crc = (crc << 8) ^ t[(crc >> 24) ^ b];
        return crc;
    }
}

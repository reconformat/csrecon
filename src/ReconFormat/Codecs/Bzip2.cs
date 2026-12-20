// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;

namespace ReconFormat.Codecs;

/// <summary>
/// A bzip2 decoder (decompression only), written for this library from the
/// format's description: no bzip2 library is used or copied (D14).
/// </summary>
/// <remarks>
/// <para>A bzip2 stream is <c>BZh</c> and a level digit (the block size in
/// 100 000s), then blocks, each starting with the 48-bit magic 0x314159265359 and
/// its CRC, and an end marker 0x177245385090 with the CRC of the whole stream.
/// Bits are read most significant first. A block holds the Burrows-Wheeler origin
/// pointer, the set of byte values used, 2 to 6 Huffman tables, the table selector
/// for each group of 50 symbols (move-to-front coded), and the symbols:
/// move-to-front indexes with runs of the front byte written in bijective base 2
/// (RUNA, RUNB), ending with an end-of-block symbol. Undoing the move-to-front and
/// the Burrows-Wheeler transform gives bytes in which every run of four equal
/// bytes is followed by a count of further repeats.</para>
/// <para>Every concatenated stream is decoded; each block's CRC and each stream's
/// combined CRC are checked; output past the limit is refused; anything that is
/// not complete bzip2 (including bytes after the last stream) is a
/// <see cref="ReconFormatException"/>. Randomised blocks, which only bzip2 0.9.0
/// and earlier wrote, are refused.</para>
/// </remarks>
internal static class Bzip2
{
    private const long BlockMagic = 0x314159265359L;
    private const long EndMagic = 0x177245385090L;
    private const int MaxCodeLength = 20;
    private const int GroupSize = 50;
    private const int LookupBits = 10;

    /// <summary>Decompresses bzip2 data; returns the output (its length in <paramref name="length"/>).</summary>
    /// <exception cref="ReconFormatException">The data is not complete, valid bzip2, or expands past <paramref name="maxOutput"/>.</exception>
    public static byte[] Decompress(byte[] data, int offset, int count, int maxOutput, out int length)
    {
        var output = new OutputBuffer((int)Math.Min(maxOutput, Math.Max(1024L, 8L * count)), maxOutput);
        var bits = new BitReader(data, offset, offset + count);
        if (count < 4 || data[offset] != (byte)'B' || data[offset + 1] != (byte)'Z' || data[offset + 2] != (byte)'h')
        {
            throw new ReconFormatException("A block is not bzip2: it does not start \"BZh\" (CLARIFICATIONS.md 7.1)");
        }
        var state = new BlockState();
        do
        {
            DecodeStream(bits, output, state);
        }
        while (!bits.AtEnd);
        length = output.Length;
        return output.Buffer;
    }

    internal static ReconFormatException Damaged(string why) => new("A bzip2 block is damaged: " + why);

    private static void DecodeStream(BitReader bits, OutputBuffer output, BlockState state)
    {
        if (bits.ReadBits(8) != 'B' || bits.ReadBits(8) != 'Z' || bits.ReadBits(8) != 'h')
        {
            throw Damaged("bytes that are not a bzip2 stream follow a stream");
        }
        int level = bits.ReadBits(8) - '0';
        if (level < 1 || level > 9) throw Damaged("its block size is not 1 to 9");
        state.Prepare(level * 100000);
        uint combined = 0;
        while (true)
        {
            long magic = ((long)bits.ReadBits(24) << 24) | (uint)bits.ReadBits(24);
            uint crc = ((uint)bits.ReadBits(16) << 16) | (uint)bits.ReadBits(16);
            if (magic == BlockMagic)
            {
                uint actual = DecodeBlock(bits, output, state);
                if (actual != crc) throw Damaged("a block's CRC does not match");
                combined = ((combined << 1) | (combined >> 31)) ^ crc;
            }
            else if (magic == EndMagic)
            {
                if (crc != combined) throw Damaged("the stream's CRC does not match");
                bits.AlignToByte();
                return;
            }
            else
            {
                throw Damaged("a block does not start with the block or end-of-stream marker");
            }
        }
    }

    /// <summary>Buffers reused from block to block.</summary>
    private sealed class BlockState
    {
        public int MaxBlock;
        public byte[] Block = Array.Empty<byte>();
        public int[] Next = Array.Empty<int>();
        public readonly byte[] Selectors = new byte[1 << 15];
        public readonly HuffmanTable[] Tables = { new(), new(), new(), new(), new(), new() };
        public readonly byte[] Lengths = new byte[258];

        public void Prepare(int maxBlock)
        {
            MaxBlock = maxBlock;
            // Grown when a block needs it, not by the level: a tiny stream claiming level 9 costs nothing
        }

        public void Ensure(int size)
        {
            if (Block.Length >= size) return;
            int n = Math.Min(MaxBlock, Math.Max(size, Math.Min(MaxBlock, 2 * Block.Length)));
            var bigger = new byte[n];
            Buffer.BlockCopy(Block, 0, bigger, 0, Block.Length);
            Block = bigger;
        }
    }

    /// <summary>Decodes one block into the output and returns its CRC.</summary>
    private static uint DecodeBlock(BitReader bits, OutputBuffer output, BlockState s)
    {
        if (bits.ReadBits(1) != 0)
        {
            throw new ReconFormatException("A bzip2 block is randomised, which only bzip2 0.9.0 and earlier wrote; this reader does not support it");
        }
        int origin = bits.ReadBits(24);

        // The byte values in use: 16 ranges of 16
        var symbolToByte = new byte[256];
        int used = 0;
        int ranges = bits.ReadBits(16);
        for (int i = 0; i < 16; i++)
        {
            if ((ranges & (0x8000 >> i)) == 0) continue;
            int set = bits.ReadBits(16);
            for (int j = 0; j < 16; j++)
            {
                if ((set & (0x8000 >> j)) != 0) symbolToByte[used++] = (byte)((i * 16) + j);
            }
        }
        if (used == 0) throw Damaged("a block uses no byte values");
        int alphabet = used + 2;

        int groups = bits.ReadBits(3);
        if (groups < 2 || groups > 6) throw Damaged("a block has " + groups + " Huffman tables, not 2 to 6");
        int selectorCount = bits.ReadBits(15);
        if (selectorCount < 1) throw Damaged("a block has no selectors");

        // Selectors, move-to-front coded in unary
        Span6 mtf = default;
        for (int i = 0; i < groups; i++) mtf[i] = (byte)i;
        byte[] selectors = s.Selectors;
        for (int i = 0; i < selectorCount; i++)
        {
            int j = 0;
            while (bits.ReadBits(1) != 0)
            {
                if (++j >= groups) throw Damaged("a selector names no table");
            }
            byte v = mtf[j];
            for (; j > 0; j--) mtf[j] = mtf[j - 1];
            mtf[0] = v;
            selectors[i] = v;
        }

        // Code lengths, delta coded
        byte[] lengths = s.Lengths;
        for (int t = 0; t < groups; t++)
        {
            int current = bits.ReadBits(5);
            for (int i = 0; i < alphabet; i++)
            {
                while (true)
                {
                    if (current < 1 || current > MaxCodeLength) throw Damaged("a Huffman code length is not 1 to 20");
                    if (bits.ReadBits(1) == 0) break;
                    current += bits.ReadBits(1) == 0 ? 1 : -1;
                }
                lengths[i] = (byte)current;
            }
            s.Tables[t].Build(lengths, alphabet);
        }

        // Symbols: runs of the front byte (RUNA = 0, RUNB = 1), move-to-front indexes + 1, end of block
        int endOfBlock = alphabet - 1;
        int max = s.MaxBlock;
        var front = new byte[256];
        for (int i = 0; i < 256; i++) front[i] = (byte)i;
        var counts = new int[256];
        int n = 0;
        int groupIndex = -1, groupLeft = 0;
        HuffmanTable table = s.Tables[0];
        long run = 0;
        int runWeight = 1;
        while (true)
        {
            if (groupLeft == 0)
            {
                if (++groupIndex >= selectorCount) throw Damaged("a block has more symbol groups than selectors");
                table = s.Tables[selectors[groupIndex]];
                groupLeft = GroupSize;
            }
            groupLeft--;
            int sym = table.Decode(bits);
            if (sym <= 1)
            {
                run += (long)(sym + 1) * runWeight;
                if (run > max) throw Damaged("a run passes the block size");
                runWeight <<= 1;
                continue;
            }
            if (run > 0)
            {
                if (n + run > max) throw Damaged("a block is longer than its block size");
                s.Ensure(n + (int)run);
                byte b = symbolToByte[front[0]];
                counts[b] += (int)run;
                byte[] block = s.Block;
                for (long k = 0; k < run; k++) block[n++] = b;
                run = 0;
                runWeight = 1;
            }
            if (sym == endOfBlock) break;
            if (n >= max) throw Damaged("a block is longer than its block size");
            int index = sym - 1;
            byte value = front[index];
            Buffer.BlockCopy(front, 0, front, 1, index);
            front[0] = value;
            byte c = symbolToByte[value];
            s.Ensure(n + 1);
            s.Block[n++] = c;
            counts[c]++;
        }
        if (origin >= n) throw Damaged("a block's origin pointer is outside the block");

        // Undo the Burrows-Wheeler transform: the block is the last column of the sorted rotations
        if (s.Next.Length < n) s.Next = new int[Math.Max(n, Math.Min(max, 2 * s.Next.Length))];
        int[] next = s.Next;
        byte[] last = s.Block;
        var start = new int[256];
        for (int i = 0, sum = 0; i < 256; i++)
        {
            start[i] = sum;
            sum += counts[i];
        }
        for (int i = 0; i < n; i++) next[start[last[i]]++] = i;

        // Walk it, undoing the initial run-length coding: four equal bytes, then a count of more
        uint crc = 0xFFFFFFFFu;
        int p = next[origin];
        int previous = -1, same = 0;
        for (int k = 0; k < n; k++)
        {
            byte b = last[p];
            p = next[p];
            if (same == 4)
            {
                if (b > 0)
                {
                    output.EnsureSpace(b);
                    byte r = (byte)previous;
                    byte[] o = output.Buffer;
                    int at = output.Length;
                    for (int i = 0; i < b; i++) o[at + i] = r;
                    output.Length = at + b;
                    crc = Crc32.Bzip2Update(crc, r, b);
                }
                same = 0;
                previous = -1;
                continue;
            }
            if (b == previous) same++;
            else
            {
                previous = b;
                same = 1;
            }
            output.EnsureSpace(1);
            output.Buffer[output.Length++] = b;
            crc = Crc32.Bzip2Update(crc, b);
        }
        return ~crc;
    }

    /// <summary>Six bytes on the stack, for the selector move-to-front list.</summary>
    private struct Span6
    {
        private byte _0, _1, _2, _3, _4, _5;

        public byte this[int i]
        {
            readonly get => i switch { 0 => _0, 1 => _1, 2 => _2, 3 => _3, 4 => _4, _ => _5 };
            set
            {
                switch (i)
                {
                    case 0: _0 = value; break;
                    case 1: _1 = value; break;
                    case 2: _2 = value; break;
                    case 3: _3 = value; break;
                    case 4: _4 = value; break;
                    default: _5 = value; break;
                }
            }
        }
    }

    /// <summary>
    /// A canonical Huffman code: codes are assigned in order of length, then of
    /// symbol. Codes of up to <see cref="LookupBits"/> bits are found in one table
    /// lookup, longer ones bit by bit.
    /// </summary>
    private sealed class HuffmanTable
    {
        private readonly int[] _count = new int[MaxCodeLength + 1];
        private readonly int[] _firstCode = new int[MaxCodeLength + 1];
        private readonly int[] _firstIndex = new int[MaxCodeLength + 1];
        private readonly int[] _sorted = new int[258];
        // Per entry: symbol << 5 | length, or 0 when the code is longer than LookupBits
        private readonly int[] _lookup = new int[1 << LookupBits];

        public void Build(byte[] lengths, int alphabet)
        {
            Array.Clear(_count, 0, _count.Length);
            for (int i = 0; i < alphabet; i++) _count[lengths[i]]++;
            int code = 0, index = 0;
            for (int len = 1; len <= MaxCodeLength; len++)
            {
                _firstCode[len] = code;
                _firstIndex[len] = index;
                index += _count[len];
                code = (code + _count[len]) << 1;
            }
            var fill = (int[])_firstIndex.Clone();
            for (int i = 0; i < alphabet; i++) _sorted[fill[lengths[i]]++] = i;

            Array.Clear(_lookup, 0, _lookup.Length);
            for (int len = 1; len <= LookupBits; len++)
            {
                for (int k = 0; k < _count[len]; k++)
                {
                    long c = (long)_firstCode[len] + k;
                    // Codes that overflow their length (an oversubscribed table) are never matched
                    if (c >= 1L << len) break;
                    int sym = _sorted[_firstIndex[len] + k];
                    int shift = LookupBits - len;
                    int from = (int)c << shift;
                    int entry = (sym << 5) | len;
                    for (int e = 0; e < 1 << shift; e++)
                    {
                        if (_lookup[from + e] == 0) _lookup[from + e] = entry;
                    }
                }
            }
        }

        public int Decode(BitReader bits)
        {
            int available = bits.Fill(MaxCodeLength);
            int peek = bits.Peek(LookupBits, available);
            int entry = _lookup[peek];
            if (entry != 0)
            {
                int len = entry & 31;
                if (len > available) throw Damaged("it ends inside a Huffman code");
                bits.Consume(len);
                return entry >> 5;
            }
            int all = bits.Peek(MaxCodeLength, available);
            for (int len = LookupBits + 1; len <= MaxCodeLength; len++)
            {
                if (len > available) break;
                int code = all >> (MaxCodeLength - len);
                int k = code - _firstCode[len];
                if (k >= 0 && k < _count[len])
                {
                    bits.Consume(len);
                    return _sorted[_firstIndex[len] + k];
                }
            }
            throw available < MaxCodeLength ? Damaged("it ends inside a Huffman code") : Damaged("a Huffman code matches no symbol");
        }
    }

    /// <summary>Reads bits most significant first.</summary>
    private sealed class BitReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _pos;
        private ulong _buffer; // the next _count bits, in the low bits
        private int _count;

        public BitReader(byte[] data, int start, int end)
        {
            _data = data;
            _pos = start;
            _end = end;
        }

        /// <summary>No bits are buffered and no bytes are left.</summary>
        public bool AtEnd => _count == 0 && _pos >= _end;

        /// <summary>Buffers at least <paramref name="n"/> bits if the data has them; returns how many are buffered.</summary>
        public int Fill(int n)
        {
            while (_count < n && _pos < _end)
            {
                _buffer = (_buffer << 8) | _data[_pos++];
                _count += 8;
            }
            return _count;
        }

        /// <summary>The next <paramref name="n"/> bits, padded with zeros past the end of the data.</summary>
        public int Peek(int n, int available) =>
            available >= n
                ? (int)((_buffer >> (available - n)) & ((1UL << n) - 1))
                : (int)((_buffer << (n - available)) & ((1UL << n) - 1));

        public void Consume(int n) => _count -= n;

        public int ReadBits(int n)
        {
            if (Fill(n) < n) throw Damaged("it ends early");
            _count -= n;
            return (int)((_buffer >> _count) & ((1UL << n) - 1));
        }

        public void AlignToByte() => _count -= _count & 7;
    }
}

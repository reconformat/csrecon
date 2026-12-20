// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;

namespace ReconFormat.IO;

/// <summary>A source over bytes in memory.</summary>
internal sealed class BytesSource : RandomAccessSource
{
    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _length;

    public BytesSource(byte[] data, int offset, int count)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
        if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        _data = data;
        _start = offset;
        _length = count;
    }

    public override long? GetLength() => _length;

    protected override int ReadCore(long offset, byte[] buffer, int index, int count)
    {
        if (offset >= _length) return 0;
        int n = (int)Math.Min(count, _length - offset);
        Buffer.BlockCopy(_data, _start + (int)offset, buffer, index, n);
        return n;
    }
}

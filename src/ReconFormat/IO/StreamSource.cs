// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ReconFormat.IO;

/// <summary>
/// A source over a seekable stream: each read seeks and reads under a lock, so
/// one stream can serve several threads.
/// </summary>
internal sealed class StreamSource : RandomAccessSource
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public StreamSource(Stream stream, bool leaveOpen)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        if (!stream.CanRead) throw new ArgumentException("The stream cannot be read", nameof(stream));
        if (!stream.CanSeek) throw new ArgumentException("The stream cannot seek: copy it into memory first", nameof(stream));
        _stream = stream;
        _leaveOpen = leaveOpen;
    }

    public override long? GetLength()
    {
        ThrowIfDisposed();
        _lock.Wait();
        try
        {
            return _stream.Length;
        }
        finally
        {
            _lock.Release();
        }
    }

    protected override int ReadCore(long offset, byte[] buffer, int index, int count)
    {
        _lock.Wait();
        try
        {
            _stream.Seek(offset, SeekOrigin.Begin);
            int total = 0;
            while (total < count)
            {
                int n = _stream.Read(buffer, index + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
        finally
        {
            _lock.Release();
        }
    }

    protected override async Task<int> ReadCoreAsync(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _stream.Seek(offset, SeekOrigin.Begin);
            int total = 0;
            while (total < count)
            {
                int n = await _stream.ReadAsync(buffer, index + total, count - total, cancellationToken).ConfigureAwait(false);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }
        finally
        {
            _lock.Release();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposing) return;
        if (!_leaveOpen) _stream.Dispose();
        _lock.Dispose();
    }
}

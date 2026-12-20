// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ReconFormat.IO;

/// <summary>
/// Random access to the bytes of a file, wherever it is: in memory, in a
/// seekable stream, on disk, or behind a URL. Readers ask only for the ranges
/// they need. Offsets are 0-based, from the start of the file.
/// </summary>
/// <remarks>
/// Every source here is safe to use from several threads at once. Both a
/// synchronous and an asynchronous API are offered: the synchronous one suits
/// callers that cannot be asynchronous (server-side scripting hosts among them).
/// </remarks>
public abstract class RandomAccessSource : IDisposable
{
    private int _disposed;

    /// <summary>
    /// The file's length in bytes, or null if it cannot be known. For a URL this
    /// may need a request.
    /// </summary>
    public abstract long? GetLength();

    /// <summary>Asynchronously gets the file's length (see <see cref="GetLength"/>).</summary>
    public virtual Task<long?> GetLengthAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetLength());
    }

    /// <summary>
    /// Reads up to <paramref name="count"/> bytes starting at
    /// <paramref name="offset"/> into a buffer. Returns the number read, which
    /// is less than <paramref name="count"/> only when the file ends first (0
    /// at or past the end).
    /// </summary>
    public int Read(long offset, byte[] buffer, int index, int count)
    {
        CheckArguments(offset, buffer, index, count);
        ThrowIfDisposed();
        return count == 0 ? 0 : ReadCore(offset, buffer, index, count);
    }

    /// <summary>Asynchronously reads, as <see cref="Read(long, byte[], int, int)"/>.</summary>
    public Task<int> ReadAsync(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken = default)
    {
        CheckArguments(offset, buffer, index, count);
        ThrowIfDisposed();
        return count == 0 ? Task.FromResult(0) : ReadCoreAsync(offset, buffer, index, count, cancellationToken);
    }

    /// <summary>
    /// Reads up to <paramref name="count"/> bytes starting at
    /// <paramref name="offset"/>: fewer only when the file ends first.
    /// </summary>
    public byte[] Read(long offset, int count)
    {
        var buffer = new byte[count >= 0 ? count : throw new ArgumentOutOfRangeException(nameof(count))];
        return Trim(buffer, Read(offset, buffer, 0, count));
    }

    /// <summary>Asynchronously reads, as <see cref="Read(long, int)"/>.</summary>
    public async Task<byte[]> ReadAsync(long offset, int count, CancellationToken cancellationToken = default)
    {
        var buffer = new byte[count >= 0 ? count : throw new ArgumentOutOfRangeException(nameof(count))];
        return Trim(buffer, await ReadAsync(offset, buffer, 0, count, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reads exactly <paramref name="count"/> bytes starting at <paramref name="offset"/>.</summary>
    /// <exception cref="ReconTruncatedException">The file ends first.</exception>
    public byte[] ReadExactly(long offset, int count)
    {
        byte[] b = Read(offset, count);
        if (b.Length < count) throw Short(offset, count, b.Length);
        return b;
    }

    /// <summary>Asynchronously reads exactly, as <see cref="ReadExactly"/>.</summary>
    /// <exception cref="ReconTruncatedException">The file ends first.</exception>
    public async Task<byte[]> ReadExactlyAsync(long offset, int count, CancellationToken cancellationToken = default)
    {
        byte[] b = await ReadAsync(offset, count, cancellationToken).ConfigureAwait(false);
        if (b.Length < count) throw Short(offset, count, b.Length);
        return b;
    }

    /// <summary>
    /// Reads at most <paramref name="count"/> bytes (count &gt; 0, arguments
    /// checked), fewer only at the end of the file.
    /// </summary>
    protected abstract int ReadCore(long offset, byte[] buffer, int index, int count);

    /// <summary>
    /// Asynchronously reads (see <see cref="ReadCore"/>). By default, runs
    /// <see cref="ReadCore"/> synchronously.
    /// </summary>
    protected virtual Task<int> ReadCoreAsync(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReadCore(offset, buffer, index, count));
    }

    /// <summary>Releases what the source holds open.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases what the source holds open; called once.</summary>
    protected virtual void Dispose(bool disposing) { }

    /// <summary>Throws <see cref="ObjectDisposedException"/> once the source is disposed.</summary>
    protected void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(GetType().Name);
    }

    /// <summary>A source over bytes in memory (not copied: do not change them while it is in use).</summary>
    public static RandomAccessSource FromBytes(byte[] data) => new BytesSource(data, 0, data?.Length ?? 0);

    /// <summary>A source over a range of an array (not copied).</summary>
    public static RandomAccessSource FromBytes(byte[] data, int offset, int count) => new BytesSource(data, offset, count);

    /// <summary>
    /// A source over a seekable, readable stream. Its length is asked for at
    /// each call, so a file that grows (a wall being written) is seen to grow.
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="leaveOpen">Whether disposing the source leaves the stream open.</param>
    public static RandomAccessSource FromStream(Stream stream, bool leaveOpen = false) => new StreamSource(stream, leaveOpen);

    /// <summary>
    /// A source over a file on disk, opened for reading. Other processes may go
    /// on reading and writing it (<see cref="FileShare.ReadWrite"/>), so a wall
    /// that a simulation is still writing can be read.
    /// </summary>
    public static RandomAccessSource FromFile(string path) => FromFile(path, FileShare.ReadWrite);

    /// <summary>A source over a file on disk, opened for reading with the given sharing.</summary>
    public static RandomAccessSource FromFile(string path, FileShare share)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, share, bufferSize: 1, FileOptions.RandomAccess);
        return new StreamSource(stream, leaveOpen: false);
    }

    /// <summary>
    /// A source over a URL, read with HTTP <c>Range</c> requests
    /// (CLARIFICATIONS.md section 10). See <see cref="HttpSource"/>.
    /// </summary>
    public static HttpSource FromUrl(Uri uri, HttpSourceOptions? options = null) => new(uri, options);

    /// <summary>A source over a URL (see <see cref="FromUrl(Uri, HttpSourceOptions)"/>).</summary>
    public static HttpSource FromUrl(string uri, HttpSourceOptions? options = null) => new(new Uri(uri, UriKind.Absolute), options);

    private static void CheckArguments(long offset, byte[] buffer, int index, int count)
    {
        if (buffer is null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset), "The offset must not be negative");
        if (index < 0 || index > buffer.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (count < 0 || count > buffer.Length - index) throw new ArgumentOutOfRangeException(nameof(count));
    }

    private static byte[] Trim(byte[] buffer, int n)
    {
        if (n == buffer.Length) return buffer;
        var b = new byte[n];
        Buffer.BlockCopy(buffer, 0, b, 0, n);
        return b;
    }

    private static ReconTruncatedException Short(long offset, int count, int got) =>
        new("The file ends at byte " + (offset + got) + ", inside the " + count + " bytes at " + offset);
}

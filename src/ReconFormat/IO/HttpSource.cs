// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace ReconFormat.IO;

/// <summary>Options for <see cref="HttpSource"/>.</summary>
public sealed class HttpSourceOptions
{
    /// <summary>The default <see cref="Prefetch"/>: 64 KiB.</summary>
    public const int DefaultPrefetch = 64 * 1024;

    /// <summary>
    /// The client to send requests with, for example one whose handler adds
    /// authentication. It is not disposed with the source. If null, the source
    /// makes its own and disposes it.
    /// </summary>
    public HttpClient? Client { get; set; }

    /// <summary>Headers sent with every request, for example <c>Authorization</c>.</summary>
    public IDictionary<string, string>? Headers { get; set; }

    /// <summary>
    /// The first read that starts within this many bytes of the start of the
    /// file fetches them all and keeps them, so a meld's header usually costs
    /// one request (CLARIFICATIONS.md 10.1). Defaults to
    /// <see cref="DefaultPrefetch"/>; 0 turns it off.
    /// </summary>
    public int Prefetch { get; set; } = DefaultPrefetch;
}

/// <summary>
/// A source over a URL, read with HTTP <c>Range</c> requests
/// (CLARIFICATIONS.md section 10).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The first read near the start fetches <see cref="HttpSourceOptions.Prefetch"/> bytes and keeps them.</item>
/// <item>A server that ignores <c>Range</c> and answers 200 is handled: the whole body is kept,
/// and later reads need no more requests.</item>
/// <item>416 (range not satisfiable) means the read starts at or past the end of the file.</item>
/// <item>Other statuses throw <see cref="ReconHttpException"/>.</item>
/// <item>If the file's ETag (or, without one, its Last-Modified) changes between requests, reads
/// throw <see cref="SourceChangedException"/> rather than mix two versions of the file.</item>
/// </list>
/// The synchronous methods block on the asynchronous ones; every await inside
/// uses <c>ConfigureAwait(false)</c>, so that is safe under a synchronisation context.
/// </remarks>
public sealed class HttpSource : RandomAccessSource
{
    private readonly Uri _uri;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly KeyValuePair<string, string>[] _headers;
    private readonly int _prefetch;
    private readonly object _gate = new();

    private Task<byte[]>? _head;   // the first Prefetch bytes (or more), being fetched
    private byte[]? _headBytes;    // the same, once fetched
    private byte[]? _whole;        // the whole file, once a server has sent it ignoring Range
    private long? _length;
    private string? _validator;
    private int _requests;

    /// <summary>Creates a source over a URL.</summary>
    public HttpSource(Uri uri, HttpSourceOptions? options = null)
    {
        _uri = uri ?? throw new ArgumentNullException(nameof(uri));
        if (!uri.IsAbsoluteUri) throw new ArgumentException("The URL must be absolute", nameof(uri));
        options ??= new HttpSourceOptions();
        if (options.Prefetch < 0) throw new ArgumentOutOfRangeException(nameof(options), "Prefetch must not be negative");
        _ownsClient = options.Client is null;
        _client = options.Client ?? new HttpClient();
        _headers = options.Headers is null ? Array.Empty<KeyValuePair<string, string>>() : new List<KeyValuePair<string, string>>(options.Headers).ToArray();
        _prefetch = options.Prefetch;
    }

    /// <summary>The URL being read.</summary>
    public Uri Uri => _uri;

    /// <summary>The number of HTTP requests sent so far.</summary>
    public int RequestCount => Volatile.Read(ref _requests);

    /// <inheritdoc/>
    public override long? GetLength() => GetLengthAsync().ConfigureAwait(false).GetAwaiter().GetResult();

    /// <inheritdoc/>
    public override async Task<long?> GetLengthAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            if (_length.HasValue || _whole != null) return _length;
        }
        if (_prefetch > 0)
        {
            await ReadAsync(0, new byte[1], 0, 1, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (_length.HasValue) return _length;
            }
        }
        // The prefetch said nothing of the length (or is off): ask for it
        using var request = NewRequest(HttpMethod.Head, null);
        using HttpResponseMessage response = await Send(request, cancellationToken).ConfigureAwait(false);
        long? length = response.Content.Headers.ContentLength;
        // A compressed response's length is not the file's
        if (response.IsSuccessStatusCode && length.HasValue && response.Content.Headers.ContentEncoding.Count == 0)
        {
            lock (_gate) _length = length;
        }
        lock (_gate) return _length;
    }

    /// <inheritdoc/>
    protected override int ReadCore(long offset, byte[] buffer, int index, int count) =>
        ReadCoreAsync(offset, buffer, index, count, CancellationToken.None).ConfigureAwait(false).GetAwaiter().GetResult();

    /// <inheritdoc/>
    protected override async Task<int> ReadCoreAsync(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken)
    {
        int total = 0;
        while (total < count)
        {
            long at = offset + total;
            lock (_gate)
            {
                if (_length.HasValue && at >= _length.Value) break;
            }
            byte[] got = await ReadSome(at, count - total, cancellationToken).ConfigureAwait(false);
            if (got.Length == 0) break;
            int n = Math.Min(got.Length, count - total);
            Buffer.BlockCopy(got, 0, buffer, index + total, n);
            total += n;
        }
        return total;
    }

    /// <summary>Bytes from <paramref name="offset"/>: at least one unless at the end, at most <paramref name="count"/> unless from a kept buffer.</summary>
    private async Task<byte[]> ReadSome(long offset, int count, CancellationToken cancellationToken)
    {
        long end = offset + count;
        Task<byte[]>? head = null;
        lock (_gate)
        {
            if (_whole != null) return Slice(_whole, offset, end);
            if (_headBytes != null && end <= _headBytes.Length) return Slice(_headBytes, offset, end);
            if (_prefetch > 0 && offset < _prefetch && _headBytes == null)
            {
                _head ??= FetchHead(Math.Max(_prefetch, end));
                head = _head;
            }
        }
        if (head != null)
        {
            byte[] bytes;
            try
            {
                bytes = await head.ConfigureAwait(false);
            }
            catch
            {
                // A failed prefetch is tried again by the next read
                lock (_gate)
                {
                    if (ReferenceEquals(_head, head)) _head = null;
                }
                throw;
            }
            lock (_gate)
            {
                if (_whole != null) return Slice(_whole, offset, end);
            }
            // The head ends early only where the file does
            if (end <= bytes.Length || bytes.Length < _prefetch) return Slice(bytes, offset, end);
        }
        else
        {
            byte[]? kept;
            lock (_gate) kept = _headBytes;
            if (kept != null && offset < kept.Length && kept.Length < _prefetch) return Slice(kept, offset, end);
        }
        return await FetchRange(offset, end, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> FetchHead(long end)
    {
        byte[] bytes = await FetchRange(0, end, CancellationToken.None).ConfigureAwait(false);
        lock (_gate) _headBytes = bytes;
        return bytes;
    }

    /// <summary>Fetches bytes [from, to), or fewer at the end of the file.</summary>
    private async Task<byte[]> FetchRange(long from, long to, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, new RangeHeaderValue(from, to - 1));
        using HttpResponseMessage response = await Send(request, cancellationToken).ConfigureAwait(false);
        int status = (int)response.StatusCode;
        if (status == 416)
        {
            // The range starts at or past the end of the file
            long? total = response.Content.Headers.ContentRange?.Length;
            if (total.HasValue) lock (_gate) _length = total;
            return Array.Empty<byte>();
        }
        if (status != 200 && status != 206)
        {
            throw new ReconHttpException(status, _uri, "HTTP " + status + " " + response.ReasonPhrase + " reading " + _uri);
        }
        CheckValidator(response);
        byte[] body;
        try
        {
            body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ReconHttpException(0, _uri, "Reading " + _uri + " failed: " + e.Message, e);
        }
        if (status == 200)
        {
            // The server ignored Range and sent the whole file: keep it (CLARIFICATIONS.md 10)
            lock (_gate)
            {
                _whole = body;
                _length = body.Length;
            }
            return Slice(body, from, to);
        }
        ContentRangeHeaderValue? range = response.Content.Headers.ContentRange;
        if (range != null)
        {
            if (!range.HasRange || range.From != from)
            {
                throw new ReconFormatException("Asked " + _uri + " for bytes " + from + "-, got " + range);
            }
            if (range.HasLength) lock (_gate) _length = range.Length;
        }
        return body.Length > to - from ? Slice(body, 0, to - from) : body;
    }

    private HttpRequestMessage NewRequest(HttpMethod method, RangeHeaderValue? range)
    {
        var request = new HttpRequestMessage(method, _uri);
        foreach (var h in _headers) request.Headers.TryAddWithoutValidation(h.Key, h.Value);
        if (range != null) request.Headers.Range = range;
        return request;
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        Interlocked.Increment(ref _requests);
        try
        {
            return await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException e)
        {
            throw new ReconHttpException(0, _uri, "Requesting " + _uri + " failed: " + e.Message, e);
        }
    }

    private void CheckValidator(HttpResponseMessage response)
    {
        string? validator = response.Headers.ETag?.ToString();
        if (validator is null && response.Content.Headers.LastModified is DateTimeOffset modified)
        {
            validator = modified.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        }
        if (validator is null) return;
        lock (_gate)
        {
            if (_validator is null)
            {
                _validator = validator;
            }
            else if (_validator != validator)
            {
                throw new SourceChangedException(_uri + " changed while being read (was " + _validator + ", now " + validator + ")");
            }
        }
    }

    private static byte[] Slice(byte[] b, long from, long to)
    {
        if (from >= b.Length) return Array.Empty<byte>();
        int start = (int)from;
        int n = (int)Math.Min(to, b.Length) - start;
        if (start == 0 && n == b.Length) return b;
        var r = new byte[n];
        Buffer.BlockCopy(b, start, r, 0, n);
        return r;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing && _ownsClient) _client.Dispose();
    }
}

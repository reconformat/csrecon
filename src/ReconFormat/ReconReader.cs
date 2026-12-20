// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ReconFormat.IO;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// A recon file open for reading: a <see cref="WallReader"/> or a
/// <see cref="MeldReader"/>. Gives the file's metadata, tables (with their
/// variables and data) and objects.
/// </summary>
/// <remarks>
/// <para>Use <see cref="Open(string, ReconReaderOptions?)"/> and its overloads to
/// open a file of either format, or <see cref="WallReader"/>'s and
/// <see cref="MeldReader"/>'s own <c>Open</c> methods for one format.</para>
/// <para>Readers are safe to use from several threads at once. Dispose the
/// reader to close its source.</para>
/// </remarks>
public abstract class ReconReader : IDisposable
{
    private IReadOnlyList<ReconTable> _tables = Array.Empty<ReconTable>();
    private IReadOnlyList<ReconObject> _objects = Array.Empty<ReconObject>();
    private Dictionary<string, ReconTable> _tableIndex = new(StringComparer.Ordinal);
    private Dictionary<string, ReconObject> _objectIndex = new(StringComparer.Ordinal);
    private int _disposed;

    private protected ReconReader(ReconMap metadata)
    {
        Metadata = metadata;
    }

    /// <summary>The file's format.</summary>
    public abstract ReconFileFormat Format { get; }

    /// <summary>The file metadata (<c>fmeta</c>; empty if there is none). Shared: do not change it.</summary>
    public ReconMap Metadata { get; }

    /// <summary>The tables, in header order.</summary>
    public IReadOnlyList<ReconTable> Tables => _tables;

    /// <summary>The objects, in header order.</summary>
    public IReadOnlyList<ReconObject> Objects => _objects;

    /// <summary>A table by name.</summary>
    /// <exception cref="KeyNotFoundException">There is no such table.</exception>
    public ReconTable GetTable(string name) =>
        TryGetTable(name, out ReconTable? t) ? t! : throw new KeyNotFoundException("No table " + name);

    /// <summary>Finds a table by name.</summary>
    public bool TryGetTable(string name, out ReconTable? table) =>
        _tableIndex.TryGetValue(name ?? throw new ArgumentNullException(nameof(name)), out table);

    /// <summary>An object by name.</summary>
    /// <exception cref="KeyNotFoundException">There is no such object.</exception>
    public ReconObject GetObject(string name) =>
        TryGetObject(name, out ReconObject? o) ? o! : throw new KeyNotFoundException("No object " + name);

    /// <summary>Finds an object by name.</summary>
    public bool TryGetObject(string name, out ReconObject? obj) =>
        _objectIndex.TryGetValue(name ?? throw new ArgumentNullException(nameof(name)), out obj);

    private protected void SetContents(List<ReconTable> tables, List<ReconObject> objects)
    {
        var tableIndex = new Dictionary<string, ReconTable>(StringComparer.Ordinal);
        var tableList = new List<ReconTable>();
        foreach (ReconTable t in tables)
        {
            if (tableIndex.ContainsKey(t.Name)) continue;
            tableIndex.Add(t.Name, t);
            tableList.Add(t);
        }
        var objectIndex = new Dictionary<string, ReconObject>(StringComparer.Ordinal);
        var objectList = new List<ReconObject>();
        foreach (ReconObject o in objects)
        {
            if (objectIndex.ContainsKey(o.Name)) continue;
            objectIndex.Add(o.Name, o);
            objectList.Add(o);
        }
        _tables = tableList.AsReadOnly();
        _objects = objectList.AsReadOnly();
        _tableIndex = tableIndex;
        _objectIndex = objectIndex;
    }

    /// <summary>Whether the reader has been disposed.</summary>
    private protected bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    internal void ThrowIfDisposed()
    {
        if (IsDisposed) throw new ObjectDisposedException(GetType().Name);
    }

    /// <summary>Closes the reader and the source it owns.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases what the reader holds; called once.</summary>
    protected virtual void Dispose(bool disposing) { }

    // ---- Opening either format ----

    /// <summary>Opens a file on disk, of either format.</summary>
    /// <exception cref="ReconFormatException">It is not a recon file, or its header is damaged.</exception>
    public static ReconReader Open(string path, ReconReaderOptions? options = null)
    {
        RandomAccessSource source = RandomAccessSource.FromFile(path);
        return OpenOwned(source, options);
    }

    /// <summary>
    /// Opens a file of either format from a source. The reader disposes the
    /// source unless <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    /// <exception cref="ReconFormatException">It is not a recon file, or its header is damaged.</exception>
    public static ReconReader Open(RandomAccessSource source, ReconReaderOptions? options = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            return Detect(source.Read(0, Recon.IdentifierLength)) == ReconFileFormat.Wall
                ? WallReader.Open(source, options)
                : MeldReader.Open(source, options);
        }
        catch
        {
            if (!options.LeaveOpen) source.Dispose();
            throw;
        }
    }

    /// <summary>Opens a file of either format from bytes in memory (not copied).</summary>
    public static ReconReader Open(byte[] data, ReconReaderOptions? options = null) =>
        OpenOwned(RandomAccessSource.FromBytes(data ?? throw new ArgumentNullException(nameof(data))), options);

    /// <summary>Opens a file of either format from a URL, read with HTTP <c>Range</c> requests.</summary>
    public static ReconReader Open(Uri url, ReconReaderOptions? options = null) =>
        OpenOwned(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), options);

    /// <summary>
    /// Opens a file of either format from a stream. A seekable stream is read in
    /// place (a meld lazily); a forward-only one is read to its end. The reader
    /// disposes the stream unless <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    public static ReconReader Open(Stream stream, ReconReaderOptions? options = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        options ??= ReconReaderOptions.Default;
        if (stream.CanSeek) return Open(RandomAccessSource.FromStream(stream, options.LeaveOpen), WithLeaveOpen(options, false));
        try
        {
            byte[] head = StreamUtil.ReadUpTo(stream, Recon.IdentifierLength);
            if (Detect(head) == ReconFileFormat.Wall) return WallReader.Parse(stream, head, options);
            byte[] all = StreamUtil.ReadToEnd(stream, head);
            return MeldReader.Open(RandomAccessSource.FromBytes(all), WithLeaveOpen(options, false));
        }
        finally
        {
            if (!options.LeaveOpen) stream.Dispose();
        }
    }

    /// <summary>Asynchronously opens a file of either format from a source (see <see cref="Open(RandomAccessSource, ReconReaderOptions?)"/>).</summary>
    public static async Task<ReconReader> OpenAsync(RandomAccessSource source, ReconReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            byte[] head = await source.ReadAsync(0, Recon.IdentifierLength, cancellationToken).ConfigureAwait(false);
            return Detect(head) == ReconFileFormat.Wall
                ? await WallReader.OpenAsync(source, options, cancellationToken).ConfigureAwait(false)
                : await MeldReader.OpenAsync(source, options, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!options.LeaveOpen) source.Dispose();
            throw;
        }
    }

    /// <summary>Asynchronously opens a file of either format from a URL.</summary>
    public static Task<ReconReader> OpenAsync(Uri url, ReconReaderOptions? options = null, CancellationToken cancellationToken = default) =>
        OpenAsync(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), WithLeaveOpen(options, false), cancellationToken);

    private static ReconReader OpenOwned(RandomAccessSource source, ReconReaderOptions? options) =>
        Open(source, WithLeaveOpen(options, false));

    /// <summary>The options with <see cref="ReconReaderOptions.LeaveOpen"/> set, for sources the reader opened itself.</summary>
    internal static ReconReaderOptions WithLeaveOpen(ReconReaderOptions? options, bool leaveOpen)
    {
        options ??= ReconReaderOptions.Default;
        if (options.LeaveOpen == leaveOpen) return options;
        return new ReconReaderOptions
        {
            LeaveOpen = leaveOpen,
            CacheSize = options.CacheSize,
            MaxBlockSize = options.MaxBlockSize,
            Http = options.Http,
        };
    }

    /// <summary>The format the first bytes of a file name.</summary>
    internal static ReconFileFormat Detect(byte[] head)
    {
        if (Matches(head, Recon.WallIdentifier)) return ReconFileFormat.Wall;
        if (Matches(head, Recon.MeldIdentifier)) return ReconFileFormat.Meld;
        throw new ReconFormatException("Not a recon file: it does not start with \"" + Recon.WallIdentifier + "\" or \"" + Recon.MeldIdentifier + "\" (CLARIFICATIONS.md 1.1)");
    }

    /// <summary>Whether bytes start with an identifier.</summary>
    internal static bool Matches(byte[] head, string identifier)
    {
        if (head.Length < identifier.Length) return false;
        for (int i = 0; i < identifier.Length; i++)
        {
            if (head[i] != identifier[i]) return false;
        }
        return true;
    }

    /// <summary>The first bytes of a file, for messages.</summary>
    internal static string Shown(byte[] head)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(head.Length, Recon.IdentifierLength); i++)
        {
            byte b = head[i];
            sb.Append(b >= 0x20 && b < 0x7f ? (char)b : '?');
        }
        return sb.ToString();
    }
}

/// <summary>Reading forward-only streams.</summary>
internal static class StreamUtil
{
    /// <summary>Reads up to <paramref name="count"/> bytes: fewer only at the end of the stream.</summary>
    public static byte[] ReadUpTo(Stream stream, int count)
    {
        var buffer = new byte[count];
        int n = 0;
        while (n < count)
        {
            int r = stream.Read(buffer, n, count - n);
            if (r <= 0) break;
            n += r;
        }
        if (n == count) return buffer;
        var trimmed = new byte[n];
        Buffer.BlockCopy(buffer, 0, trimmed, 0, n);
        return trimmed;
    }

    /// <summary>Bytes already read, then the rest of the stream.</summary>
    public static byte[] ReadToEnd(Stream stream, byte[] prefix)
    {
        using var all = new MemoryStream();
        all.Write(prefix, 0, prefix.Length);
        stream.CopyTo(all);
        return all.ToArray();
    }
}

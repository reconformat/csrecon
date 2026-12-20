// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ReconFormat.IO;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// A wall file, read in one pass when it is opened: every row is filed with its
/// table and every field entry applied to its object, so the reader holds the
/// whole content and needs its source no longer.
/// </summary>
/// <remarks>
/// <para>A wall grows while a simulation runs, and an interrupted writer can
/// leave an incomplete last entry. When the file ends inside an entry, or an
/// entry cannot be decoded, reading stops after the last complete entry and
/// <see cref="IsTruncated"/> is set (CLARIFICATIONS.md section 9); no partial row
/// is ever returned. Entries for names that are neither a table nor an object are
/// ignored (5.1.4). An entry that decodes but breaks the format (more than one
/// key, a row of the wrong length, field values that are not a map) is a
/// <see cref="ReconFormatException"/>.</para>
/// <para>A file still being written can be opened from its path (it is opened
/// with <see cref="FileShare.ReadWrite"/>) or from a forward-only stream; open it
/// again to see rows written since.</para>
/// </remarks>
public sealed class WallReader : ReconReader
{
    private WallReader(ReconMap metadata, bool truncated)
        : base(metadata)
    {
        IsTruncated = truncated;
    }

    /// <inheritdoc/>
    public override ReconFileFormat Format => ReconFileFormat.Wall;

    /// <summary>
    /// Whether the file ended inside an entry, or held an entry that could not
    /// be decoded, so reading stopped after the last complete entry
    /// (CLARIFICATIONS.md section 9). Expected while a simulation is still writing.
    /// </summary>
    public bool IsTruncated { get; }

    internal static WallReader Create(ReconMap header, bool truncated, Func<WallReader, (List<ReconTable>, List<ReconObject>)> contents)
    {
        var reader = new WallReader(Describe.Map(header.GetValueOrDefault("fmeta"), "The file metadata (fmeta)"), truncated);
        var (tables, objects) = contents(reader);
        reader.SetContents(tables, objects);
        return reader;
    }

    // ---- Opening ----

    /// <summary>Reads a wall file on disk (shared for writing, so a file still being written can be read).</summary>
    /// <exception cref="ReconFormatException">It is not a wall file, or its header or an entry is damaged.</exception>
    public static new WallReader Open(string path, ReconReaderOptions? options = null) =>
        Open(RandomAccessSource.FromFile(path), WithLeaveOpen(options, false));

    /// <summary>
    /// Reads a wall file from a source, to the end it has now. The source is
    /// disposed once read unless <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    /// <exception cref="ReconFormatException">It is not a wall file, or its header or an entry is damaged.</exception>
    public static new WallReader Open(RandomAccessSource source, ReconReaderOptions? options = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            var parser = new WallParser(options);
            var buffer = new byte[ChunkSize];
            long offset = 0;
            while (true)
            {
                int n = source.Read(offset, buffer, 0, buffer.Length);
                offset += n;
                if (n > 0 && !parser.Feed(buffer, 0, n)) break;
                if (n < buffer.Length) break;
            }
            return parser.Finish();
        }
        finally
        {
            if (!options.LeaveOpen) source.Dispose();
        }
    }

    /// <summary>Asynchronously reads a wall file from a source (see <see cref="Open(RandomAccessSource, ReconReaderOptions?)"/>).</summary>
    public static new async Task<WallReader> OpenAsync(RandomAccessSource source, ReconReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            var parser = new WallParser(options);
            var buffer = new byte[ChunkSize];
            long offset = 0;
            while (true)
            {
                int n = await source.ReadAsync(offset, buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                offset += n;
                if (n > 0 && !parser.Feed(buffer, 0, n)) break;
                if (n < buffer.Length) break;
            }
            return parser.Finish();
        }
        finally
        {
            if (!options.LeaveOpen) source.Dispose();
        }
    }

    /// <summary>Reads a wall file from bytes in memory.</summary>
    public static new WallReader Open(byte[] data, ReconReaderOptions? options = null)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        var parser = new WallParser(options ?? ReconReaderOptions.Default);
        parser.Feed(data, 0, data.Length);
        return parser.Finish();
    }

    /// <summary>Reads a wall file from a URL.</summary>
    public static new WallReader Open(Uri url, ReconReaderOptions? options = null) =>
        Open(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), WithLeaveOpen(options, false));

    /// <summary>Asynchronously reads a wall file from a URL.</summary>
    public static new Task<WallReader> OpenAsync(Uri url, ReconReaderOptions? options = null, CancellationToken cancellationToken = default) =>
        OpenAsync(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), WithLeaveOpen(options, false), cancellationToken);

    /// <summary>
    /// Reads a wall file from a stream, forward only, to its end (so a pipe or a
    /// file still being written works). The stream is disposed once read unless
    /// <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    public static new WallReader Open(Stream stream, ReconReaderOptions? options = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        options ??= ReconReaderOptions.Default;
        try
        {
            return Parse(stream, Array.Empty<byte>(), options);
        }
        finally
        {
            if (!options.LeaveOpen) stream.Dispose();
        }
    }

    /// <summary>Asynchronously reads a wall file from a stream (see <see cref="Open(Stream, ReconReaderOptions?)"/>).</summary>
    public static async Task<WallReader> OpenAsync(Stream stream, ReconReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        options ??= ReconReaderOptions.Default;
        try
        {
            var parser = new WallParser(options);
            var buffer = new byte[ChunkSize];
            while (true)
            {
                int n = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                if (n <= 0 || !parser.Feed(buffer, 0, n)) break;
            }
            return parser.Finish();
        }
        finally
        {
            if (!options.LeaveOpen) stream.Dispose();
        }
    }

    /// <summary>Parses bytes already read, then the rest of a stream. Does not dispose it.</summary>
    internal static WallReader Parse(Stream stream, byte[] prefix, ReconReaderOptions options)
    {
        var parser = new WallParser(options);
        if (prefix.Length > 0 && !parser.Feed(prefix, 0, prefix.Length)) return parser.Finish();
        var buffer = new byte[ChunkSize];
        while (true)
        {
            int n = stream.Read(buffer, 0, buffer.Length);
            if (n <= 0 || !parser.Feed(buffer, 0, n)) break;
        }
        return parser.Finish();
    }

    private const int ChunkSize = 1 << 20;
}

/// <summary>One table of a wall file, with all its rows.</summary>
public sealed class WallTable : ReconTable
{
    private readonly Dictionary<string, int> _signalIndex;
    private readonly Column[] _columns;

    internal WallTable(WallReader file, string name, ReconMap metadata, List<VariableInfo> variables,
        string[] signals, string[] aliases, Dictionary<string, int> signalIndex, Column[] columns, int rows)
        : base(file, name, metadata, variables)
    {
        Signals = Array.AsReadOnly(signals);
        Aliases = Array.AsReadOnly(aliases);
        _signalIndex = signalIndex;
        _columns = columns;
        RowCount = rows;
    }

    /// <summary>The signals (<c>sigs</c>), in header order: the values each row holds.</summary>
    public IReadOnlyList<string> Signals { get; }

    /// <summary>The aliases (<c>als</c>), in header order.</summary>
    public IReadOnlyList<string> Aliases { get; }

    /// <summary>The number of complete rows.</summary>
    public int RowCount { get; }

    /// <summary>
    /// If a variable is an alias, gives the signal it names (its <c>s</c>; null
    /// if it names none) and returns true. Its transform is
    /// <see cref="ReconTable.GetTransform"/>.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    public bool TryGetAlias(string variable, out string? signal)
    {
        if (Info(variable) is WallVariable { IsAlias: true } v)
        {
            signal = v.Signal;
            return true;
        }
        signal = null;
        return false;
    }

    /// <inheritdoc/>
    public override bool IsAvailable(string variable) => ColumnIndex((WallVariable)Info(variable)) >= 0;

    /// <summary>A variable's column as stored (untransformed, shared: not to be changed), for wall2meld.</summary>
    internal Column RawColumn(string variable) => ReadColumn(Info(variable));

    /// <summary>A variable's transform, parsed (for wall2meld).</summary>
    /// <exception cref="InvalidTransformException">It is not valid.</exception>
    internal Transform? ParsedTransform(string variable) => Info(variable).GetTransform();

    private int ColumnIndex(WallVariable v)
    {
        if (!v.IsAlias) return v.Index;
        // 5.2.1: an alias names a signal of the same table, never another alias
        return v.Signal != null && _signalIndex.TryGetValue(v.Signal, out int i) ? i : -1;
    }

    private protected override Column ReadColumn(VariableInfo info)
    {
        Reader.ThrowIfDisposed();
        var v = (WallVariable)info;
        int i = ColumnIndex(v);
        if (i < 0)
        {
            throw new MissingDataException(Label(v) + " is an alias of " + (v.Signal is null ? "no signal" : "\"" + v.Signal + "\", which is not a signal of the table") + " (CLARIFICATIONS.md 5.2.1)");
        }
        return _columns[i];
    }

    private protected override Task<Column> ReadColumnAsync(VariableInfo info, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ReadColumn(info));
    }

    internal sealed class WallVariable : VariableInfo
    {
        public WallVariable(string name, ReconMap metadata, object? transform, bool isAlias, int index, string? signal)
            : base(name, metadata, transform)
        {
            IsAlias = isAlias;
            Index = index;
            Signal = signal;
        }

        public bool IsAlias { get; }

        /// <summary>A signal's column.</summary>
        public int Index { get; }

        /// <summary>An alias's base signal, or null if <c>s</c> is not a string.</summary>
        public string? Signal { get; }
    }
}

/// <summary>One object of a wall file: its field entries applied in file order.</summary>
public sealed class WallObject : ReconObject
{
    private readonly ReconMap _fields;
    private readonly ReconReader _file;

    internal WallObject(ReconReader file, string name, ReconMap metadata, ReconMap fields)
        : base(name, metadata)
    {
        _file = file;
        _fields = fields;
    }

    /// <inheritdoc/>
    public override bool IsAvailable => true;

    /// <inheritdoc/>
    public override ReconMap GetFields()
    {
        _file.ThrowIfDisposed();
        return Describe.CopyMap(_fields);
    }

    /// <inheritdoc/>
    public override Task<ReconMap> GetFieldsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetFields());
    }
}

// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ReconFormat.Codecs;
using ReconFormat.IO;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// A meld file open for reading. Opening reads only the fixed bytes and the
/// header; each column is read when it is first asked for (over HTTP, one
/// <c>Range</c> request), and decoded columns are kept in a cache.
/// </summary>
/// <remarks>
/// <para>What the reader accepts and refuses follows recon-spec's
/// CLARIFICATIONS.md: blocks must lie after the header and inside the file
/// (1.3.3); a location that is not an unsigned integer means the data is missing
/// (6.4, <see cref="MissingDataException"/>); <c>comp</c> absent, false or nil
/// means uncompressed, true bzip2 and <c>"gzip"</c> gzip, and any other value
/// opens but refuses its data with <see cref="UnsupportedCodecException"/> (7.5);
/// the <c>"shuffle"</c> filter is undone after decompression, and any other
/// filter, or a filter in a file whose <c>comp</c> is not a string, refuses that
/// variable with <see cref="UnsupportedFilterException"/> (7.7); every column of a
/// table must be an array of the same length (5.3.4).</para>
/// </remarks>
public sealed class MeldReader : ReconReader
{
    private readonly RandomAccessSource _source;
    private readonly bool _ownsSource;
    private readonly object? _comp;
    private readonly int _maxBlock;
    private readonly BlockCache _cache;

    private MeldReader(RandomAccessSource source, bool ownsSource, ReconMap header, long dataStart, ReconReaderOptions options)
        : base(Describe.Map(header.GetValueOrDefault("fmeta"), "The file metadata (fmeta)"))
    {
        _source = source;
        _ownsSource = ownsSource;
        DataStart = dataStart;
        _maxBlock = options.MaxBlockSize;
        _cache = new BlockCache(options.CacheSize);
        _comp = header.GetValueOrDefault("comp");
        IsCompressed = !(_comp is null || (_comp is bool b && !b));
        Codec = !IsCompressed ? null : _comp is bool ? "bzip2" : Describe.Value(_comp);

        var tables = new List<ReconTable>();
        foreach (var e in Entries(header.GetValueOrDefault("tabs"), "The tables (tabs)"))
        {
            tables.Add(new MeldTable(this, e.Key, e.Value));
        }
        var objects = new List<ReconObject>();
        foreach (var e in Entries(header.GetValueOrDefault("objs"), "The objects (objs)"))
        {
            objects.Add(new MeldObject(this, e.Key, e.Value));
        }
        SetContents(tables, objects);
    }

    /// <inheritdoc/>
    public override ReconFileFormat Format => ReconFileFormat.Meld;

    /// <summary>
    /// How the data blocks are compressed (CLARIFICATIONS.md section 7): null if
    /// they are not, <c>"bzip2"</c> for <c>comp: true</c>, <c>"gzip"</c>, or
    /// <c>comp</c> as text for a codec this library cannot decompress, whose data
    /// is refused with <see cref="UnsupportedCodecException"/> (the header can
    /// still be read).
    /// </summary>
    public string? Codec { get; }

    /// <summary>Whether the data blocks are compressed: <c>comp</c> is anything but absent, nil or false.</summary>
    public bool IsCompressed { get; }

    /// <summary>Where data may start: the end of the header (CLARIFICATIONS.md 1.3.3).</summary>
    internal long DataStart { get; }

    /// <summary>Forgets every cached column.</summary>
    public void ClearCache() => _cache.Clear();

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (!disposing) return;
        _cache.Clear();
        if (_ownsSource) _source.Dispose();
    }

    // ---- Opening ----

    /// <summary>Opens a meld file on disk.</summary>
    /// <exception cref="ReconFormatException">It is not a meld file, or its header is damaged.</exception>
    public static new MeldReader Open(string path, ReconReaderOptions? options = null) =>
        Open(RandomAccessSource.FromFile(path), WithLeaveOpen(options, false));

    /// <summary>
    /// Opens a meld file from a source, reading only its header. The reader
    /// disposes the source unless <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    /// <exception cref="ReconFormatException">It is not a meld file, or its header is damaged.</exception>
    public static new MeldReader Open(RandomAccessSource source, ReconReaderOptions? options = null)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            byte[] lead = source.Read(0, Recon.HeaderOffset);
            int length = HeaderLength(lead, options);
            byte[] header = source.ReadExactly(Recon.HeaderOffset, length);
            return new MeldReader(source, !options.LeaveOpen, DecodeHeader(header), Recon.HeaderOffset + (long)length, options);
        }
        catch
        {
            if (!options.LeaveOpen) source.Dispose();
            throw;
        }
    }

    /// <summary>Asynchronously opens a meld file from a source (see <see cref="Open(RandomAccessSource, ReconReaderOptions?)"/>).</summary>
    public static new async Task<MeldReader> OpenAsync(RandomAccessSource source, ReconReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        options ??= ReconReaderOptions.Default;
        try
        {
            byte[] lead = await source.ReadAsync(0, Recon.HeaderOffset, cancellationToken).ConfigureAwait(false);
            int length = HeaderLength(lead, options);
            byte[] header = await source.ReadExactlyAsync(Recon.HeaderOffset, length, cancellationToken).ConfigureAwait(false);
            return new MeldReader(source, !options.LeaveOpen, DecodeHeader(header), Recon.HeaderOffset + (long)length, options);
        }
        catch
        {
            if (!options.LeaveOpen) source.Dispose();
            throw;
        }
    }

    /// <summary>Opens a meld file from bytes in memory (not copied).</summary>
    public static new MeldReader Open(byte[] data, ReconReaderOptions? options = null) =>
        Open(RandomAccessSource.FromBytes(data ?? throw new ArgumentNullException(nameof(data))), WithLeaveOpen(options, false));

    /// <summary>Opens a meld file from a URL; each block is one HTTP <c>Range</c> request.</summary>
    public static new MeldReader Open(Uri url, ReconReaderOptions? options = null) =>
        Open(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), WithLeaveOpen(options, false));

    /// <summary>Asynchronously opens a meld file from a URL.</summary>
    public static new Task<MeldReader> OpenAsync(Uri url, ReconReaderOptions? options = null, CancellationToken cancellationToken = default) =>
        OpenAsync(RandomAccessSource.FromUrl(url ?? throw new ArgumentNullException(nameof(url)), options?.Http), WithLeaveOpen(options, false), cancellationToken);

    /// <summary>
    /// Opens a meld file from a stream: a seekable one is read in place, a
    /// forward-only one is first read to its end. The reader disposes the stream
    /// unless <see cref="ReconReaderOptions.LeaveOpen"/>.
    /// </summary>
    public static new MeldReader Open(Stream stream, ReconReaderOptions? options = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        options ??= ReconReaderOptions.Default;
        if (stream.CanSeek) return Open(RandomAccessSource.FromStream(stream, options.LeaveOpen), WithLeaveOpen(options, false));
        try
        {
            byte[] all = StreamUtil.ReadToEnd(stream, Array.Empty<byte>());
            return Open(RandomAccessSource.FromBytes(all), WithLeaveOpen(options, false));
        }
        finally
        {
            if (!options.LeaveOpen) stream.Dispose();
        }
    }

    private static int HeaderLength(byte[] lead, ReconReaderOptions options)
    {
        if (!Matches(lead, Recon.MeldIdentifier))
        {
            throw new ReconFormatException("Not a meld file: it starts \"" + Shown(lead) + "\", not \"" + Recon.MeldIdentifier + "\" (CLARIFICATIONS.md 1.1)");
        }
        if (lead.Length < Recon.HeaderOffset) throw new ReconTruncatedException("The file ends inside its header length");
        uint length = BigEndian.ReadUInt32(lead, Recon.IdentifierLength);
        if (length > options.MaxBlockSize)
        {
            throw new ReconFormatException("The header is " + length + " bytes long, more than ReconReaderOptions.MaxBlockSize");
        }
        return (int)length;
    }

    private static ReconMap DecodeHeader(byte[] header)
    {
        object? value = MsgpackCodec.Decode(header);
        return value as ReconMap ?? throw new ReconFormatException("The header is " + Describe.TypeOf(value) + ", not a map");
    }

    /// <summary>The entries of a map of names (tables or objects): absent or nil is empty.</summary>
    internal static IEnumerable<KeyValuePair<string, ReconMap>> Entries(object? value, string what)
    {
        ReconMap map = Describe.Map(value, what);
        var list = new List<KeyValuePair<string, ReconMap>>(map.Count);
        foreach (var e in map)
        {
            if (!(e.Key is string name)) throw new ReconFormatException(what + " has a name that is " + Describe.TypeOf(e.Key) + ", not a string");
            if (!(e.Value is ReconMap m)) throw new ReconFormatException(what + ": " + name + " is " + Describe.TypeOf(e.Value) + ", not a map");
            list.Add(new KeyValuePair<string, ReconMap>(name, m));
        }
        return list;
    }

    // ---- Reading blocks ----

    /// <summary>
    /// Where a block is (offset and length), or why its data cannot be read:
    /// the location is not two unsigned integers (6.4).
    /// </summary>
    internal static bool TryLocate(ReconMap? entry, out long offset, out long length)
    {
        offset = length = 0;
        if (entry is null) return false;
        return TryUInt(entry.GetValueOrDefault("i"), out offset) && TryUInt(entry.GetValueOrDefault("l"), out length);
    }

    private static bool TryUInt(object? value, out long result)
    {
        switch (value)
        {
            case long l when l >= 0:
                result = l;
                return true;
            case ulong:
                // A valid uint 64, but past any file .NET can address
                result = long.MaxValue;
                return true;
            default:
                result = 0;
                return false;
        }
    }

    /// <summary>Refuses a codec this library cannot decompress (7.4, 7.5), before anything is read.</summary>
    internal void CheckCodec()
    {
        if (!IsCompressed || _comp is bool || (_comp is string s && s == "gzip")) return;
        throw new UnsupportedCodecException(Codec!);
    }

    /// <summary>Whether <c>comp</c> is a string, as a filter requires (7.7).</summary>
    internal bool CompIsString => _comp is string;

    private int CheckBlock(long offset, long length, string what)
    {
        // 1.3.3: inside the file (a block past the end fails in ReadExactly) and after the header
        if (offset < DataStart)
        {
            throw new ReconFormatException(what + ": its block at byte " + offset + " overlaps the header, which ends at byte " + DataStart + " (CLARIFICATIONS.md 1.3.3)");
        }
        if (length > _maxBlock)
        {
            throw new ReconFormatException(what + ": its block is " + length + " bytes long, more than ReconReaderOptions.MaxBlockSize");
        }
        if (offset > long.MaxValue - length)
        {
            throw new ReconFormatException(what + ": its block lies outside the file (CLARIFICATIONS.md 1.3.3)");
        }
        return (int)length;
    }

    private byte[] Unpack(byte[] raw, out int length)
    {
        if (!IsCompressed)
        {
            length = raw.Length;
            return raw;
        }
        if (_comp is bool) return Bzip2.Decompress(raw, 0, raw.Length, _maxBlock, out length);
        return Gzip.Decompress(raw, 0, raw.Length, _maxBlock, out length);
    }

    /// <summary>The decoded bytes of a block.</summary>
    internal byte[] ReadBlock(long offset, long length, string what, out int count)
    {
        ThrowIfDisposed();
        CheckCodec();
        int n = CheckBlock(offset, length, what);
        return Unpack(_source.ReadExactly(offset, n), out count);
    }

    /// <summary>The decoded bytes of a block, read asynchronously.</summary>
    internal async Task<(byte[] Bytes, int Count)> ReadBlockAsync(long offset, long length, string what, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        CheckCodec();
        int n = CheckBlock(offset, length, what);
        byte[] raw = await _source.ReadExactlyAsync(offset, n, cancellationToken).ConfigureAwait(false);
        byte[] bytes = Unpack(raw, out int count);
        return (bytes, count);
    }

    internal Column? CachedColumn(BlockKey key) => _cache.Get(key);

    internal void CacheColumn(BlockKey key, Column column) => _cache.Add(key, column);

    internal static Column DecodeColumn(byte[] bytes, int count, bool shuffle, string what) =>
        shuffle ? Column.Unshuffle(bytes, count, what) : Column.Decode(bytes, count, what);
}

/// <summary>One table of a meld file.</summary>
public sealed class MeldTable : ReconTable
{
    private readonly MeldReader _file;
    private int _rowCount = -1;

    internal MeldTable(MeldReader file, string name, ReconMap table)
        : base(file, name, Describe.Map(table.GetValueOrDefault("tmeta"), "The metadata of table " + name), ReadVariables(name, table))
    {
        _file = file;
    }

    private static List<VariableInfo> ReadVariables(string table, ReconMap map)
    {
        object? vars = map.GetValueOrDefault("vars");
        if (!(vars is object?[] names)) throw new ReconFormatException("Table " + table + " has no list of variables (vars)");
        ReconMap toff = Describe.Map(map.GetValueOrDefault("toff"), "The locations (toff) of table " + table);
        ReconMap vmeta = Describe.Map(map.GetValueOrDefault("vmeta"), "The variable metadata (vmeta) of table " + table);
        var list = new List<VariableInfo>(names.Length);
        foreach (object? n in names)
        {
            if (!(n is string name)) throw new ReconFormatException("Table " + table + " has a variable name that is " + Describe.TypeOf(n) + ", not a string");
            object? entry = toff.GetValueOrDefault(name);
            if (entry != null && !(entry is ReconMap)) throw new ReconFormatException("The location of " + table + "." + name + " is " + Describe.TypeOf(entry) + ", not a map");
            ReconMap? location = entry as ReconMap;
            ReconMap metadata = Describe.Map(vmeta.GetValueOrDefault(name), "The metadata of " + table + "." + name);
            list.Add(new MeldVariable(name, metadata, location));
        }
        return list;
    }

    /// <summary>
    /// The number of rows, once a column of the table has been read (every
    /// column must have this many values, CLARIFICATIONS.md 5.3.4); null before.
    /// </summary>
    public int? RowCount
    {
        get
        {
            int n = Volatile.Read(ref _rowCount);
            return n < 0 ? null : n;
        }
    }

    /// <summary>A variable's filter as stored (<c>f</c>, CLARIFICATIONS.md 7.7), or null if it has none.</summary>
    /// <exception cref="KeyNotFoundException">The table has no such variable.</exception>
    public string? GetFilter(string variable)
    {
        object? f = ((MeldVariable)Info(variable)).Location?.GetValueOrDefault("f");
        return f is null ? null : Describe.Value(f);
    }

    /// <inheritdoc/>
    public override bool IsAvailable(string variable) => MeldReader.TryLocate(((MeldVariable)Info(variable)).Location, out _, out _);

    private BlockKey Locate(MeldVariable v)
    {
        string what = Label(v);
        if (!MeldReader.TryLocate(v.Location, out long offset, out long length))
        {
            throw new MissingDataException("The data of " + what + " is not in the file: its location is not two unsigned integers, as an interrupted writer leaves it (CLARIFICATIONS.md 6.4)");
        }
        _file.CheckCodec();
        object? f = v.Location!.GetValueOrDefault("f");
        bool shuffle = false;
        if (f != null)
        {
            string name = Describe.Value(f);
            if (!_file.CompIsString)
            {
                throw new UnsupportedFilterException(name, what, what + " has the filter " + name + ", which a file whose comp is not a string cannot have (CLARIFICATIONS.md 7.7)");
            }
            if (!(f is string s) || s != "shuffle")
            {
                throw new UnsupportedFilterException(name, what, what + " uses the filter " + name + ", which this reader does not know (CLARIFICATIONS.md 7.7)");
            }
            shuffle = true;
        }
        return new BlockKey(offset, length, shuffle);
    }

    private protected override Column ReadColumn(VariableInfo info)
    {
        var v = (MeldVariable)info;
        BlockKey key = Locate(v);
        Column? column = _file.CachedColumn(key);
        if (column is null)
        {
            string what = Label(v);
            byte[] bytes = _file.ReadBlock(key.Offset, key.Length, what, out int count);
            column = MeldReader.DecodeColumn(bytes, count, key.Shuffle, what);
            _file.CacheColumn(key, column);
        }
        return CheckRows(v, column);
    }

    private protected override async Task<Column> ReadColumnAsync(VariableInfo info, CancellationToken cancellationToken)
    {
        var v = (MeldVariable)info;
        BlockKey key = Locate(v);
        Column? column = _file.CachedColumn(key);
        if (column is null)
        {
            string what = Label(v);
            var (bytes, count) = await _file.ReadBlockAsync(key.Offset, key.Length, what, cancellationToken).ConfigureAwait(false);
            column = MeldReader.DecodeColumn(bytes, count, key.Shuffle, what);
            _file.CacheColumn(key, column);
        }
        return CheckRows(v, column);
    }

    private Column CheckRows(MeldVariable v, Column column)
    {
        int n = column.Count;
        int known = Interlocked.CompareExchange(ref _rowCount, n, -1);
        if (known >= 0 && known != n)
        {
            throw new ReconFormatException(Label(v) + " has " + n + " values, but other columns of table " + Name + " have " + known + " (CLARIFICATIONS.md 5.3.4)");
        }
        return column;
    }

    private sealed class MeldVariable : VariableInfo
    {
        public MeldVariable(string name, ReconMap metadata, ReconMap? location)
            : base(name, metadata, location?.GetValueOrDefault("t"))
        {
            Location = location;
        }

        /// <summary>The variable's <c>toff</c> entry, or null if it has none.</summary>
        public ReconMap? Location { get; }
    }
}

/// <summary>One object of a meld file: its fields are one block, read when asked for.</summary>
public sealed class MeldObject : ReconObject
{
    private readonly MeldReader _file;
    private readonly ReconMap _entry;

    internal MeldObject(MeldReader file, string name, ReconMap entry)
        : base(name, Describe.Map(entry.GetValueOrDefault("ometa"), "The metadata of object " + name))
    {
        _file = file;
        _entry = entry;
    }

    /// <inheritdoc/>
    public override bool IsAvailable => MeldReader.TryLocate(_entry, out _, out _);

    private void Locate(out long offset, out long length)
    {
        if (!MeldReader.TryLocate(_entry, out offset, out length))
        {
            throw new MissingDataException("The fields of object " + Name + " are not in the file: its location is not two unsigned integers, as an interrupted writer leaves it (CLARIFICATIONS.md 6.4)");
        }
    }

    private ReconMap Decode(byte[] bytes, int count)
    {
        object? value = MsgpackCodec.Decode(bytes, 0, count);
        return value as ReconMap ?? throw new ReconFormatException("The block of object " + Name + " is " + Describe.TypeOf(value) + ", not a map (CLARIFICATIONS.md 5.4)");
    }

    /// <inheritdoc/>
    public override ReconMap GetFields()
    {
        Locate(out long offset, out long length);
        byte[] bytes = _file.ReadBlock(offset, length, "Object " + Name, out int count);
        return Decode(bytes, count);
    }

    /// <inheritdoc/>
    public override async Task<ReconMap> GetFieldsAsync(CancellationToken cancellationToken = default)
    {
        Locate(out long offset, out long length);
        var (bytes, count) = await _file.ReadBlockAsync(offset, length, "Object " + Name, cancellationToken).ConfigureAwait(false);
        return Decode(bytes, count);
    }
}

/// <summary>A cached column's key: its block, and whether it was unshuffled.</summary>
internal readonly struct BlockKey : IEquatable<BlockKey>
{
    public BlockKey(long offset, long length, bool shuffle)
    {
        Offset = offset;
        Length = length;
        Shuffle = shuffle;
    }

    public long Offset { get; }

    public long Length { get; }

    public bool Shuffle { get; }

    public bool Equals(BlockKey other) => Offset == other.Offset && Length == other.Length && Shuffle == other.Shuffle;

    public override bool Equals(object? obj) => obj is BlockKey k && Equals(k);

    public override int GetHashCode() => (Offset.GetHashCode() * 397) ^ Length.GetHashCode() ^ (Shuffle ? 1 : 0);
}

/// <summary>A least-recently-used cache of decoded columns, bounded by their size. Thread safe.</summary>
internal sealed class BlockCache
{
    private readonly long _limit;
    private readonly Dictionary<BlockKey, LinkedListNode<KeyValuePair<BlockKey, Column>>> _index = new();
    private readonly LinkedList<KeyValuePair<BlockKey, Column>> _order = new();
    private readonly object _lock = new();
    private long _size;

    public BlockCache(long limit) => _limit = limit;

    public Column? Get(BlockKey key)
    {
        if (_limit == 0) return null;
        lock (_lock)
        {
            if (!_index.TryGetValue(key, out var node)) return null;
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Value;
        }
    }

    public void Add(BlockKey key, Column column)
    {
        long size = column.Size;
        if (size > _limit) return;
        lock (_lock)
        {
            if (_index.TryGetValue(key, out var old))
            {
                _order.Remove(old);
                _size -= old.Value.Value.Size;
            }
            var node = _order.AddFirst(new KeyValuePair<BlockKey, Column>(key, column));
            _index[key] = node;
            _size += size;
            while (_size > _limit && _order.Last != null)
            {
                var last = _order.Last;
                _order.RemoveLast();
                _index.Remove(last.Value.Key);
                _size -= last.Value.Value.Size;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _index.Clear();
            _order.Clear();
            _size = 0;
        }
    }
}

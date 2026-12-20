// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using ReconFormat.Codecs;
using ReconFormat.Msgpack;
using ReconFormat.Writing;

namespace ReconFormat;

/// <summary>How a <see cref="MeldWriter"/> stores its data blocks (CLARIFICATIONS.md 7.1).</summary>
public enum MeldCodec
{
    /// <summary>Each block an independent gzip member (<c>"comp": "gzip"</c>), the default (7.6).</summary>
    Gzip,

    /// <summary>Uncompressed msgpack (<c>"comp": false</c>).</summary>
    None,

    /// <summary>bzip2 (<c>"comp": true</c>): readable, but not written by this library (<see cref="UnsupportedCodecException"/>).</summary>
    Bzip2,
}

/// <summary>Options for a <see cref="MeldWriter"/>.</summary>
public sealed class MeldWriterOptions
{
    /// <summary>The file metadata (<c>fmeta</c>): a map with string keys, or null.</summary>
    public object? Metadata { get; set; }

    /// <summary>How data blocks are stored. Default <see cref="MeldCodec.Gzip"/>.</summary>
    public MeldCodec Codec { get; set; } = MeldCodec.Gzip;

    /// <summary>
    /// Stores columns that are all float 64 (or all float 32) with the shuffle
    /// filter (7.7), which compresses them better. Only with a compressing codec;
    /// ignored for <see cref="MeldCodec.None"/>. Default true.
    /// </summary>
    public bool Shuffle { get; set; } = true;

    /// <summary>
    /// Stores the doubles of every column as float 32: the producer's choice of
    /// single precision for the file (2.2.2). Objects and metadata keep float 64.
    /// Default false.
    /// </summary>
    public bool Single { get; set; }

    /// <summary>Leave a stream passed to the writer open when the writer is closed. Default false.</summary>
    public bool LeaveOpen { get; set; }
}

/// <summary>
/// Writes a meld file: declare tables (signals, aliases) and objects, write the
/// header, then write each column and object once, in any order.
/// </summary>
/// <remarks>
/// <para><see cref="WriteHeader"/> (called by the first write if need be) writes
/// the header with a 9-byte placeholder for every offset and length
/// (CLARIFICATIONS.md 6.1). Each column is compressed and appended as soon as it
/// is written, so only one column is held at a time, and files may pass 4 GiB.
/// <see cref="Close"/> rewrites the header in place with the real offsets as
/// 9-byte uint 64s. With gzip and shuffle, the first header gives every variable
/// <c>"f": "shuffle"</c>, and the rewrite drops it from columns that were not
/// shuffled: the header then shrinks, its length is updated and the gap is
/// zeroed (6.2, 6.3). A writer stopped before <see cref="Close"/> leaves the
/// placeholders, which readers report as missing data (6.4).</para>
/// <para>An alias is stored as its signal's block with its own transform (5.3.3).
/// <c>fmeta</c>, <c>tmeta</c>, <c>vmeta</c> and <c>comp</c> are always written,
/// because older readers require them.</para>
/// <para>The sink must be able to write at an offset: a file, a seekable stream
/// or a positional callback. Not thread safe.</para>
/// </remarks>
public sealed class MeldWriter : IDisposable
{
    /// <summary>The 9-byte placeholder: fixstr "????????", not an integer, so read as missing (6.4).</summary>
    private static readonly byte[] Placeholder = { 0xa8, 0x3f, 0x3f, 0x3f, 0x3f, 0x3f, 0x3f, 0x3f, 0x3f };

    private readonly Sink _sink;
    private readonly byte[]? _metadata;
    private readonly FileDefinition _names = new();
    private readonly List<MeldTableWriter> _tables = new();
    private readonly List<MeldObjectWriter> _objects = new();
    private int _headerLength;
    private long _end;
    private State _state;
    private Exception? _failure;

    private enum State { Declaring, Writing, Closed }

    /// <summary>Creates (or replaces) a meld file.</summary>
    /// <exception cref="UnsupportedCodecException">The codec is bzip2, which this library does not write.</exception>
    public MeldWriter(string path, MeldWriterOptions? options = null)
        : this(CheckedOptions(options), o => Sink.ForFile(path))
    {
    }

    /// <summary>Writes a meld to a seekable stream; the file starts at the stream's current position.</summary>
    public MeldWriter(Stream stream, MeldWriterOptions? options = null)
        : this(CheckedOptions(options), o =>
        {
            if (stream is null) throw new ArgumentNullException(nameof(stream));
            if (!stream.CanSeek) throw new ArgumentException("A meld writer needs a seekable stream: the header is rewritten at the end", nameof(stream));
            return new StreamSink(stream, o.LeaveOpen);
        })
    {
    }

    /// <summary>
    /// Writes a meld through a callback given each run of bytes and the offset
    /// from the start of the file it goes at (the header is written twice; the
    /// buffer is reused afterwards: copy what you keep).
    /// </summary>
    public MeldWriter(Action<long, byte[], int, int> writeAt, MeldWriterOptions? options = null)
        : this(CheckedOptions(options), o => new PositionalCallbackSink(writeAt))
    {
    }

    private MeldWriter(MeldWriterOptions options, Func<MeldWriterOptions, Sink> sink)
    {
        Codec = options.Codec;
        Shuffle = options.Shuffle && Codec != MeldCodec.None;
        Single = options.Single;
        _metadata = WriterSupport.EncodeMap(options.Metadata, "The file metadata", nameof(options));
        _sink = sink(options);
    }

    private static MeldWriterOptions CheckedOptions(MeldWriterOptions? options)
    {
        options ??= new MeldWriterOptions();
        switch (options.Codec)
        {
            case MeldCodec.Gzip:
            case MeldCodec.None:
                return options;
            case MeldCodec.Bzip2:
                throw new UnsupportedCodecException("bzip2", "This library reads bzip2 melds but does not write them: melds are written with gzip (CLARIFICATIONS.md 7.6)");
            default:
                throw new ArgumentOutOfRangeException(nameof(options), "Unknown codec " + options.Codec);
        }
    }

    /// <summary>How the data blocks are stored.</summary>
    public MeldCodec Codec { get; }

    /// <summary>Whether float columns are stored shuffled (7.7).</summary>
    public bool Shuffle { get; }

    /// <summary>Whether column doubles are stored as float 32.</summary>
    public bool Single { get; }

    /// <summary>The tables declared, in order.</summary>
    public IReadOnlyList<MeldTableWriter> Tables => _tables;

    /// <summary>The objects declared, in order.</summary>
    public IReadOnlyList<MeldObjectWriter> Objects => _objects;

    /// <summary>Whether the header has been written (nothing more can be declared).</summary>
    public bool IsHeaderWritten => _state != State.Declaring;

    /// <summary>The length of the file so far.</summary>
    public long Length => _end;

    /// <summary>Declares a table. Names of tables and objects must all differ (4.1).</summary>
    public MeldTableWriter AddTable(string name, object? metadata = null)
    {
        CheckDeclaring();
        byte[] encoded = WriterSupport.EncodeName(name, "table");
        var definition = new TableDefinition(name, encoded, WriterSupport.EncodeMap(metadata, "The metadata of table " + name, nameof(metadata)));
        _names.Claim(name);
        var t = new MeldTableWriter(this, definition);
        _tables.Add(t);
        return t;
    }

    /// <summary>Declares an object.</summary>
    public MeldObjectWriter AddObject(string name, object? metadata = null)
    {
        CheckDeclaring();
        byte[] encoded = WriterSupport.EncodeName(name, "object");
        byte[]? m = WriterSupport.EncodeMap(metadata, "The metadata of object " + name, nameof(metadata));
        _names.Claim(name);
        var o = new MeldObjectWriter(this, name, encoded, m);
        _objects.Add(o);
        return o;
    }

    /// <summary>Ends the declarations and writes the header, with placeholders. Done by the first write if need be.</summary>
    public void WriteHeader()
    {
        CheckDeclaring();
        byte[] header = Header(reserve: true);
        _headerLength = header.Length;
        var lead = new byte[Recon.HeaderOffset];
        System.Text.Encoding.ASCII.GetBytes(Recon.MeldIdentifier, 0, Recon.IdentifierLength, lead, 0);
        WriteUInt32BE(lead, Recon.IdentifierLength, (uint)header.Length);
        _state = State.Writing;
        Guard(() =>
        {
            _sink.WriteAt(0, lead, 0, lead.Length);
            _sink.WriteAt(Recon.HeaderOffset, header, 0, header.Length);
        });
        _end = Recon.HeaderOffset + header.Length;
    }

    /// <summary>
    /// Rewrites the header with every block's place and closes the file.
    /// </summary>
    /// <param name="allowMissing">Close even though some signals or objects were never written: they keep their placeholders and read as missing (6.4). Default false.</param>
    /// <exception cref="InvalidOperationException">A signal or object was never written and <paramref name="allowMissing"/> is false. The file is left as an interrupted writer leaves it, and closed.</exception>
    public void Close(bool allowMissing = false)
    {
        if (_state == State.Closed) return;
        try
        {
            if (_failure != null) return;
            if (_state == State.Declaring) WriteHeader();
            List<string> missing = Missing();
            if (missing.Count > 0 && !allowMissing)
            {
                throw new InvalidOperationException("Never written: " + string.Join(", ", missing.GetRange(0, Math.Min(5, missing.Count))) + (missing.Count > 5 ? ", ..." : ""));
            }
            RewriteHeader();
            Guard(() => _sink.Flush());
        }
        finally
        {
            _state = State.Closed;
            _sink.Dispose();
        }
    }

    /// <summary>
    /// Closes the writer, rewriting the header with what was written; anything
    /// never written reads as missing data (<see cref="Close(bool)"/> with true).
    /// </summary>
    public void Dispose() => Close(allowMissing: true);

    private void RewriteHeader()
    {
        byte[] header = Header(reserve: false);
        if (header.Length > _headerLength) throw new InvalidOperationException("internal: the meld header grew");
        Guard(() =>
        {
            if (header.Length < _headerLength)
            {
                var length = new byte[4];
                WriteUInt32BE(length, 0, (uint)header.Length);
                _sink.WriteAt(Recon.IdentifierLength, length, 0, 4);
                var zeros = new byte[_headerLength - header.Length];
                _sink.WriteAt(Recon.HeaderOffset + header.Length, zeros, 0, zeros.Length);
            }
            _sink.WriteAt(Recon.HeaderOffset, header, 0, header.Length);
        });
    }

    private List<string> Missing()
    {
        var missing = new List<string>();
        foreach (var t in _tables)
        {
            foreach (var s in t.Definition.Signals)
            {
                if (s.Offset < 0) missing.Add(t.Name + "." + s.Name);
            }
        }
        foreach (var o in _objects) if (o.Offset < 0) missing.Add(o.Name);
        return missing;
    }

    /// <summary>The header; <paramref name="reserve"/> gives a filter to every variable that may get one.</summary>
    private byte[] Header(bool reserve)
    {
        var h = WriterSupport.NewWriter(1024);
        h.WriteMapHeader(4);
        h.Write("fmeta");
        h.Metadata(_metadata);
        h.Write("tabs");
        h.WriteMapHeader(_tables.Count);
        foreach (var tw in _tables)
        {
            TableDefinition t = tw.Definition;
            h.Raw(t.EncodedName);
            h.WriteMapHeader(4);
            h.Write("vars");
            h.WriteArrayHeader(t.Variables.Count);
            foreach (var v in t.Variables) h.Raw(v.EncodedName);
            h.Write("toff");
            h.WriteMapHeader(t.Variables.Count);
            foreach (var v in t.Variables)
            {
                VariableDefinition block = v.Signal ?? v;
                // An alias carries its signal's filter (7.7)
                bool filtered = reserve ? Shuffle : block.Offset >= 0 && block.Shuffled;
                h.Raw(v.EncodedName);
                h.WriteMapHeader(2 + (v.Transform is null ? 0 : 1) + (filtered ? 1 : 0));
                Location(h, block.Offset, block.Length);
                if (v.Transform != null)
                {
                    h.Write("t");
                    h.Write(v.Transform);
                }
                if (filtered)
                {
                    h.Write("f");
                    h.Write("shuffle");
                }
            }
            h.Write("tmeta");
            h.Metadata(t.Metadata);
            h.Write("vmeta");
            t.WriteVmeta(h);
        }
        h.Write("objs");
        h.WriteMapHeader(_objects.Count);
        foreach (var o in _objects)
        {
            h.Raw(o.EncodedName);
            h.WriteMapHeader(3);
            Location(h, o.Offset, o.Length);
            h.Write("ometa");
            h.Metadata(o.Metadata);
        }
        h.Write("comp");
        if (Codec == MeldCodec.Gzip) h.Write("gzip");
        else h.Write(false);
        return h.ToArray();
    }

    private static void Location(MsgpackWriter h, long offset, long length)
    {
        h.Write("i");
        if (offset >= 0) h.WriteUInt64Full((ulong)offset);
        else h.Raw(Placeholder);
        h.Write("l");
        if (offset >= 0) h.WriteUInt64Full((ulong)length);
        else h.Raw(Placeholder);
    }

    /// <summary>Compresses and appends a block; returns its offset and stored length.</summary>
    internal (long Offset, long Length) Block(MsgpackWriter body)
    {
        CheckWriting();
        byte[] bytes;
        int count;
        if (Codec == MeldCodec.Gzip)
        {
            bytes = GzipWriter.Compress(body.GetBuffer(), 0, body.Length);
            count = bytes.Length;
        }
        else
        {
            bytes = body.GetBuffer();
            count = body.Length;
        }
        long at = _end;
        Guard(() => _sink.WriteAt(at, bytes, 0, count));
        _end += count;
        return (at, count);
    }

    /// <summary>For tests: leaves a gap of <paramref name="bytes"/> before the next block, as if earlier blocks filled it.</summary>
    internal void SkipForTesting(long bytes)
    {
        CheckWriting();
        _end += bytes;
    }

    private void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            _failure = e;
            throw;
        }
    }

    internal void CheckDeclaring()
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(MeldWriter));
        if (_state != State.Declaring) throw new InvalidOperationException("The header has been written: nothing more can be declared");
    }

    internal void CheckWriting()
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(MeldWriter));
        if (_failure != null) throw new InvalidOperationException("An earlier write to the file failed", _failure);
        if (_state == State.Declaring) WriteHeader();
    }

    private static void WriteUInt32BE(byte[] b, int at, uint v)
    {
        b[at] = (byte)(v >> 24);
        b[at + 1] = (byte)(v >> 16);
        b[at + 2] = (byte)(v >> 8);
        b[at + 3] = (byte)v;
    }
}

/// <summary>A table of a <see cref="MeldWriter"/>: declare its signals and aliases, then write each signal's column once.</summary>
public sealed class MeldTableWriter
{
    private readonly MeldWriter _file;

    internal MeldTableWriter(MeldWriter file, TableDefinition definition)
    {
        _file = file;
        Definition = definition;
    }

    internal TableDefinition Definition { get; }

    /// <summary>The table's name.</summary>
    public string Name => Definition.Name;

    /// <summary>The number of values in each column: set by the first column written, null before.</summary>
    public int? RowCount { get; private set; }

    /// <summary>Declares a signal.</summary>
    /// <param name="name">Its name, unique among the table's signals and aliases (4.2).</param>
    /// <param name="metadata">Its metadata (its <c>vmeta</c> entry), or null.</param>
    public MeldTableWriter AddSignal(string name, object? metadata = null)
    {
        _file.CheckDeclaring();
        Definition.AddSignal(name, metadata);
        return this;
    }

    /// <summary>
    /// Declares an alias of a signal declared before it: stored as the signal's
    /// block with the alias's transform (5.3.3).
    /// </summary>
    /// <exception cref="InvalidTransformException">The transform is not in the grammar of 8.1.</exception>
    public MeldTableWriter AddAlias(string name, string of, string? transform = null, object? metadata = null)
    {
        _file.CheckDeclaring();
        Definition.AddAlias(name, of, transform, metadata);
        return this;
    }

    /// <summary>Declares an alias with a <see cref="Transform"/> (null for none).</summary>
    public MeldTableWriter AddAlias(string name, string of, Transform? transform, object? metadata = null) =>
        AddAlias(name, of, transform?.Format(), metadata);

    /// <summary>Writes a signal's column of doubles: float 64 (float 32 with <see cref="MeldWriterOptions.Single"/>), shuffled if the writer shuffles.</summary>
    public void Write(string signal, double[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        VariableDefinition v = Begin(signal, values.Length);
        if (_file.Single)
        {
            WriteFloats(v, ToSingle(values));
            return;
        }
        var body = WriterSupport.NewWriter(16 + (9 * values.Length));
        bool shuffle = _file.Shuffle && values.Length > 0;
        if (shuffle) body.WriteFloat64ArrayShuffled(values);
        else body.WriteFloat64Array(values);
        End(v, body, shuffle);
    }

    /// <summary>Writes a signal's column of float 32s, shuffled if the writer shuffles.</summary>
    public void Write(string signal, float[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        WriteFloats(Begin(signal, values.Length), values);
    }

    /// <summary>
    /// Writes a signal's column of any values the format holds (see
    /// <see cref="MsgpackWriter.WriteValue(object)"/>): integers, booleans,
    /// strings, nil, arrays, maps, floats. A column that turns out to be all
    /// <see cref="double"/> (or all <see cref="float"/>) is written as by the
    /// typed overloads.
    /// </summary>
    public void Write(string signal, IEnumerable values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        switch (values)
        {
            case double[] d: Write(signal, d); return;
            case float[] f: Write(signal, f); return;
        }
        var list = new List<object?>();
        foreach (object? x in values) list.Add(x);
        if (list.Count > 0)
        {
            bool allDouble = true, allFloat = true;
            foreach (object? x in list)
            {
                allDouble &= x is double;
                allFloat &= x is float;
            }
            if (allDouble)
            {
                var d = new double[list.Count];
                for (int i = 0; i < d.Length; i++) d[i] = (double)list[i]!;
                Write(signal, d);
                return;
            }
            if (allFloat)
            {
                var f = new float[list.Count];
                for (int i = 0; i < f.Length; i++) f[i] = (float)list[i]!;
                Write(signal, f);
                return;
            }
        }
        VariableDefinition v = Begin(signal, list.Count);
        var body = WriterSupport.NewWriter();
        body.WriteArrayHeader(list.Count);
        foreach (object? x in list)
        {
            if (_file.Single && x is double dx) body.Write((float)dx);
            else body.WriteValue(x);
        }
        End(v, body, false);
    }

    private void WriteFloats(VariableDefinition v, float[] values)
    {
        var body = WriterSupport.NewWriter(16 + (5 * values.Length));
        bool shuffle = _file.Shuffle && values.Length > 0;
        if (shuffle) body.WriteFloat32ArrayShuffled(values);
        else body.WriteFloat32Array(values);
        End(v, body, shuffle);
    }

    private static float[] ToSingle(double[] values)
    {
        var f = new float[values.Length];
        for (int i = 0; i < f.Length; i++) f[i] = (float)values[i];
        return f;
    }

    private VariableDefinition Begin(string signal, int count)
    {
        if (signal is null) throw new ArgumentNullException(nameof(signal));
        _file.CheckWriting();
        if (!Definition.TryGet(signal, out VariableDefinition? found) || found is null || found.IsAlias)
        {
            throw new ArgumentException(signal + " is not a signal of " + Name + " (an alias is stored as its signal's column)", nameof(signal));
        }
        VariableDefinition v = found;
        if (v.Offset >= 0) throw new InvalidOperationException(Name + "." + signal + " has been written already");
        if (RowCount is int n && n != count)
        {
            throw new ArgumentException("Every column of " + Name + " must hold " + n + " values, not " + count + " (CLARIFICATIONS.md 5.3.4)", "values");
        }
        return v;
    }

    private void End(VariableDefinition v, MsgpackWriter body, bool shuffled)
    {
        var (offset, length) = _file.Block(body);
        v.Offset = offset;
        v.Length = length;
        v.Shuffled = shuffled;
        RowCount ??= CountOf(body);
    }

    private int CountOf(MsgpackWriter body)
    {
        var r = new MsgpackReader(body.GetBuffer(), 0, body.Length);
        r.TryReadArrayHeader(out int n);
        return n;
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>An object of a <see cref="MeldWriter"/>: its fields are written once, as one map.</summary>
public sealed class MeldObjectWriter
{
    private readonly MeldWriter _file;

    internal MeldObjectWriter(MeldWriter file, string name, byte[] encodedName, byte[]? metadata)
    {
        _file = file;
        Name = name;
        EncodedName = encodedName;
        Metadata = metadata;
    }

    /// <summary>The object's name.</summary>
    public string Name { get; }

    internal byte[] EncodedName { get; }

    internal byte[]? Metadata { get; }

    internal long Offset { get; private set; } = -1;

    internal long Length { get; private set; }

    /// <summary>Whether the fields have been written.</summary>
    public bool IsWritten => Offset >= 0;

    /// <summary>
    /// Writes the object's fields (5.4): a <see cref="ReconMap"/>,
    /// <see cref="IDictionary"/> or key/value pairs with string keys.
    /// </summary>
    public void Write(object fields)
    {
        if (fields is null) throw new ArgumentNullException(nameof(fields));
        _file.CheckWriting();
        if (Offset >= 0) throw new InvalidOperationException("Object " + Name + " has been written already");
        byte[] encoded = WriterSupport.EncodeMap(fields, "The fields of " + Name, nameof(fields)) ?? WriterSupport.EmptyMap;
        var body = WriterSupport.NewWriter(encoded.Length);
        body.Raw(encoded);
        var (offset, length) = _file.Block(body);
        Offset = offset;
        Length = length;
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using ReconFormat.Msgpack;
using ReconFormat.Writing;

namespace ReconFormat;

/// <summary>Options for a <see cref="WallWriter"/>.</summary>
public sealed class WallWriterOptions
{
    /// <summary>
    /// The file metadata (<c>fmeta</c>): a <see cref="ReconMap"/>, an
    /// <see cref="System.Collections.IDictionary"/> or key/value pairs, with string keys.
    /// </summary>
    public object? Metadata { get; set; }

    /// <summary>Leave a stream passed to the writer open when the writer is closed. Default false.</summary>
    public bool LeaveOpen { get; set; }

    /// <summary>
    /// How many bytes of complete entries are held before they are written to
    /// the file (default 64 KiB). <see cref="WallWriter.Flush"/> writes them at once.
    /// </summary>
    public int BufferSize { get; set; } = 1 << 16;
}

/// <summary>
/// Writes a wall file: declare tables (signals, aliases) and objects, then
/// append rows and field entries as a simulation produces them.
/// </summary>
/// <remarks>
/// <para>The header is written when the first row or field entry is added (or
/// at <see cref="WriteHeader"/>, <see cref="Flush"/> or <see cref="Close"/>);
/// nothing can be declared after it. Entries are held in a buffer and written
/// whole, so the file only ever ends inside an entry if the process stops while
/// the operating system writes one; <see cref="Flush"/> writes every complete
/// entry and flushes the stream, so readers (which may open the file while it
/// is being written) see every row added so far.</para>
/// <para>Optional maps follow CLARIFICATIONS.md 3: <c>fmeta</c>, <c>tmeta</c>,
/// <c>vmeta</c> and <c>als</c> are always written (empty if need be) because older
/// readers require them; a <c>vmeta</c> entry is written only for a variable that
/// has metadata, an alias's <c>t</c> only when it has a transform, and no key is
/// ever nil.</para>
/// <para>Not thread safe: use one writer from one thread at a time.</para>
/// </remarks>
public sealed class WallWriter : IDisposable
{
    private readonly Sink _sink;
    private readonly byte[]? _metadata;
    private readonly int _bufferSize;
    private readonly FileDefinition _names = new();
    private readonly List<WallTableWriter> _tables = new();
    private readonly List<WallObjectWriter> _objects = new();
    private readonly MsgpackWriter _pending = WriterSupport.NewWriter(1 << 12);
    private State _state;
    private Exception? _failure;

    private enum State { Declaring, Writing, Closed }

    /// <summary>Creates (or replaces) a wall file. It is shared for reading, so it can be read while written.</summary>
    public WallWriter(string path, WallWriterOptions? options = null)
        : this(Sink.ForFile(path), options)
    {
    }

    /// <summary>Writes a wall to a stream, from its current position. Seeking is not needed.</summary>
    public WallWriter(Stream stream, WallWriterOptions? options = null)
        : this(new StreamSink(stream, options?.LeaveOpen ?? false), options)
    {
    }

    /// <summary>
    /// Writes a wall through a callback that is given each run of bytes to
    /// append (the buffer is reused afterwards: copy what you keep).
    /// </summary>
    public WallWriter(Action<byte[], int, int> write, WallWriterOptions? options = null)
        : this(new AppendCallbackSink(write), options)
    {
    }

    private WallWriter(Sink sink, WallWriterOptions? options)
    {
        _sink = sink;
        try
        {
            options ??= new WallWriterOptions();
            if (options.BufferSize < 0) throw new ArgumentOutOfRangeException(nameof(options), "BufferSize must not be negative");
            _bufferSize = options.BufferSize;
            _metadata = WriterSupport.EncodeMap(options.Metadata, "The file metadata", nameof(options));
        }
        catch
        {
            sink.Dispose();
            throw;
        }
    }

    /// <summary>The tables declared, in order.</summary>
    public IReadOnlyList<WallTableWriter> Tables => _tables;

    /// <summary>The objects declared, in order.</summary>
    public IReadOnlyList<WallObjectWriter> Objects => _objects;

    /// <summary>Whether the header has been written (nothing more can be declared).</summary>
    public bool IsHeaderWritten => _state != State.Declaring;

    /// <summary>Declares a table. Names of tables and objects must all differ (4.1).</summary>
    /// <param name="name">The table's name.</param>
    /// <param name="metadata">Its metadata (<c>tmeta</c>), or null.</param>
    public WallTableWriter AddTable(string name, object? metadata = null)
    {
        CheckDeclaring();
        byte[] encoded = WriterSupport.EncodeName(name, "table");
        var definition = new TableDefinition(name, encoded, WriterSupport.EncodeMap(metadata, "The metadata of table " + name, nameof(metadata)));
        _names.Claim(name);
        var t = new WallTableWriter(this, definition);
        _tables.Add(t);
        return t;
    }

    /// <summary>Declares an object, whose fields are written by field entries.</summary>
    /// <param name="name">The object's name.</param>
    /// <param name="metadata">Its metadata, or null.</param>
    public WallObjectWriter AddObject(string name, object? metadata = null)
    {
        CheckDeclaring();
        byte[] encoded = WriterSupport.EncodeName(name, "object");
        byte[]? m = WriterSupport.EncodeMap(metadata, "The metadata of object " + name, nameof(metadata));
        _names.Claim(name);
        var o = new WallObjectWriter(this, name, encoded, m);
        _objects.Add(o);
        return o;
    }

    /// <summary>Ends the declarations and queues the header. Done automatically by the first entry.</summary>
    public void WriteHeader()
    {
        CheckDeclaring();
        var h = WriterSupport.NewWriter(1024);
        h.WriteMapHeader(3);
        h.Write("fmeta");
        h.Metadata(_metadata);
        h.Write("tabs");
        h.WriteMapHeader(_tables.Count);
        foreach (WallTableWriter tw in _tables)
        {
            TableDefinition t = tw.Definition;
            h.Raw(t.EncodedName);
            h.WriteMapHeader(4);
            h.Write("sigs");
            h.WriteArrayHeader(t.Signals.Count);
            foreach (var s in t.Signals) h.Raw(s.EncodedName);
            h.Write("als");
            h.WriteMapHeader(t.Aliases.Count);
            foreach (var a in t.Aliases)
            {
                h.Raw(a.EncodedName);
                h.WriteMapHeader(a.Transform is null ? 1 : 2);
                h.Write("s");
                h.Raw(a.Signal!.EncodedName);
                if (a.Transform != null)
                {
                    h.Write("t");
                    h.Write(a.Transform);
                }
            }
            h.Write("tmeta");
            h.Metadata(t.Metadata);
            h.Write("vmeta");
            t.WriteVmeta(h);
        }
        h.Write("objs");
        h.WriteMapHeader(_objects.Count);
        foreach (WallObjectWriter o in _objects)
        {
            h.Raw(o.EncodedName);
            h.Metadata(o.Metadata);
        }
        byte[] ident = System.Text.Encoding.ASCII.GetBytes(Recon.WallIdentifier);
        _pending.WriteRaw(ident, 0, ident.Length);
        _pending.WriteRaw(new byte[4], 0, 4);
        _pending.PatchUInt32(Recon.IdentifierLength, (uint)h.Length);
        _pending.WriteRaw(h.GetBuffer(), 0, h.Length);
        _state = State.Writing;
    }

    /// <summary>
    /// Writes every complete entry added so far to the file and flushes it, so
    /// that a reader opening the file sees them.
    /// </summary>
    public void Flush()
    {
        CheckWriting();
        WritePending();
        Guard(() => _sink.Flush());
    }

    /// <summary>Writes what is left (the header too, if nothing was added) and closes the file.</summary>
    public void Close()
    {
        if (_state == State.Closed) return;
        try
        {
            if (_failure is null)
            {
                if (_state == State.Declaring) WriteHeader();
                WritePending();
                Guard(() => _sink.Flush());
            }
        }
        finally
        {
            _state = State.Closed;
            _sink.Dispose();
        }
    }

    /// <summary>Closes the writer (<see cref="Close"/>).</summary>
    public void Dispose() => Close();

    // ---- Entries ----

    /// <summary>Begins an entry: a one-key map whose key is <paramref name="name"/>. Returns where it starts.</summary>
    internal int BeginEntry(byte[] name)
    {
        if (_state == State.Declaring) WriteHeader();
        CheckWriting();
        int start = _pending.Length;
        _pending.WriteRaw(new byte[4], 0, 4);
        _pending.WriteMapHeader(1);
        _pending.Raw(name);
        return start;
    }

    internal MsgpackWriter Pending => _pending;

    /// <summary>Sets the entry's length; writes the buffer out if it is full.</summary>
    internal void EndEntry(int start)
    {
        _pending.PatchUInt32(start, (uint)(_pending.Length - start - 4));
        if (_pending.Length >= _bufferSize) WritePending();
    }

    /// <summary>Forgets an entry that could not be written whole (never a partial row: 9.3).</summary>
    internal void CancelEntry(int start) => _pending.Truncate(start);

    private void WritePending()
    {
        if (_pending.Length == 0) return;
        Guard(() => _sink.Append(_pending.GetBuffer(), 0, _pending.Length));
        _pending.Clear();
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
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(WallWriter));
        if (_state != State.Declaring) throw new InvalidOperationException("The header has been written: nothing more can be declared");
    }

    private void CheckWriting()
    {
        if (_state == State.Closed) throw new ObjectDisposedException(nameof(WallWriter));
        if (_failure != null) throw new InvalidOperationException("An earlier write to the file failed", _failure);
        if (_state == State.Declaring) WriteHeader();
    }
}

/// <summary>A table of a <see cref="WallWriter"/>: declare its signals and aliases, then add rows.</summary>
public sealed class WallTableWriter
{
    private readonly WallWriter _file;

    internal WallTableWriter(WallWriter file, TableDefinition definition)
    {
        _file = file;
        Definition = definition;
    }

    internal TableDefinition Definition { get; }

    /// <summary>The table's name.</summary>
    public string Name => Definition.Name;

    /// <summary>The number of signals: the values each row holds.</summary>
    public int SignalCount => Definition.Signals.Count;

    /// <summary>The number of rows added.</summary>
    public long RowCount { get; private set; }

    /// <summary>Declares a signal: a column every row holds a value for.</summary>
    /// <param name="name">Its name, unique among the table's signals and aliases (4.2).</param>
    /// <param name="metadata">Its metadata (its <c>vmeta</c> entry), or null.</param>
    public WallTableWriter AddSignal(string name, object? metadata = null)
    {
        _file.CheckDeclaring();
        Definition.AddSignal(name, metadata);
        return this;
    }

    /// <summary>
    /// Declares an alias: a signal's values with a transform applied when read
    /// (CLARIFICATIONS.md 5.2, 8). The signal must be declared first.
    /// </summary>
    /// <param name="name">The alias's name.</param>
    /// <param name="of">The signal it is an alias of.</param>
    /// <param name="transform"><c>inv</c>, <c>aff(s,o)</c>, or null for none (8.1).</param>
    /// <param name="metadata">Its metadata, or null.</param>
    /// <exception cref="InvalidTransformException">The transform is not in the grammar of 8.1.</exception>
    public WallTableWriter AddAlias(string name, string of, string? transform = null, object? metadata = null)
    {
        _file.CheckDeclaring();
        Definition.AddAlias(name, of, transform, metadata);
        return this;
    }

    /// <summary>Declares an alias with a <see cref="Transform"/> (null for none).</summary>
    public WallTableWriter AddAlias(string name, string of, Transform? transform, object? metadata = null) =>
        AddAlias(name, of, transform?.Format(), metadata);

    /// <summary>Adds a row of doubles, one per signal in declaration order, each written as float 64.</summary>
    public void AddRow(double[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        CheckLength(values.Length);
        int start = _file.BeginEntry(Definition.EncodedName);
        MsgpackWriter w = _file.Pending;
        w.WriteFloat64Array(values);
        _file.EndEntry(start);
        RowCount++;
    }

    /// <summary>
    /// Adds a row: one value per signal in declaration order, of any type the
    /// format holds (see <see cref="MsgpackWriter.WriteValue(object)"/>; a
    /// <see cref="float"/> is stored as float 32, a <see cref="double"/> as float 64).
    /// Nothing is written if a value cannot be.
    /// </summary>
    public void AddRow(params object?[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        CheckLength(values.Length);
        int start = _file.BeginEntry(Definition.EncodedName);
        MsgpackWriter w = _file.Pending;
        try
        {
            w.WriteArrayHeader(values.Length);
            foreach (object? v in values) w.WriteValue(v);
        }
        catch
        {
            _file.CancelEntry(start);
            throw;
        }
        _file.EndEntry(start);
        RowCount++;
    }

    private void CheckLength(int n)
    {
        if (n != Definition.Signals.Count)
        {
            throw new ArgumentException("A row of " + Name + " needs " + Definition.Signals.Count + " values, one per signal, not " + n + " (CLARIFICATIONS.md 5.1.2)", "values");
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

/// <summary>An object of a <see cref="WallWriter"/>, written as field entries.</summary>
public sealed class WallObjectWriter
{
    private readonly WallWriter _file;

    internal WallObjectWriter(WallWriter file, string name, byte[] encodedName, byte[]? metadata)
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

    /// <summary>
    /// Adds a field entry: the fields given replace any earlier values of the
    /// same fields (5.1.5). <paramref name="fields"/> is a <see cref="ReconMap"/>,
    /// <see cref="System.Collections.IDictionary"/> or key/value pairs with string keys.
    /// </summary>
    public void AddFields(object fields)
    {
        if (fields is null) throw new ArgumentNullException(nameof(fields));
        byte[] encoded = WriterSupport.EncodeMap(fields, "The fields of " + Name, nameof(fields)) ?? WriterSupport.EmptyMap;
        int start = _file.BeginEntry(EncodedName);
        _file.Pending.Raw(encoded);
        _file.EndEntry(start);
    }

    /// <summary>Adds a field entry setting one field.</summary>
    public void SetField(string field, object? value)
    {
        byte[] name = WriterSupport.EncodeName(field, "field");
        var w = WriterSupport.NewWriter();
        w.WriteValue(value);
        int start = _file.BeginEntry(EncodedName);
        MsgpackWriter p = _file.Pending;
        p.WriteMapHeader(1);
        p.Raw(name);
        p.WriteRaw(w.GetBuffer(), 0, w.Length);
        _file.EndEntry(start);
    }

    /// <inheritdoc/>
    public override string ToString() => Name;
}

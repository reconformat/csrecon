// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// Reads a wall file pushed to it in chunks, in one pass: the fixed bytes, the
/// header, then each entry as soon as all its bytes have arrived. Holds only the
/// decoded content and the entry being received.
/// </summary>
internal sealed class WallParser
{
    private enum State { Lead, Header, Length, Entry, Skip, Stopped }

    private readonly int _maxBlock;
    private byte[] _buf = new byte[1 << 16];
    private int _start, _end;
    private State _state = State.Lead;
    private long _need;
    private ReconMap? _header;
    private readonly Dictionary<string, TableDef> _tables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObjectDef> _objects = new(StringComparer.Ordinal);
    private readonly List<TableDef> _tableList = new();
    private readonly List<ObjectDef> _objectList = new();

    public WallParser(ReconReaderOptions options) => _maxBlock = options.MaxBlockSize;

    private int Available => _end - _start;

    /// <summary>Takes the next bytes of the file. Returns false once it needs no more (it stopped at an undecodable entry).</summary>
    public bool Feed(byte[] data, int offset, int count)
    {
        if (_state == State.Stopped) return false;
        if (_state == State.Skip)
        {
            long take = Math.Min(count, _need);
            _need -= take;
            if (_need == 0) throw TooLarge();
            return true;
        }
        Append(data, offset, count);
        Process();
        return _state != State.Stopped;
    }

    private ReconFormatException TooLarge() =>
        new("A wall entry is longer than ReconReaderOptions.MaxBlockSize (" + _maxBlock + " bytes)");

    private void Append(byte[] data, int offset, int count)
    {
        if (_end + count > _buf.Length)
        {
            int live = Available;
            if (live + count > _buf.Length)
            {
                long size = Math.Max(2L * _buf.Length, (long)live + count);
                if (size > ReconReaderOptions.MaxMaxBlockSize) size = (long)live + count;
                var bigger = new byte[size];
                Buffer.BlockCopy(_buf, _start, bigger, 0, live);
                _buf = bigger;
            }
            else
            {
                Buffer.BlockCopy(_buf, _start, _buf, 0, live);
            }
            _start = 0;
            _end = live;
        }
        Buffer.BlockCopy(data, offset, _buf, _end, count);
        _end += count;
    }

    private uint UInt32At(int i) => BigEndian.ReadUInt32(_buf, i);

    private void Process()
    {
        while (true)
        {
            switch (_state)
            {
                case State.Lead:
                    if (Available >= Recon.IdentifierLength) CheckIdentifier();
                    if (Available < Recon.HeaderOffset) return;
                    uint hlen = UInt32At(_start + Recon.IdentifierLength);
                    if (hlen > _maxBlock) throw new ReconFormatException("The header is " + hlen + " bytes long, more than ReconReaderOptions.MaxBlockSize");
                    _start += Recon.HeaderOffset;
                    _need = hlen;
                    _state = State.Header;
                    break;
                case State.Header:
                    if (Available < _need) return;
                    ReadHeader((int)_need);
                    _start += (int)_need;
                    _state = State.Length;
                    break;
                case State.Length:
                    if (Available < 4) return;
                    uint elen = UInt32At(_start);
                    _start += 4;
                    if (elen > _maxBlock)
                    {
                        if (Available >= elen) throw TooLarge();
                        _need = elen - Available;
                        _start = _end = 0;
                        _state = State.Skip;
                        return;
                    }
                    _need = elen;
                    _state = State.Entry;
                    break;
                case State.Entry:
                    if (Available < _need) return;
                    bool ok = Entry(_start, (int)_need);
                    _start += (int)_need;
                    if (!ok)
                    {
                        // 9.2: a complete entry that is not msgpack; stop there, as at an incomplete one
                        _state = State.Stopped;
                        _start = _end = 0;
                        return;
                    }
                    _state = State.Length;
                    break;
                default:
                    return;
            }
        }
    }

    private void CheckIdentifier()
    {
        byte[] head = new byte[Math.Min(Available, Recon.IdentifierLength)];
        Buffer.BlockCopy(_buf, _start, head, 0, head.Length);
        if (head.Length == Recon.IdentifierLength ? !ReconReader.Matches(head, Recon.WallIdentifier) : !IsPrefix(head))
        {
            throw new ReconFormatException("Not a wall file: it starts \"" + ReconReader.Shown(head) + "\", not \"" + Recon.WallIdentifier + "\" (CLARIFICATIONS.md 1.1)");
        }
    }

    private static bool IsPrefix(byte[] head)
    {
        for (int i = 0; i < head.Length; i++)
        {
            if (head[i] != Recon.WallIdentifier[i]) return false;
        }
        return true;
    }

    /// <summary>Ends the file: builds the reader from what was read.</summary>
    public WallReader Finish()
    {
        bool truncated;
        switch (_state)
        {
            case State.Lead:
                CheckIdentifier();
                throw new ReconTruncatedException("The file ends before its header (" + Available + " bytes)");
            case State.Header:
                throw new ReconTruncatedException("The file ends inside its header");
            case State.Length:
                truncated = Available > 0;
                break;
            default:
                truncated = true;
                break;
        }
        ReconMap header = _header!;
        return WallReader.Create(header, truncated, reader =>
        {
            var tables = new List<ReconTable>(_tableList.Count);
            foreach (TableDef t in _tableList) tables.Add(t.Build(reader));
            var objects = new List<ReconObject>(_objectList.Count);
            foreach (ObjectDef o in _objectList) objects.Add(new WallObject(reader, o.Name, o.Metadata, o.Fields));
            return (tables, objects);
        });
    }

    // ---- Header ----

    private void ReadHeader(int length)
    {
        object? value = MsgpackCodec.Decode(_buf, _start, length);
        if (!(value is ReconMap header)) throw new ReconFormatException("The header is " + Describe.TypeOf(value) + ", not a map");
        _header = header;
        Describe.Map(header.GetValueOrDefault("fmeta"), "The file metadata (fmeta)");
        foreach (var e in MeldReader.Entries(header.GetValueOrDefault("tabs"), "The tables (tabs)"))
        {
            var t = new TableDef(e.Key, e.Value);
            if (_tables.ContainsKey(t.Name)) continue;
            _tables.Add(t.Name, t);
            _tableList.Add(t);
        }
        ReconMap objs = Describe.Map(header.GetValueOrDefault("objs"), "The objects (objs)");
        foreach (var e in objs)
        {
            if (!(e.Key is string name)) throw new ReconFormatException("The objects (objs) have a name that is " + Describe.TypeOf(e.Key) + ", not a string");
            var o = new ObjectDef(name, Describe.Map(e.Value, "The metadata of object " + name));
            if (_objects.ContainsKey(name)) continue;
            _objects.Add(name, o);
            _objectList.Add(o);
        }
    }

    // ---- Entries ----

    /// <summary>Files one complete entry. Returns false if it is not one msgpack value.</summary>
    private bool Entry(int offset, int length)
    {
        var r = new MsgpackReader(_buf, offset, length);
        try
        {
            r.Skip();
            if (!r.IsAtEnd) return false;
        }
        catch (ReconFormatException)
        {
            return false;
        }
        r.Position = 0;
        if (!r.TryReadMapHeader(out int keys)) throw new ReconFormatException("A wall entry is " + Describe.TypeOf(r.Read()) + ", not a map (CLARIFICATIONS.md 5.1.1)");
        if (keys != 1) throw new ReconFormatException("A wall entry has " + keys + " keys, not one (CLARIFICATIONS.md 5.1.1)");
        object? key = r.Read();
        if (!(key is string name)) return true; // 5.1.4: not a declared name
        if (_tables.TryGetValue(name, out TableDef? table))
        {
            table.AddRow(r);
        }
        else if (_objects.TryGetValue(name, out ObjectDef? obj))
        {
            object? fields = r.Read();
            if (!(fields is ReconMap map)) throw new ReconFormatException("A field entry of object " + name + " is " + Describe.TypeOf(fields) + ", not a map (CLARIFICATIONS.md 5.1.3)");
            // 5.1.5: field by field, a later value replacing an earlier one
            foreach (var f in map) obj.Fields.Set(f.Key, f.Value);
        }
        return true;
    }

    private sealed class ObjectDef
    {
        public ObjectDef(string name, ReconMap metadata)
        {
            Name = name;
            Metadata = metadata;
        }

        public string Name { get; }

        public ReconMap Metadata { get; }

        public ReconMap Fields { get; } = new();
    }

    private sealed class TableDef
    {
        private readonly string[] _signals;
        private readonly Dictionary<string, int> _signalIndex = new(StringComparer.Ordinal);
        private readonly List<VariableInfo> _variables = new();
        private readonly List<string> _aliases = new();
        private readonly ColumnBuilder[] _columns;
        private readonly double[] _rowDoubles;
        private readonly byte[] _rowKinds;
        private readonly object?[] _rowValues;
        private int _rows;

        public TableDef(string name, ReconMap def)
        {
            Name = name;
            Metadata = Describe.Map(def.GetValueOrDefault("tmeta"), "The metadata of table " + name);
            if (!(def.GetValueOrDefault("sigs") is object?[] sigs)) throw new ReconFormatException("Table " + name + " has no list of signals (sigs)");
            ReconMap vmeta = Describe.Map(def.GetValueOrDefault("vmeta"), "The variable metadata (vmeta) of table " + name);
            _signals = new string[sigs.Length];
            for (int i = 0; i < sigs.Length; i++)
            {
                if (!(sigs[i] is string s)) throw new ReconFormatException("Table " + name + " has a signal name that is " + Describe.TypeOf(sigs[i]) + ", not a string");
                _signals[i] = s;
                if (!_signalIndex.ContainsKey(s)) _signalIndex.Add(s, i);
                _variables.Add(new WallTable.WallVariable(s, Describe.Map(vmeta.GetValueOrDefault(s), "The metadata of " + name + "." + s), null, false, i, null));
            }
            ReconMap als = Describe.Map(def.GetValueOrDefault("als"), "The aliases (als) of table " + name);
            foreach (var e in als)
            {
                if (!(e.Key is string alias)) throw new ReconFormatException("Table " + name + " has an alias name that is " + Describe.TypeOf(e.Key) + ", not a string");
                if (!(e.Value is ReconMap a)) throw new ReconFormatException("The alias " + name + "." + alias + " is " + Describe.TypeOf(e.Value) + ", not a map");
                _aliases.Add(alias);
                _variables.Add(new WallTable.WallVariable(alias, Describe.Map(vmeta.GetValueOrDefault(alias), "The metadata of " + name + "." + alias),
                    a.GetValueOrDefault("t"), true, -1, a.GetValueOrDefault("s") as string));
            }
            _columns = new ColumnBuilder[sigs.Length];
            for (int i = 0; i < _columns.Length; i++) _columns[i] = new ColumnBuilder();
            _rowDoubles = new double[sigs.Length];
            _rowKinds = new byte[sigs.Length];
            _rowValues = new object?[sigs.Length];
        }

        public string Name { get; }

        public ReconMap Metadata { get; }

        /// <summary>Decodes a row entry's array, then files it whole (9.3: never a partial row).</summary>
        public void AddRow(MsgpackReader r)
        {
            if (!r.TryReadArrayHeader(out int n)) throw new ReconFormatException("A row of table " + Name + " is " + Describe.TypeOf(r.Read()) + ", not an array (CLARIFICATIONS.md 5.1.2)");
            if (n != _signals.Length) throw new ReconFormatException("A row of table " + Name + " has " + n + " values, not one per signal (" + _signals.Length + ") (CLARIFICATIONS.md 5.1.2)");
            for (int i = 0; i < n; i++)
            {
                _rowValues[i] = null;
                if (r.TryReadFloat64(out double d))
                {
                    _rowKinds[i] = 0;
                    _rowDoubles[i] = d;
                }
                else if (r.TryReadFloat32(out float f))
                {
                    _rowKinds[i] = 1;
                    _rowDoubles[i] = f;
                }
                else
                {
                    _rowKinds[i] = 2;
                    _rowValues[i] = r.Read();
                }
            }
            for (int i = 0; i < n; i++)
            {
                if (_rowKinds[i] == 2) _columns[i].AddValue(_rowValues[i]);
                else _columns[i].AddDouble(_rowDoubles[i], _rowKinds[i] == 1);
                _rowValues[i] = null;
            }
            _rows++;
        }

        public WallTable Build(WallReader reader)
        {
            var columns = new Column[_columns.Length];
            for (int i = 0; i < columns.Length; i++) columns[i] = _columns[i].Build(_rows);
            return new WallTable(reader, Name, Metadata, _variables, _signals, _aliases.ToArray(), _signalIndex, columns, _rows);
        }
    }

    /// <summary>
    /// Collects one signal's values: as doubles while they are all floats of one
    /// width, as values from the first that is not.
    /// </summary>
    private sealed class ColumnBuilder
    {
        private ColumnKind? _kind;
        private double[] _doubles = Array.Empty<double>();
        private object?[]? _values;
        private int _count;

        public void AddDouble(double x, bool float32)
        {
            ColumnKind kind = float32 ? ColumnKind.Float32 : ColumnKind.Float64;
            _kind ??= kind;
            if (_kind == kind)
            {
                if (_count == _doubles.Length) Array.Resize(ref _doubles, Math.Max(16, 2 * _count));
                _doubles[_count++] = x;
                return;
            }
            AddValue(float32 ? (object)(float)x : x);
        }

        public void AddValue(object? value)
        {
            if (_kind != ColumnKind.Values)
            {
                var values = new object?[Math.Max(16, 2 * _count)];
                for (int i = 0; i < _count; i++) values[i] = _kind == ColumnKind.Float32 ? (object)(float)_doubles[i] : _doubles[i];
                _values = values;
                _doubles = Array.Empty<double>();
                _kind = ColumnKind.Values;
            }
            if (_count == _values!.Length) Array.Resize(ref _values, 2 * _count);
            _values[_count++] = value;
        }

        public Column Build(int rows)
        {
            if (_kind == ColumnKind.Values)
            {
                var values = _values!;
                if (values.Length != rows) Array.Resize(ref values, rows);
                return Column.FromValues(values);
            }
            var doubles = _doubles;
            if (doubles.Length != rows) Array.Resize(ref doubles, rows);
            return Column.FromDoubles(doubles, _kind == ColumnKind.Float32);
        }
    }
}

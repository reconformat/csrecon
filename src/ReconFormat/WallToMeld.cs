// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>
/// Converts a wall to a meld: the same tables, signals, aliases, objects and
/// metadata, with every value keeping its type.
/// </summary>
/// <remarks>
/// <para>Signals are stored as read, untransformed; each alias is stored once,
/// as its signal's block with its transform (CLARIFICATIONS.md 5.3.3), never as
/// a second, transformed copy. Columns of float 64 (or float 32) stay so, and
/// are shuffled when the options say so; other columns keep their msgpack types.
/// Objects hold their field entries applied in order (5.1.5).</para>
/// <para>An alias that cannot be stored as it is, because it names no signal of
/// the table (5.2.1) or its transform is not valid (8.3), is left out and
/// reported to the warning callback, as crecon and tsrecon do; the rest of the
/// file is converted. A truncated wall is converted up to its last complete
/// entry, with a warning.</para>
/// </remarks>
public static class WallToMeld
{
    /// <summary>Converts a wall to a meld file. The meld's metadata is the wall's (<see cref="MeldWriterOptions.Metadata"/> is ignored).</summary>
    /// <param name="wall">The wall, as read.</param>
    /// <param name="path">The meld file to create.</param>
    /// <param name="options">Codec, shuffle and float 32 storage; default gzip with shuffle.</param>
    /// <param name="warning">Told about aliases left out and truncation; null to ignore.</param>
    public static void Convert(WallReader wall, string path, MeldWriterOptions? options = null, Action<string>? warning = null)
    {
        if (wall is null) throw new ArgumentNullException(nameof(wall));
        using var meld = new MeldWriter(path, WithMetadata(options, wall.Metadata));
        Write(wall, meld, warning);
    }

    /// <summary>Converts a wall to a meld written to a seekable stream.</summary>
    public static void Convert(WallReader wall, Stream stream, MeldWriterOptions? options = null, Action<string>? warning = null)
    {
        if (wall is null) throw new ArgumentNullException(nameof(wall));
        using var meld = new MeldWriter(stream, WithMetadata(options, wall.Metadata));
        Write(wall, meld, warning);
    }

    private static MeldWriterOptions WithMetadata(MeldWriterOptions? options, ReconMap metadata) => new()
    {
        Metadata = metadata,
        Codec = options?.Codec ?? MeldCodec.Gzip,
        Shuffle = options?.Shuffle ?? true,
        Single = options?.Single ?? false,
        LeaveOpen = options?.LeaveOpen ?? false,
    };

    private static void Write(WallReader wall, MeldWriter meld, Action<string>? warning)
    {
        if (wall.IsTruncated) warning?.Invoke("The wall ends inside an entry: converted up to its last complete entry (CLARIFICATIONS.md 9)");
        var tables = new List<(WallTable Wall, MeldTableWriter Meld)>();
        foreach (ReconTable rt in wall.Tables)
        {
            var table = (WallTable)rt;
            MeldTableWriter t = meld.AddTable(table.Name, table.Metadata);
            foreach (string s in table.Signals) t.AddSignal(s, table.GetVariableMetadata(s));
            foreach (string a in table.Aliases)
            {
                table.TryGetAlias(a, out string? signal);
                if (!table.IsAvailable(a) || signal is null)
                {
                    warning?.Invoke(table.Name + "." + a + " is left out: it is not an alias of a signal of the table (CLARIFICATIONS.md 5.2.1)");
                    continue;
                }
                Transform? transform;
                try
                {
                    transform = table.ParsedTransform(a);
                }
                catch (InvalidTransformException e)
                {
                    warning?.Invoke(table.Name + "." + a + " is left out: " + e.Message);
                    continue;
                }
                // The text as stored, already checked against the grammar
                t.AddAlias(a, signal, transform is null ? null : table.GetTransform(a), table.GetVariableMetadata(a));
            }
            tables.Add((table, t));
        }
        var objects = new List<(ReconObject Wall, MeldObjectWriter Meld)>();
        foreach (ReconObject o in wall.Objects) objects.Add((o, meld.AddObject(o.Name, o.Metadata)));
        meld.WriteHeader();
        foreach (var (table, t) in tables)
        {
            foreach (string s in table.Signals)
            {
                Column c = table.RawColumn(s);
                switch (c.Kind)
                {
                    case ColumnKind.Float64:
                        t.Write(s, c.Doubles!);
                        break;
                    case ColumnKind.Float32:
                        {
                            double[] d = c.Doubles!;
                            var f = new float[d.Length];
                            for (int i = 0; i < f.Length; i++) f[i] = (float)d[i];
                            t.Write(s, f);
                            break;
                        }
                    default:
                        t.Write(s, c.Values!);
                        break;
                }
            }
        }
        foreach (var (o, m) in objects) m.Write(o.GetFields());
        meld.Close();
    }
}

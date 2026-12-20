// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using ReconFormat;
using ReconFormat.Msgpack;

namespace ReconFormat.Tools;

/// <summary>
/// <c>recon-write SCENARIO OUT</c>: writes a recon-spec read/write matrix
/// scenario (recon-spec matrix/README.md, given as msgpack) as a wall if OUT
/// ends in <c>.wll</c>, otherwise as a meld (gzip with shuffle). Exit 0
/// written, 3 for a scenario this writer cannot write, 1 on failure, 2 for bad usage.
/// </summary>
internal static class Program
{
    private const string Usage = "Usage: recon-write SCENARIO OUT\n\nWrites a recon-spec matrix scenario (msgpack) as a wall (OUT ending in .wll)\nor a meld. Exits 3 if the scenario is not supported.";

    private sealed class UnsupportedScenarioException : Exception
    {
        public UnsupportedScenarioException(string message) : base(message) { }
    }

    private static int Main(string[] args)
    {
        if (args.Length != 2)
        {
            bool help = args.Length == 1 && (args[0] == "-h" || args[0] == "--help");
            (help ? Console.Out : Console.Error).WriteLine(Usage);
            return help ? 0 : 2;
        }
        try
        {
            var scenario = Map(MsgpackCodec.Decode(File.ReadAllBytes(args[0])), "the scenario");
            string output = args[1];
            if (output.EndsWith(".wll", StringComparison.Ordinal)) WriteWall(scenario, output);
            else WriteMeld(scenario, output);
            return 0;
        }
        catch (UnsupportedScenarioException e)
        {
            Console.Error.WriteLine("recon-write: not supported: " + e.Message);
            return 3;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("recon-write: " + e.Message);
            return 1;
        }
    }

    // ---- The scenario ----

    private static ReconMap Map(object? value, string what) =>
        value as ReconMap ?? (value is null ? new ReconMap() : throw new InvalidDataException(what + " is not a map"));

    private static object?[] List(object? value) => value as object?[] ?? Array.Empty<object?>();

    private static string Str(ReconMap m, string key) =>
        m.GetValueOrDefault(key) as string ?? throw new InvalidDataException("missing \"" + key + "\"");

    /// <summary>Metadata, or null when there is none.</summary>
    private static ReconMap? Meta(ReconMap m)
    {
        var meta = m.GetValueOrDefault("metadata") as ReconMap;
        return meta is null || meta.Count == 0 ? null : meta;
    }

    /// <summary>A value as its signal's type says it is stored.</summary>
    private static object? Typed(object? value, string type) => type switch
    {
        "float64" => value switch
        {
            double d => d,
            float f => (double)f,
            long l => (double)l,
            ulong u => (double)u,
            _ => value,
        },
        "float32" => value switch
        {
            double d => (float)d,
            float f => f,
            long l => (float)l,
            ulong u => (float)u,
            _ => value,
        },
        "int" => value switch
        {
            double d when d == Math.Floor(d) && Math.Abs(d) < 9.2e18 => (long)d,
            _ => value,
        },
        "bool" or "string" => value,
        _ => throw new UnsupportedScenarioException("signal type " + type),
    };

    private sealed class Table
    {
        public Table(ReconMap t)
        {
            Name = Str(t, "name");
            Metadata = Meta(t);
            foreach (object? s in List(t.GetValueOrDefault("signals")))
            {
                var sm = Map(s, "a signal");
                Signals.Add((Str(sm, "name"), sm.GetValueOrDefault("type") as string ?? "float64", Meta(sm)));
            }
            foreach (object? a in List(t.GetValueOrDefault("aliases")))
            {
                var am = Map(a, "an alias");
                Aliases.Add((Str(am, "name"), Str(am, "of"), am.GetValueOrDefault("transform") as string, Meta(am)));
            }
            foreach (object? r in List(t.GetValueOrDefault("rows")))
            {
                object?[] row = List(r);
                if (row.Length != Signals.Count) throw new InvalidDataException("a row of " + Name + " has " + row.Length + " values for " + Signals.Count + " signals");
                var typed = new object?[row.Length];
                for (int i = 0; i < row.Length; i++) typed[i] = Typed(row[i], Signals[i].Type);
                Rows.Add(typed);
            }
        }

        public string Name { get; }

        public ReconMap? Metadata { get; }

        public List<(string Name, string Type, ReconMap? Metadata)> Signals { get; } = new();

        public List<(string Name, string Of, string? Transform, ReconMap? Metadata)> Aliases { get; } = new();

        public List<object?[]> Rows { get; } = new();
    }

    private static (List<Table> Tables, List<(string Name, ReconMap? Metadata, List<ReconMap> Fields)> Objects) Parse(ReconMap s)
    {
        var tables = new List<Table>();
        foreach (object? t in List(s.GetValueOrDefault("tables"))) tables.Add(new Table(Map(t, "a table")));
        var objects = new List<(string, ReconMap?, List<ReconMap>)>();
        foreach (object? o in List(s.GetValueOrDefault("objects")))
        {
            var om = Map(o, "an object");
            var fields = new List<ReconMap>();
            foreach (object? f in List(om.GetValueOrDefault("fields"))) fields.Add(Map(f, "a field entry"));
            objects.Add((Str(om, "name"), Meta(om), fields));
        }
        return (tables, objects);
    }

    // ---- Writing ----

    private static void WriteWall(ReconMap scenario, string path)
    {
        var (tables, objects) = Parse(scenario);
        using var w = new WallWriter(path, new WallWriterOptions { Metadata = Meta(scenario) });
        var tws = new List<WallTableWriter>();
        foreach (Table t in tables)
        {
            WallTableWriter tw = w.AddTable(t.Name, t.Metadata);
            foreach (var s in t.Signals) tw.AddSignal(s.Name, s.Metadata);
            foreach (var a in t.Aliases) tw.AddAlias(a.Name, a.Of, a.Transform, a.Metadata);
            tws.Add(tw);
        }
        var ows = new List<WallObjectWriter>();
        foreach (var o in objects) ows.Add(w.AddObject(o.Name, o.Metadata));
        w.WriteHeader();
        for (int k = 0; k < tables.Count; k++)
        {
            foreach (object?[] row in tables[k].Rows) tws[k].AddRow(row);
        }
        for (int k = 0; k < objects.Count; k++)
        {
            foreach (ReconMap f in objects[k].Fields) ows[k].AddFields(f);
        }
        w.Close();
    }

    private static void WriteMeld(ReconMap scenario, string path)
    {
        var (tables, objects) = Parse(scenario);
        using var m = new MeldWriter(path, new MeldWriterOptions { Metadata = Meta(scenario) });
        var tws = new List<MeldTableWriter>();
        foreach (Table t in tables)
        {
            MeldTableWriter tw = m.AddTable(t.Name, t.Metadata);
            foreach (var s in t.Signals) tw.AddSignal(s.Name, s.Metadata);
            foreach (var a in t.Aliases) tw.AddAlias(a.Name, a.Of, a.Transform, a.Metadata);
            tws.Add(tw);
        }
        var ows = new List<MeldObjectWriter>();
        foreach (var o in objects) ows.Add(m.AddObject(o.Name, o.Metadata));
        m.WriteHeader();
        for (int k = 0; k < tables.Count; k++)
        {
            Table t = tables[k];
            for (int j = 0; j < t.Signals.Count; j++)
            {
                var column = new object?[t.Rows.Count];
                for (int r = 0; r < column.Length; r++) column[r] = t.Rows[r][j];
                switch (t.Signals[j].Type)
                {
                    case "float64" when Array.TrueForAll(column, x => x is double):
                        tws[k].Write(t.Signals[j].Name, Array.ConvertAll(column, x => (double)x!));
                        break;
                    case "float32" when Array.TrueForAll(column, x => x is float):
                        tws[k].Write(t.Signals[j].Name, Array.ConvertAll(column, x => (float)x!));
                        break;
                    default:
                        tws[k].Write(t.Signals[j].Name, column);
                        break;
                }
            }
        }
        for (int k = 0; k < objects.Count; k++)
        {
            // A meld object holds its field entries merged (5.1.5)
            var merged = new ReconMap();
            foreach (ReconMap f in objects[k].Fields)
            {
                foreach (var kv in f) merged.Set(kv.Key, kv.Value);
            }
            ows[k].Write(merged);
        }
        m.Close();
    }
}

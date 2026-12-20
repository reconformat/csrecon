// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Globalization;
using System.IO;
using System.Text;
using ReconFormat;
using ReconFormat.Msgpack;

namespace ReconFormat.Tools;

/// <summary>
/// <c>recon-dump FILE</c>: prints a wall or meld as the canonical JSON of
/// recon-spec's fixtures/README.md, the form recon-spec's tools/check.py and
/// matrix.py compare. Exit 0 printed (a truncated wall too, with a warning on
/// stderr), 1 if the file cannot be read, 2 for bad usage.
/// </summary>
internal static class Program
{
    private const string Usage = "Usage: recon-dump FILE\n\nPrints a recon wall or meld as recon-spec's canonical JSON.";

    private static int Main(string[] args)
    {
        if (args.Length != 1 || args[0] == "-h" || args[0] == "--help")
        {
            bool help = args.Length == 1;
            (help ? Console.Out : Console.Error).WriteLine(Usage);
            return help ? 0 : 2;
        }
        var json = new StringBuilder(1 << 16);
        try
        {
            using ReconReader reader = ReconReader.Open(args[0]);
            if (reader is WallReader { IsTruncated: true })
            {
                Console.Error.WriteLine("recon-dump: warning: the file ends inside an entry; read up to its last complete entry");
            }
            CanonicalJson.Write(reader, json);
        }
        catch (Exception e) when (e is ReconException || e is IOException || e is UnauthorizedAccessException || e is NotSupportedException)
        {
            Console.Error.WriteLine("recon-dump: " + e.Message);
            return 1;
        }
        // UTF-8 whatever the console's code page (the text is ASCII anyway: everything else is escaped)
        using Stream stdout = Console.OpenStandardOutput();
        byte[] bytes = new UTF8Encoding(false).GetBytes(json.ToString());
        stdout.Write(bytes, 0, bytes.Length);
        return 0;
    }
}

/// <summary>
/// The canonical JSON form (recon-spec fixtures/README.md), written as text
/// that Python's json and every sibling read back exactly.
/// </summary>
internal static class CanonicalJson
{
    public static void Write(ReconReader reader, StringBuilder o)
    {
        o.Append("{\n \"format\": ").Append(reader.Format == ReconFileFormat.Wall ? "\"wall\"" : "\"meld\"");
        o.Append(",\n \"metadata\": ");
        Value(reader.Metadata, o, 1);
        o.Append(",\n \"tables\": {");
        bool first = true;
        foreach (ReconTable t in reader.Tables)
        {
            o.Append(first ? "\n  " : ",\n  ");
            first = false;
            String(t.Name, o);
            o.Append(": {\n   \"metadata\": ");
            Value(t.Metadata, o, 3);
            o.Append(",\n   \"variables\": {");
            bool firstVar = true;
            foreach (string v in t.Variables)
            {
                o.Append(firstVar ? "\n    " : ",\n    ");
                firstVar = false;
                String(v, o);
                o.Append(": {\"metadata\": ");
                Value(t.GetVariableMetadata(v), o, 5);
                o.Append(", \"values\": ");
                Values(t.GetValues(v), o);
                o.Append('}');
            }
            o.Append(firstVar ? "}" : "\n   }").Append("\n  }");
        }
        o.Append(first ? "}" : "\n }");
        o.Append(",\n \"objects\": {");
        first = true;
        foreach (ReconObject obj in reader.Objects)
        {
            o.Append(first ? "\n  " : ",\n  ");
            first = false;
            String(obj.Name, o);
            o.Append(": {\"metadata\": ");
            Value(obj.Metadata, o, 3);
            o.Append(", \"fields\": ");
            Value(obj.GetFields(), o, 3);
            o.Append('}');
        }
        o.Append(first ? "}" : "\n }");
        o.Append("\n}\n");
    }

    /// <summary>A column, one value per line.</summary>
    private static void Values(object?[] values, StringBuilder o)
    {
        o.Append('[');
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0) o.Append(", ");
            Value(values[i], o, 0);
        }
        o.Append(']');
    }

    private static void Value(object? v, StringBuilder o, int depth)
    {
        switch (v)
        {
            case null: o.Append("null"); return;
            case bool b: o.Append(b ? "true" : "false"); return;
            case long l: o.Append(l.ToString(CultureInfo.InvariantCulture)); return;
            case ulong u: o.Append(u.ToString(CultureInfo.InvariantCulture)); return;
            case float f: o.Append(Number(f)); return;   // the double it widens to
            case double d: o.Append(Number(d)); return;
            case string s: String(s, o); return;
            case byte[] bin:
                // Python's json has no form for bytes; written as a list of byte values, as tsrecon does
                o.Append('[');
                for (int i = 0; i < bin.Length; i++) o.Append(i > 0 ? ", " : "").Append(bin[i].ToString(CultureInfo.InvariantCulture));
                o.Append(']');
                return;
            case object?[] a:
                o.Append('[');
                for (int i = 0; i < a.Length; i++)
                {
                    if (i > 0) o.Append(", ");
                    Value(a[i], o, depth + 1);
                }
                o.Append(']');
                return;
            case ReconMap m:
                o.Append('{');
                for (int i = 0; i < m.Count; i++)
                {
                    var kv = m.EntryAt(i);
                    if (i > 0) o.Append(", ");
                    String(Key(kv.Key), o);
                    o.Append(": ");
                    Value(kv.Value, o, depth + 1);
                }
                o.Append('}');
                return;
            default:
                throw new ReconFormatException("A value of type " + v.GetType().Name + " (msgpack ext) has no JSON form");
        }
    }

    /// <summary>A map key as Python's json writes it: str as is, None/True/False/ints/floats as text; others refused, as Python refuses them.</summary>
    private static string Key(object? key) => key switch
    {
        string s => s,
        null => "null",
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        ulong u => u.ToString(CultureInfo.InvariantCulture),
        float f => Number(f),
        double d => Number(d),
        _ => throw new ReconFormatException("A map key of type " + key.GetType().Name + " has no JSON form (Python's json refuses it too)"),
    };

    /// <summary>
    /// A double as Python writes it: the shortest form that reads back as the
    /// same double, with <c>.0</c> added to whole numbers; whole numbers of
    /// 2^53 and more in exponent form (so no parser takes them for exact
    /// integers); <c>NaN</c>, <c>Infinity</c>, <c>-Infinity</c>, <c>-0.0</c>.
    /// </summary>
    internal static string Number(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        // .NET Core 3.0 and later: "R" is the shortest round-trip form; it uses an
        // exponent only from 1E+16 or so, which leaves 2^53 itself as digits
        string s = d.ToString("R", CultureInfo.InvariantCulture);
        if (s.IndexOf('E') >= 0) return s.Replace("E", "e");
        if (s.IndexOf('.') >= 0) return s;
        if (Math.Abs(d) < 9007199254740992.0) return s + ".0";
        // A whole number of 2^53 or more: d.ddde+N from the shortest digits
        string sign = s[0] == '-' ? "-" : "";
        string digits = s.TrimStart('-');
        int exponent = digits.Length - 1;
        string mantissa = digits.TrimEnd('0');
        return sign + mantissa.Substring(0, 1) + (mantissa.Length > 1 ? "." + mantissa.Substring(1) : "") + "e+" + exponent.ToString(CultureInfo.InvariantCulture);
    }

    private static void String(string s, StringBuilder o)
    {
        o.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': o.Append("\\\""); break;
                case '\\': o.Append("\\\\"); break;
                case '\n': o.Append("\\n"); break;
                case '\r': o.Append("\\r"); break;
                case '\t': o.Append("\\t"); break;
                default:
                    if (c < 0x20 || c > 0x7e) o.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else o.Append(c);
                    break;
            }
        }
        o.Append('"');
    }
}

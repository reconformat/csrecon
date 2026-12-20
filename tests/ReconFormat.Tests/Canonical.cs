// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using ReconFormat.Msgpack;

namespace ReconFormat.Tests;

/// <summary>Where the test data is: found by walking up from the test assembly.</summary>
internal static class TestData
{
    private static readonly Lazy<string> Root = new(() =>
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir, "tests", "fixtures", "index.json"))) return Path.Combine(dir, "tests");
            dir = Path.GetDirectoryName(dir);
        }
        throw new InvalidOperationException("tests/fixtures not found above " + AppContext.BaseDirectory);
    });

    public static string Fixtures => Path.Combine(Root.Value, "fixtures");

    public static string Fixture(string relative) => Path.Combine(Fixtures, relative.Replace('/', Path.DirectorySeparatorChar));

    public static string Bzip2(string name) => Path.Combine(Root.Value, "ReconFormat.Tests", "data", "bzip2", name);
}

/// <summary>
/// The canonical form of recon-spec's fixtures/README.md, as plain objects
/// (Dictionary, List, long/ulong, double, string, bool, null), and the
/// comparison of tools/compare.py.
/// </summary>
internal static class Canonical
{
    /// <summary>Reads a whole file into the canonical form.</summary>
    public static Dictionary<string, object?> Of(ReconReader reader)
    {
        var tables = new Dictionary<string, object?>();
        foreach (ReconTable t in reader.Tables)
        {
            var variables = new Dictionary<string, object?>();
            foreach (string v in t.Variables)
            {
                variables[v] = new Dictionary<string, object?>
                {
                    ["metadata"] = Value(t.GetVariableMetadata(v)),
                    ["values"] = Value(t.GetValues(v)),
                };
            }
            tables[t.Name] = new Dictionary<string, object?> { ["metadata"] = Value(t.Metadata), ["variables"] = variables };
        }
        var objects = new Dictionary<string, object?>();
        foreach (ReconObject o in reader.Objects)
        {
            objects[o.Name] = new Dictionary<string, object?> { ["metadata"] = Value(o.Metadata), ["fields"] = Value(o.GetFields()) };
        }
        return new Dictionary<string, object?>
        {
            ["format"] = reader.Format == ReconFileFormat.Wall ? "wall" : "meld",
            ["metadata"] = Value(reader.Metadata),
            ["tables"] = tables,
            ["objects"] = objects,
        };
    }

    /// <summary>A decoded msgpack value as JSON would hold it.</summary>
    public static object? Value(object? v) => v switch
    {
        null => null,
        bool b => b,
        long l => l,
        ulong u => u,
        float f => (double)f,
        double d => d,
        string s => s,
        object?[] a => ToList(a),
        byte[] b => ToList(Array.ConvertAll(b, x => (object?)(long)x)),
        ReconMap m => ToDictionary(m),
        _ => throw new InvalidOperationException("no JSON form for " + v.GetType()),
    };

    private static List<object?> ToList(object?[] a)
    {
        var list = new List<object?>(a.Length);
        foreach (object? x in a) list.Add(Value(x));
        return list;
    }

    private static Dictionary<string, object?> ToDictionary(ReconMap m)
    {
        var d = new Dictionary<string, object?>();
        foreach (var e in m) d[KeyText(e.Key)] = Value(e.Value);
        return d;
    }

    /// <summary>A map key as Python's json writes it.</summary>
    private static string KeyText(object? key) => key switch
    {
        string s => s,
        null => "null",
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        ulong u => u.ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToString(key, CultureInfo.InvariantCulture) ?? "",
    };

    /// <summary>The differences between an expected and an actual canonical value (empty if they match).</summary>
    public static List<string> Compare(object? expected, object? actual, string path = "$")
    {
        var out_ = new List<string>();
        CompareInto(expected, actual, path, out_);
        return out_;
    }

    private static bool IsNumber(object? x) => x is long || x is ulong || x is double;

    private static void CompareInto(object? e, object? a, string path, List<string> diffs)
    {
        if (diffs.Count > 20) return;
        if (IsNumber(e) && IsNumber(a))
        {
            if (!NumbersEqual(e!, a!)) diffs.Add(path + ": expected " + Show(e) + ", got " + Show(a));
            return;
        }
        if (e is Dictionary<string, object?> de && a is Dictionary<string, object?> da)
        {
            foreach (string k in de.Keys) if (!da.ContainsKey(k)) diffs.Add(path + ": missing key " + k);
            foreach (string k in da.Keys) if (!de.ContainsKey(k)) diffs.Add(path + ": unexpected key " + k);
            foreach (var kv in de) if (da.TryGetValue(kv.Key, out object? av)) CompareInto(kv.Value, av, path + "." + kv.Key, diffs);
            return;
        }
        if (e is List<object?> le && a is List<object?> la)
        {
            if (le.Count != la.Count)
            {
                diffs.Add(path + ": expected " + le.Count + " items, got " + la.Count);
                return;
            }
            for (int i = 0; i < le.Count; i++) CompareInto(le[i], la[i], path + "[" + i + "]", diffs);
            return;
        }
        if (e is null && a is null) return;
        if (e is null || a is null || e.GetType() != a.GetType() || !e.Equals(a))
        {
            diffs.Add(path + ": expected " + Show(e) + ", got " + Show(a));
        }
    }

    private static string Show(object? x) => x switch
    {
        null => "null",
        double d => d.ToString("G17", CultureInfo.InvariantCulture),
        _ => x.ToString() + " (" + x.GetType().Name + ")",
    };

    /// <summary>Numbers compare by value, exactly (as Python compares int and float).</summary>
    private static bool NumbersEqual(object e, object a)
    {
        if (e is double de && a is double da) return de.Equals(da) || de == da;
        if (e is double d1) return IntegerEqualsDouble(a, d1);
        if (a is double d2) return IntegerEqualsDouble(e, d2);
        return ToBig(e) == ToBig(a);
    }

    private static BigInteger ToBig(object x) => x is ulong u ? new BigInteger(u) : new BigInteger((long)x);

    private static bool IntegerEqualsDouble(object i, double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d) || Math.Floor(d) != d) return false;
        return ToBig(i) == new BigInteger(d);
    }

    // ---- JSON ----

    /// <summary>
    /// Parses JSON: objects to Dictionary, arrays to List, integers to long (or
    /// ulong), other numbers to correctly rounded doubles (also on .NET Framework,
    /// whose double.Parse is not always), and Python's NaN/Infinity.
    /// </summary>
    public static object? ParseJson(string text)
    {
        int pos = 0;
        object? v = ParseValue(text, ref pos);
        SkipSpace(text, ref pos);
        if (pos != text.Length) throw new FormatException("text after JSON at " + pos);
        return v;
    }

    private static void SkipSpace(string s, ref int p)
    {
        while (p < s.Length && (s[p] == ' ' || s[p] == '\n' || s[p] == '\r' || s[p] == '\t')) p++;
    }

    private static object? ParseValue(string s, ref int p)
    {
        SkipSpace(s, ref p);
        char c = s[p];
        if (c == '{')
        {
            p++;
            var d = new Dictionary<string, object?>();
            SkipSpace(s, ref p);
            if (s[p] == '}') { p++; return d; }
            while (true)
            {
                SkipSpace(s, ref p);
                string key = ParseString(s, ref p);
                SkipSpace(s, ref p);
                Expect(s, ref p, ':');
                d[key] = ParseValue(s, ref p);
                SkipSpace(s, ref p);
                if (s[p] == ',') { p++; continue; }
                Expect(s, ref p, '}');
                return d;
            }
        }
        if (c == '[')
        {
            p++;
            var l = new List<object?>();
            SkipSpace(s, ref p);
            if (s[p] == ']') { p++; return l; }
            while (true)
            {
                l.Add(ParseValue(s, ref p));
                SkipSpace(s, ref p);
                if (s[p] == ',') { p++; continue; }
                Expect(s, ref p, ']');
                return l;
            }
        }
        if (c == '"') return ParseString(s, ref p);
        if (Word(s, ref p, "true")) return true;
        if (Word(s, ref p, "false")) return false;
        if (Word(s, ref p, "null")) return null;
        if (Word(s, ref p, "NaN")) return double.NaN;
        if (Word(s, ref p, "Infinity")) return double.PositiveInfinity;
        if (Word(s, ref p, "-Infinity")) return double.NegativeInfinity;
        int start = p;
        while (p < s.Length && "+-0123456789.eE".IndexOf(s[p]) >= 0) p++;
        return Number(s.Substring(start, p - start));
    }

    private static bool Word(string s, ref int p, string w)
    {
        if (string.CompareOrdinal(s, p, w, 0, w.Length) != 0) return false;
        p += w.Length;
        return true;
    }

    private static void Expect(string s, ref int p, char c)
    {
        if (s[p] != c) throw new FormatException("expected " + c + " at " + p);
        p++;
    }

    private static string ParseString(string s, ref int p)
    {
        Expect(s, ref p, '"');
        var sb = new StringBuilder();
        while (s[p] != '"')
        {
            char c = s[p++];
            if (c != '\\') { sb.Append(c); continue; }
            char e = s[p++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u': sb.Append((char)int.Parse(s.Substring(p, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); p += 4; break;
                default: sb.Append(e); break;
            }
        }
        p++;
        return sb.ToString();
    }

    private static object Number(string t)
    {
        if (t.IndexOfAny(new[] { '.', 'e', 'E' }) < 0)
        {
            if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return l;
            return ulong.Parse(t, CultureInfo.InvariantCulture);
        }
        return ExactDouble(t);
    }

    /// <summary>The double nearest to a decimal string, ties to even, checked exactly with big integers.</summary>
    public static double ExactDouble(string t)
    {
        double d = double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (d == 0 || double.IsInfinity(d)) return d;
        // The exact value: mantissa * 10^exp
        bool negative = t[0] == '-';
        string body = t.TrimStart('+', '-');
        int e = body.IndexOfAny(new[] { 'e', 'E' });
        int exp = e >= 0 ? int.Parse(body.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
        string digits = e >= 0 ? body.Substring(0, e) : body;
        int dot = digits.IndexOf('.');
        if (dot >= 0)
        {
            exp -= digits.Length - dot - 1;
            digits = digits.Remove(dot, 1);
        }
        BigInteger mantissa = BigInteger.Parse(digits, CultureInfo.InvariantCulture);
        double best = Math.Abs(d);
        for (int step = 0; step < 4; step++)
        {
            double lower = Next(best, -1), upper = Next(best, 1);
            int below = CompareToMidpoint(mantissa, exp, lower, best);
            int above = CompareToMidpoint(mantissa, exp, best, upper);
            if (below < 0 || (below == 0 && !IsEven(best))) best = lower;
            else if (above > 0 || (above == 0 && !IsEven(best))) best = upper;
            else break;
        }
        return negative ? -best : best;
    }

    private static bool IsEven(double d) => (BitConverter.DoubleToInt64Bits(d) & 1) == 0;

    private static double Next(double d, int direction) =>
        BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(d) + direction);

    /// <summary>Compares mantissa*10^exp with the midpoint of two adjacent positive doubles.</summary>
    private static int CompareToMidpoint(BigInteger mantissa, int exp, double a, double b)
    {
        // midpoint = (a + b) / 2, each a double = m * 2^e
        Split(a, out BigInteger ma, out int ea);
        Split(b, out BigInteger mb, out int eb);
        int e = Math.Min(ea, eb) - 1;
        BigInteger mid = (ma << (ea - e - 1)) + (mb << (eb - e - 1)); // (a+b)/2 = mid * 2^e
        BigInteger left = mantissa, right = mid;
        if (exp >= 0) left *= BigInteger.Pow(10, exp); else right *= BigInteger.Pow(10, -exp);
        if (e >= 0) right <<= e; else left <<= -e;
        return left.CompareTo(right);
    }

    private static void Split(double d, out BigInteger m, out int e)
    {
        long bits = BitConverter.DoubleToInt64Bits(d);
        int be = (int)((bits >> 52) & 0x7FF);
        long frac = bits & 0xFFFFFFFFFFFFFL;
        if (be == 0) { m = frac; e = -1074; }
        else { m = frac | (1L << 52); e = be - 1075; }
    }
}

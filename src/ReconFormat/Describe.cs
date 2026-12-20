// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System.Globalization;
using ReconFormat.Msgpack;

namespace ReconFormat;

/// <summary>Helpers for header values: messages, copies and the optional-map rule.</summary>
internal static class Describe
{
    /// <summary>A msgpack type's name, for messages.</summary>
    public static string TypeOf(object? value) => value switch
    {
        null => "nil",
        bool => "boolean",
        long or ulong => "integer",
        float or double => "float",
        string => "string",
        byte[] => "binary",
        object?[] => "array",
        ReconMap => "map",
        _ => "extension",
    };

    /// <summary>A header value as text: a string as it is, a scalar as written, anything else by its type.</summary>
    public static string Value(object? value) => value switch
    {
        string s => s,
        null => "nil",
        bool b => b ? "true" : "false",
        long l => l.ToString(CultureInfo.InvariantCulture),
        ulong u => u.ToString(CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        _ => "(" + TypeOf(value) + ")",
    };

    /// <summary>
    /// A metadata map (CLARIFICATIONS.md 3.3): absent and nil are an empty map.
    /// </summary>
    /// <exception cref="ReconFormatException">The value is present but not a map.</exception>
    public static ReconMap Map(object? value, string what)
    {
        if (value is null) return new ReconMap();
        if (value is ReconMap m) return m;
        throw new ReconFormatException(what + " is " + TypeOf(value) + ", not a map");
    }

    /// <summary>A deep copy of arrays, maps and binary values; anything else is immutable and returned as is.</summary>
    public static object? Copy(object? value)
    {
        switch (value)
        {
            case object?[] a:
                {
                    var c = new object?[a.Length];
                    for (int i = 0; i < a.Length; i++) c[i] = Copy(a[i]);
                    return c;
                }
            case ReconMap m:
                return CopyMap(m);
            case byte[] b:
                return b.Clone();
            default:
                return value;
        }
    }

    /// <summary>A deep copy of a map.</summary>
    public static ReconMap CopyMap(ReconMap map)
    {
        var c = new ReconMap(map.Count);
        for (int i = 0; i < map.Count; i++)
        {
            var e = map.EntryAt(i);
            c.Set(Copy(e.Key), Copy(e.Value));
        }
        return c;
    }
}

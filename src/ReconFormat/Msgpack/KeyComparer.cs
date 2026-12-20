// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;

namespace ReconFormat.Msgpack;

/// <summary>
/// Equality of map keys as Python, the reference implementation, sees it:
/// numbers are equal when their values are (so <c>1</c>, <c>1.0</c> and
/// <c>true</c> are one key), strings and binary by content, arrays element by
/// element. Recon names and metadata keys are strings (CLARIFICATIONS.md
/// 2.1.1, 2.3.3); this matters only for maps inside values.
/// </summary>
internal sealed class KeyComparer : IEqualityComparer<object>
{
    public static readonly KeyComparer Instance = new();

    private const double TwoTo63 = 9223372036854775808.0;
    private const double TwoTo64 = 18446744073709551616.0;

    public new bool Equals(object? x, object? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null) return false;
        if (x is string sx) return y is string sy && string.Equals(sx, sy, StringComparison.Ordinal);
        if (IsNumber(x)) return IsNumber(y) && NumbersEqual(x, y);
        if (x is byte[] bx) return y is byte[] by && BytesEqual(bx, by);
        if (x is object?[] ax)
        {
            if (y is not object?[] ay || ax.Length != ay.Length) return false;
            for (int i = 0; i < ax.Length; i++)
            {
                if (!Equals(ax[i], ay[i])) return false;
            }
            return true;
        }
        if (x is ReconMap mx) return y is ReconMap my && MapsEqual(mx, my);
        return x.Equals(y);
    }

    public int GetHashCode(object? obj)
    {
        switch (obj)
        {
            case null:
                return 0;
            case string s:
                return StringComparer.Ordinal.GetHashCode(s);
            case byte[] b:
                {
                    int h = 17;
                    foreach (byte x in b) h = (h * 31) + x;
                    return h;
                }
            case object?[] a:
                {
                    int h = 19;
                    foreach (object? x in a) h = (h * 31) + GetHashCode(x);
                    return h;
                }
            case ReconMap m:
                return m.Count;
            default:
                if (IsNumber(obj)) return NumberHash(obj);
                return obj.GetHashCode();
        }
    }

    internal static bool IsNumber(object o) =>
        o is bool || o is long || o is ulong || o is double || o is float || o is int || o is uint
        || o is short || o is ushort || o is sbyte || o is byte;

    private static bool BytesEqual(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i]) return false;
        }
        return true;
    }

    private static bool MapsEqual(ReconMap a, ReconMap b)
    {
        if (a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out object? v) || !Instance.Equals(kv.Value, v)) return false;
        }
        return true;
    }

    /// <summary>
    /// A number as an exact integer (long, or ulong above long.MaxValue) when
    /// it is one, else as a double. Returns 0 (long), 1 (ulong) or 2 (double).
    /// </summary>
    private static int Normalise(object o, out long l, out ulong u, out double d)
    {
        l = 0;
        u = 0;
        d = 0;
        switch (o)
        {
            case bool b: l = b ? 1 : 0; return 0;
            case long x: l = x; return 0;
            case int x: l = x; return 0;
            case short x: l = x; return 0;
            case sbyte x: l = x; return 0;
            case byte x: l = x; return 0;
            case ushort x: l = x; return 0;
            case uint x: l = x; return 0;
            case ulong x:
                if (x <= long.MaxValue) { l = (long)x; return 0; }
                u = x;
                return 1;
            case float f: d = f; break;
            case double x: d = x; break;
        }
        if (Math.Floor(d) == d && !double.IsInfinity(d))
        {
            if (d >= -TwoTo63 && d < TwoTo63) { l = (long)d; return 0; }
            if (d >= TwoTo63 && d < TwoTo64) { u = (ulong)d; return 1; }
        }
        return 2;
    }

    private static bool NumbersEqual(object x, object y)
    {
        int kx = Normalise(x, out long lx, out ulong ux, out double dx);
        int ky = Normalise(y, out long ly, out ulong uy, out double dy);
        if (kx != ky) return false;
        return kx switch
        {
            0 => lx == ly,
            1 => ux == uy,
            _ => dx.Equals(dy), // NaN equals NaN here, so a map cannot hold two NaN keys
        };
    }

    private static int NumberHash(object o)
    {
        return Normalise(o, out long l, out ulong u, out double d) switch
        {
            0 => l.GetHashCode(),
            1 => u.GetHashCode(),
            _ => d.GetHashCode(),
        };
    }
}

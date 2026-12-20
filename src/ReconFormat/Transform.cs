// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Globalization;

namespace ReconFormat;

/// <summary>The two kinds of transform (CLARIFICATIONS.md section 8).</summary>
public enum TransformKind
{
    /// <summary><c>inv</c>: negation (logical not for booleans).</summary>
    Inverse,

    /// <summary><c>aff(s,o)</c>: <c>x*s + o</c>.</summary>
    Affine,
}

/// <summary>
/// A transform that an alias applies to its base signal's values
/// (CLARIFICATIONS.md section 8): <c>inv</c>, or <c>aff(scale,offset)</c>
/// meaning <c>x*scale + offset</c>.
/// </summary>
public sealed class Transform : IEquatable<Transform>
{
    /// <summary>The <c>inv</c> transform.</summary>
    public static readonly Transform Inverse = new(TransformKind.Inverse, -1, 0);

    private Transform(TransformKind kind, double scale, double offset)
    {
        Kind = kind;
        Scale = scale;
        Offset = offset;
    }

    /// <summary>An <c>aff(scale,offset)</c> transform.</summary>
    public static Transform Affine(double scale, double offset) => new(TransformKind.Affine, scale, offset);

    /// <summary>Which transform this is.</summary>
    public TransformKind Kind { get; }

    /// <summary>The scale of an affine transform (-1 for <c>inv</c>).</summary>
    public double Scale { get; }

    /// <summary>The offset of an affine transform (0 for <c>inv</c>).</summary>
    public double Offset { get; }

    /// <summary>
    /// Parses a transform string. Returns null for no transform: a null or
    /// empty string, or one of spaces only (8.1.1, 8.1.4).
    /// </summary>
    /// <remarks>
    /// Space characters (U+0020, and no other whitespace) are ignored anywhere;
    /// the rest must match the grammar of 8.1 exactly. Numbers are parsed in the
    /// invariant culture, never the current one (8.1.2); one too large for a
    /// double becomes an infinity, as in Python.
    /// </remarks>
    /// <exception cref="InvalidTransformException">The string is outside the grammar.</exception>
    public static Transform? Parse(string? text)
    {
        if (text is null) return null;
        string t = text.IndexOf(' ') < 0 ? text : text.Replace(" ", string.Empty);
        if (t.Length == 0) return null;
        if (t == "inv") return Inverse;
        if (t.Length > 6 && t.StartsWith("aff(", StringComparison.Ordinal) && t[t.Length - 1] == ')')
        {
            string args = t.Substring(4, t.Length - 5);
            int comma = args.IndexOf(',');
            if (comma >= 0 && args.IndexOf(',', comma + 1) < 0)
            {
                string s = args.Substring(0, comma);
                string o = args.Substring(comma + 1);
                if (IsNumber(s) && IsNumber(o)) return Affine(ParseNumber(s), ParseNumber(o));
            }
        }
        throw new InvalidTransformException(text);
    }

    /// <summary>
    /// Parses a transform string without throwing. Returns false if it is
    /// outside the grammar; true otherwise, with null for no transform.
    /// </summary>
    public static bool TryParse(string? text, out Transform? transform)
    {
        try
        {
            transform = Parse(text);
            return true;
        }
        catch (InvalidTransformException)
        {
            transform = null;
            return false;
        }
    }

    /// <summary>
    /// The transform as a string in the grammar of 8.1, for writers: <c>inv</c>
    /// or <c>aff(s,o)</c> with each number in its shortest round-trip form.
    /// </summary>
    /// <exception cref="InvalidOperationException">The scale or offset is not finite (8.1.3).</exception>
    public string Format()
    {
        if (Kind == TransformKind.Inverse) return "inv";
        if (!IsFinite(Scale) || !IsFinite(Offset))
        {
            throw new InvalidOperationException("A transform's scale and offset must be finite (CLARIFICATIONS.md 8.1.3)");
        }
        return "aff(" + FormatNumber(Scale) + "," + FormatNumber(Offset) + ")";
    }

    /// <inheritdoc/>
    public override string ToString() =>
        Kind == TransformKind.Inverse ? "inv" :
        "aff(" + Scale.ToString("R", CultureInfo.InvariantCulture) + "," + Offset.ToString("R", CultureInfo.InvariantCulture) + ")";

    /// <summary>
    /// Applies the transform to one value (8.2). Booleans: <c>inv</c> is a
    /// logical not, <c>aff</c> leaves them unchanged. Integers: <c>inv</c>
    /// negates exactly (a <see cref="long"/>, or <see cref="ulong"/> for
    /// 2^63; a <see cref="double"/> only when no 64-bit integer holds the result),
    /// <c>aff</c> gives the <see cref="double"/> <c>x*s + o</c>. Floats: negated
    /// in their own type, or <c>x*s + o</c> in double precision. Every other
    /// value (null, strings, arrays, maps, ...) is returned unchanged.
    /// </summary>
    public object? Apply(object? value)
    {
        bool inv = Kind == TransformKind.Inverse;
        switch (value)
        {
            // Each branch boxes its own type: a ?: between long and double would make both double
            case bool b: return inv ? !b : b;
            case double d: return inv ? -d : (d * Scale) + Offset;
            case float f: return inv ? -f : Affine((double)f);
            case long l: return inv ? Negate(l) : Affine((double)l);
            case ulong u: return inv ? Negate(u) : Affine((double)u);
            case int i: return inv ? -(long)i : Affine((double)i);
            case uint ui: return inv ? -(long)ui : Affine((double)ui);
            case short s: return inv ? -(long)s : Affine((double)s);
            case ushort us: return inv ? -(long)us : Affine((double)us);
            case sbyte sb: return inv ? -(long)sb : Affine((double)sb);
            case byte by: return inv ? -(long)by : Affine((double)by);
            default: return value;
        }
    }

    /// <summary>Applies the transform to each value (see <see cref="Apply(object)"/>), into a new array.</summary>
    public object?[] Apply(object?[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var result = new object?[values.Length];
        for (int i = 0; i < values.Length; i++) result[i] = Apply(values[i]);
        return result;
    }

    /// <summary>Applies the transform to doubles, into a new array.</summary>
    public double[] Apply(double[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        var result = (double[])values.Clone();
        ApplyInPlace(result);
        return result;
    }

    /// <summary>Applies the transform to doubles, in place.</summary>
    public void ApplyInPlace(double[] values)
    {
        if (values is null) throw new ArgumentNullException(nameof(values));
        if (Kind == TransformKind.Inverse)
        {
            for (int i = 0; i < values.Length; i++) values[i] = -values[i];
        }
        else
        {
            double s = Scale, o = Offset;
            for (int i = 0; i < values.Length; i++) values[i] = (values[i] * s) + o;
        }
    }

    /// <summary>Applies a transform that may be absent (null: values returned as they are).</summary>
    public static object? Apply(Transform? transform, object? value) => transform is null ? value : transform.Apply(value);

    /// <inheritdoc/>
    public bool Equals(Transform? other) =>
        other is not null && other.Kind == Kind && other.Scale.Equals(Scale) && other.Offset.Equals(Offset);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as Transform);

    /// <inheritdoc/>
    public override int GetHashCode() => ((int)Kind * 397) ^ Scale.GetHashCode() ^ (Offset.GetHashCode() * 31);

    private object Affine(double x) => (x * Scale) + Offset;

    private static object Negate(long l) => l == long.MinValue ? 9223372036854775808UL : -l;

    private static object Negate(ulong u)
    {
        if (u <= long.MaxValue) return -(long)u;
        if (u == 9223372036854775808UL) return long.MinValue;
        return -(double)u; // below -2^63: no 64-bit integer holds it
    }

    private static bool IsFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d);

    /// <summary>
    /// number = [ "+" / "-" ] ( 1*DIGIT [ "." *DIGIT ] / "." 1*DIGIT ) [ exponent ];
    /// exponent = ( "e" / "E" ) [ "+" / "-" ] 1*DIGIT. ASCII digits only.
    /// </summary>
    private static bool IsNumber(string s)
    {
        int i = 0, n = s.Length;
        if (i < n && (s[i] == '+' || s[i] == '-')) i++;
        int intDigits = Digits(s, ref i);
        int fracDigits = 0;
        if (i < n && s[i] == '.')
        {
            i++;
            fracDigits = Digits(s, ref i);
        }
        if (intDigits == 0 && fracDigits == 0) return false;
        if (i < n && (s[i] == 'e' || s[i] == 'E'))
        {
            i++;
            if (i < n && (s[i] == '+' || s[i] == '-')) i++;
            if (Digits(s, ref i) == 0) return false;
        }
        return i == n;
    }

    private static int Digits(string s, ref int i)
    {
        int start = i;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
        return i - start;
    }

    private static double ParseNumber(string s)
    {
        bool negative = s[0] == '-';
        double d;
        try
        {
            d = double.Parse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
        }
        catch (OverflowException)
        {
            // .NET Framework throws where .NET Core 3.0+ and Python give an infinity
            d = negative ? double.NegativeInfinity : double.PositiveInfinity;
        }
        // .NET Framework parses "-0" (and "-0.0e5", "-1e-400") as +0
        if (d == 0 && negative) d = -0.0;
        return d;
    }

    private static string FormatNumber(double d)
    {
        // "R" is the shortest round-trip form on .NET Core 3.0+, but on .NET
        // Framework it can give 15 digits that do not read back as the same
        // double; then 17 digits always do.
        if (d == 0) return BitConverter.DoubleToInt64Bits(d) < 0 ? "-0" : "0"; // Framework drops the sign
        string r = d.ToString("R", CultureInfo.InvariantCulture);
        if (BitConverter.DoubleToInt64Bits(double.Parse(r, NumberStyles.Float, CultureInfo.InvariantCulture)) == BitConverter.DoubleToInt64Bits(d)) return r;
        return d.ToString("G17", CultureInfo.InvariantCulture);
    }
}

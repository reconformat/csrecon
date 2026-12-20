// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Globalization;
using System.Threading;
using Xunit;

namespace ReconFormat.Tests;

public class TransformTests
{
    // Each expected result comes from recon-spec/tools/reference_reader.py's
    // parse_transform (its 8.1 regex and Python's float()).
    [Theory]
    [InlineData("aff(1,0)", 1.0, 0.0)]
    [InlineData("aff( 2.5 , -1 )", 2.5, -1.0)]
    [InlineData("a ff(1, 2)", 1.0, 2.0)]
    [InlineData("aff(1,2) ", 1.0, 2.0)]
    [InlineData("aff(1.,.5)", 1.0, 0.5)]
    [InlineData("aff(+1e3,-2E-2)", 1000.0, -0.02)]
    [InlineData("aff(0.001,273.15)", 0.001, 273.15)]
    [InlineData("aff(1,-.5e-3)", 1.0, -0.0005)]
    [InlineData("aff(1e400,0)", double.PositiveInfinity, 0.0)]
    [InlineData("aff(-1e400,1e-400)", double.NegativeInfinity, 0.0)]
    [InlineData("aff(0.1,0.30000000000000004)", 0.1, 0.30000000000000004)]
    [InlineData("aff(1.7976931348623157e308,5e-324)", double.MaxValue, double.Epsilon)]
    public void ParsesAffine(string text, double scale, double offset)
    {
        var t = Transform.Parse(text);
        Assert.NotNull(t);
        Assert.Equal(TransformKind.Affine, t!.Kind);
        Assert.Equal(BitConverter.DoubleToInt64Bits(scale), BitConverter.DoubleToInt64Bits(t.Scale));
        Assert.Equal(BitConverter.DoubleToInt64Bits(offset), BitConverter.DoubleToInt64Bits(t.Offset));
    }

    [Fact]
    public void NegativeZeroKeepsItsSign()
    {
        var t = Transform.Parse("aff(-0,-0.0)")!;
        Assert.True(BitConverter.DoubleToInt64Bits(t.Scale) < 0);
        Assert.True(BitConverter.DoubleToInt64Bits(t.Offset) < 0);
        Assert.Equal("aff(-0,-0)", t.Format());
    }

    [Theory]
    [InlineData("inv")]
    [InlineData(" inv ")]
    [InlineData("i n v")]
    public void ParsesInverse(string text) => Assert.Same(Transform.Inverse, Transform.Parse(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NoTransform(string? text)
    {
        Assert.Null(Transform.Parse(text));
        Assert.True(Transform.TryParse(text, out var t));
        Assert.Null(t);
    }

    [Theory]
    [InlineData("INV")]
    [InlineData("Inv")]
    [InlineData("aff(1)")]
    [InlineData("aff(1,2,3)")]
    [InlineData("aff(1;2)")]
    [InlineData("aff(1,2")]
    [InlineData("aff(,1)")]
    [InlineData("aff(.,1)")]
    [InlineData("aff(1e,1)")]
    [InlineData("aff(0x10,1)")]
    [InlineData("aff(1,inf)")]
    [InlineData("aff(1,nan)")]
    [InlineData("aff(1,Infinity)")]
    [InlineData("aff(\t1,2)")]           // only U+0020 is ignored
    [InlineData("aff(1,2)\n")]
    [InlineData("aff( 1,2)")]
    [InlineData("aff(１,2)")]        // fullwidth digit
    [InlineData("aff(١,2)")]        // Arabic-Indic digit
    [InlineData("aff(1_0,2)")]
    [InlineData("aff(1,2)x")]
    [InlineData("inv inv")]
    [InlineData("aff(1,0,5)")]
    [InlineData("aff(0,5,1)")]           // a decimal comma
    [InlineData("AFF(1,2)")]
    [InlineData("aff(++1,2)")]
    [InlineData("aff(1e+,2)")]
    [InlineData("aff(1.5e3.2,1)")]
    [InlineData("aff[1,2]")]
    [InlineData("affine(1,2)")]
    [InlineData("aff()")]
    [InlineData("aff(,)")]
    [InlineData("aff(1,)")]
    [InlineData("neg")]
    public void RefusesAnythingElse(string text)
    {
        var e = Assert.Throws<InvalidTransformException>(() => Transform.Parse(text));
        Assert.Equal(text, e.Transform);
        Assert.IsAssignableFrom<ReconFormatException>(e);
        Assert.False(Transform.TryParse(text, out var t));
        Assert.Null(t);
    }

    [Fact]
    public void ParsingAndFormattingIgnoreTheCurrentCulture()
    {
        var saved = CultureInfo.CurrentCulture;
        try
        {
            // A decimal-comma locale, where double.Parse("0.5") would give 5
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var t = Transform.Parse("aff(0.5,1.25e3)")!;
            Assert.Equal(0.5, t.Scale);
            Assert.Equal(1250.0, t.Offset);
            Assert.Equal("aff(0.5,1250)", t.Format());
            Assert.Equal("aff(0.5,1250)", t.ToString());
            Assert.Throws<InvalidTransformException>(() => Transform.Parse("aff(0,5,1)"));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Theory]
    [InlineData(1.0, 0.0, "aff(1,0)")]
    [InlineData(0.1, -273.15, "aff(0.1,-273.15)")]
    [InlineData(1e21, 1e-7, "aff(1E+21,1E-07)")]
    [InlineData(-2.5, 0.30000000000000004, "aff(-2.5,0.30000000000000004)")]
    public void FormatsInTheGrammar(double scale, double offset, string expected)
    {
        string s = Transform.Affine(scale, offset).Format();
        // .NET Framework and .NET Core write exponents differently; both are in the grammar
        var back = Transform.Parse(s)!;
        Assert.Equal(scale, back.Scale);
        Assert.Equal(offset, back.Offset);
        if (!s.Contains("E")) Assert.Equal(expected, s);
        Assert.Equal("inv", Transform.Inverse.Format());
    }

    [Fact]
    public void FormatRoundTripsEveryDouble()
    {
        var random = new Random(1234);
        var bytes = new byte[8];
        for (int i = 0; i < 20000; i++)
        {
            random.NextBytes(bytes);
            double d = BitConverter.ToDouble(bytes, 0);
            if (double.IsNaN(d) || double.IsInfinity(d)) continue;
            var back = Transform.Parse(Transform.Affine(d, -d).Format())!;
            Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits(back.Scale));
            Assert.Equal(BitConverter.DoubleToInt64Bits(-d), BitConverter.DoubleToInt64Bits(back.Offset));
        }
    }

    [Fact]
    public void FormatRefusesNonFiniteNumbers()
    {
        Assert.Throws<InvalidOperationException>(() => Transform.Affine(double.PositiveInfinity, 0).Format());
        Assert.Throws<InvalidOperationException>(() => Transform.Affine(1, double.NaN).Format());
    }

    [Fact]
    public void AffineMultipliesThenAdds()
    {
        var t = Transform.Parse("aff(2,3)")!;
        Assert.Equal(13.0, t.Apply(5.0));          // 5*2 + 3, not (5 + 3)*2
        Assert.Equal(13.0, t.Apply(5L));           // an integer gives a double
        Assert.IsType<double>(t.Apply(5L));
        Assert.Equal(13.0, t.Apply(5));
        Assert.Equal(13.0, t.Apply((byte)5));
        Assert.Equal(13.0, t.Apply(5.0f));
        Assert.IsType<double>(t.Apply(5.0f));
        Assert.Equal(2.0 * 18446744073709551615.0 + 3, t.Apply(ulong.MaxValue));
        // float data in double precision: 0.1f is not 0.1
        Assert.Equal((double)0.1f * 2 + 3, Transform.Affine(2, 3).Apply(0.1f));
    }

    [Fact]
    public void BooleansAreNotNumbers()
    {
        var aff = Transform.Affine(2, 3);
        Assert.Equal(true, aff.Apply(true));
        Assert.Equal(false, aff.Apply(false));
        Assert.Equal(false, Transform.Inverse.Apply(true));
        Assert.Equal(true, Transform.Inverse.Apply(false));
    }

    [Fact]
    public void InverseNegatesExactly()
    {
        var inv = Transform.Inverse;
        Assert.Equal(-5L, inv.Apply(5L));
        Assert.Equal(-long.MaxValue, inv.Apply(long.MaxValue));
        Assert.Equal(9223372036854775808UL, inv.Apply(long.MinValue));   // 2^63 needs a ulong
        Assert.Equal(long.MinValue, inv.Apply(9223372036854775808UL));
        Assert.Equal(-(double)ulong.MaxValue, inv.Apply(ulong.MaxValue)); // no 64-bit integer holds it
        Assert.Equal(-5L, inv.Apply(5));
        Assert.Equal(-1.5f, Assert.IsType<float>(inv.Apply(1.5f)));
        Assert.Equal(-1.5, Assert.IsType<double>(inv.Apply(1.5)));
        Assert.True(BitConverter.DoubleToInt64Bits((double)inv.Apply(0.0)!) < 0);
    }

    [Fact]
    public void OtherValuesAreUnchanged()
    {
        var arr = new object?[] { 1L };
        foreach (var t in new[] { Transform.Inverse, Transform.Affine(2, 3) })
        {
            Assert.Null(t.Apply((object?)null));
            Assert.Equal("x", t.Apply("x"));
            Assert.Same(arr, t.Apply((object)arr));
            var map = new Msgpack.ReconMap();
            Assert.Same(map, t.Apply(map));
        }
        Assert.Equal(7L, Transform.Apply(null, 7L));
        Assert.Equal(-7L, Transform.Apply(Transform.Inverse, 7L));
    }

    [Fact]
    public void Columns()
    {
        var values = new[] { 1.0, -2.0, 0.5 };
        var aff = Transform.Affine(10, 1);
        Assert.Equal(new[] { 11.0, -19.0, 6.0 }, aff.Apply(values));
        Assert.Equal(new[] { 1.0, -2.0, 0.5 }, values);
        Transform.Inverse.ApplyInPlace(values);
        Assert.Equal(new[] { -1.0, 2.0, -0.5 }, values);
        var mixed = new object?[] { 1L, true, null, 2.5f, "s" };
        Assert.Equal(new object?[] { -1L, false, null, -2.5f, "s" }, Transform.Inverse.Apply(mixed));
    }

    [Fact]
    public void Equality()
    {
        Assert.Equal(Transform.Affine(1, 2), Transform.Parse("aff(1.0,2.0)"));
        Assert.NotEqual(Transform.Affine(1, 2), Transform.Affine(2, 1));
        Assert.NotEqual(Transform.Affine(-1, 0), Transform.Inverse);
        Assert.Equal(Transform.Affine(1, 2).GetHashCode(), Transform.Parse("aff(1,2)")!.GetHashCode());
    }
}

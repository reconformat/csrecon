// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ReconFormat.Tests;

/// <summary>
/// Damaged copies of the small fixtures: every truncation and flipped bytes.
/// Reading them may fail, but only with <see cref="ReconException"/>, never
/// with anything else (no IndexOutOfRange, InvalidCast, OutOfMemory, ...).
/// </summary>
public sealed class DamageTests
{
    public static IEnumerable<object[]> SmallFixtures()
    {
        foreach (string dir in Directory.GetDirectories(TestData.Fixtures).OrderBy(d => d, StringComparer.Ordinal))
        {
            foreach (string file in Directory.GetFiles(dir).Where(f => f.EndsWith(".mld", StringComparison.Ordinal) || f.EndsWith(".wll", StringComparison.Ordinal)))
            {
                if (new FileInfo(file).Length <= 2048) yield return new object[] { Path.GetFileName(dir) + "/" + Path.GetFileName(file) };
            }
        }
    }

    /// <summary>Opens and reads everything; returns normally or throws a ReconException.</summary>
    private static void ReadAll(byte[] data)
    {
        try
        {
            using var reader = ReconReader.Open(data, new ReconReaderOptions { MaxBlockSize = 1 << 20 });
            foreach (ReconTable t in reader.Tables)
            {
                foreach (string v in t.Variables)
                {
                    try
                    {
                        t.GetValues(v);
                        t.GetDoubles(v);
                    }
                    catch (ReconException)
                    {
                    }
                }
            }
            foreach (ReconObject o in reader.Objects)
            {
                try
                {
                    o.GetFields();
                }
                catch (ReconException)
                {
                }
            }
        }
        catch (ReconException)
        {
        }
    }

    [Theory]
    [MemberData(nameof(SmallFixtures))]
    public void EveryTruncation(string fixture)
    {
        byte[] data = File.ReadAllBytes(TestData.Fixture(fixture));
        for (int n = 0; n < data.Length; n++) ReadAll(data.Take(n).ToArray());
    }

    [Theory]
    [MemberData(nameof(SmallFixtures))]
    public void FlippedBytes(string fixture)
    {
        byte[] data = File.ReadAllBytes(TestData.Fixture(fixture));
        foreach (byte mask in new byte[] { 0x01, 0x10, 0x80, 0xff })
        {
            for (int i = 0; i < data.Length; i++)
            {
                byte[] damaged = (byte[])data.Clone();
                damaged[i] ^= mask;
                ReadAll(damaged);
            }
        }
    }

    [Fact]
    public void MeldTruncationsNeverGivePartialColumns()
    {
        byte[] data = File.ReadAllBytes(TestData.Fixture("meld-gzip-shuffle/shuffle.mld"));
        using var full = MeldReader.Open(data);
        var expected = full.Tables.SelectMany(t => t.Variables.Select(v => (t.Name, v, Values: t.GetValues(v)))).ToList();
        for (int n = 0; n < data.Length; n++)
        {
            MeldReader reader;
            try
            {
                reader = MeldReader.Open(data.Take(n).ToArray());
            }
            catch (ReconFormatException)
            {
                continue;
            }
            using (reader)
            {
                foreach (var (table, variable, values) in expected)
                {
                    try
                    {
                        Assert.Equal(values, reader.GetTable(table).GetValues(variable));
                    }
                    catch (ReconFormatException)
                    {
                    }
                }
            }
        }
    }
}

// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ReconFormat.Tests;

/// <summary>
/// recon-spec's conformance fixtures (copied into tests/fixtures), read and
/// compared with their expected output as recon-spec's tools/compare.py does.
/// </summary>
public sealed class FixtureTests
{
    private static List<Dictionary<string, object?>> Index()
    {
        var index = (Dictionary<string, object?>)Canonical.ParseJson(File.ReadAllText(TestData.Fixture("index.json")))!;
        return ((List<object?>)index["fixtures"]!).Cast<Dictionary<string, object?>>().ToList();
    }

    public static IEnumerable<object[]> Names() => Index().Select(f => new object[] { (string)f["name"]! });

    private static Dictionary<string, object?> Entry(string name) => Index().Single(f => (string)f["name"]! == name);

    private static bool Flag(Dictionary<string, object?> f, string key) => f.TryGetValue(key, out object? v) && v is true;

    [Theory]
    [MemberData(nameof(Names))]
    public void Fixture(string name)
    {
        var f = Entry(name);
        string path = TestData.Fixture((string)f["file"]!);
        if (Flag(f, "error"))
        {
            if (Flag(f, "data_only"))
            {
                // The header may be read; a dump of the whole file fails
                using var reader = ReconReader.Open(path);
                Assert.ThrowsAny<ReconException>(() => Canonical.Of(reader));
            }
            else
            {
                Assert.ThrowsAny<ReconException>(() =>
                {
                    using var reader = ReconReader.Open(path);
                    Canonical.Of(reader);
                });
            }
            return;
        }

        Dictionary<string, object?> actual;
        bool truncated;
        try
        {
            using var reader = ReconReader.Open(path);
            actual = Canonical.Of(reader);
            truncated = reader is WallReader w && w.IsTruncated;
        }
        catch (ReconFormatException) when (Flag(f, "corrupt"))
        {
            return; // 9.2: reporting the file as corrupt is allowed
        }
        Assert.Equal(Flag(f, "truncated"), truncated);

        List<string> diffs;
        if (f.TryGetValue("expected", out object? expected) && expected is string e)
        {
            diffs = Canonical.Compare(Canonical.ParseJson(File.ReadAllText(TestData.Fixture(e))), actual);
        }
        else
        {
            var checks = (Dictionary<string, object?>)Canonical.ParseJson(File.ReadAllText(TestData.Fixture((string)f["checks"]!)))!;
            diffs = CompareChecks(checks, actual);
        }
        Assert.True(diffs.Count == 0, name + ":\n" + string.Join("\n", diffs));
    }

    /// <summary>compare.py's compare_checks: sampled checks for a file too large for a full expected.json.</summary>
    private static List<string> CompareChecks(Dictionary<string, object?> checks, Dictionary<string, object?> actual)
    {
        var diffs = new List<string>();
        diffs.AddRange(Canonical.Compare(checks["format"], actual["format"], "$.format"));
        diffs.AddRange(Canonical.Compare(checks["metadata"], actual["metadata"], "$.metadata"));
        diffs.AddRange(Canonical.Compare(checks["objects"], actual["objects"], "$.objects"));
        var tables = (Dictionary<string, object?>)actual["tables"]!;
        var tableChecks = (Dictionary<string, object?>)checks["tables"]!;
        Assert.Equal(tableChecks.Keys.OrderBy(k => k, StringComparer.Ordinal), tables.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var tc in tableChecks)
        {
            var c = (Dictionary<string, object?>)tc.Value!;
            var variables = (Dictionary<string, object?>)((Dictionary<string, object?>)tables[tc.Key]!)["variables"]!;
            string p = "$.tables." + tc.Key;
            diffs.AddRange(Canonical.Compare(c["variable_count"], (long)variables.Count, p + ".variable_count"));
            foreach (var s in (Dictionary<string, object?>)c["samples"]!)
            {
                if (!variables.TryGetValue(s.Key, out object? got))
                {
                    diffs.Add(p + ": missing variable " + s.Key);
                    continue;
                }
                var sample = (Dictionary<string, object?>)s.Value!;
                var values = (List<object?>)((Dictionary<string, object?>)got!)["values"]!;
                if (c["row_count"] != null) diffs.AddRange(Canonical.Compare(c["row_count"], (long)values.Count, p + "." + s.Key + ".row_count"));
                diffs.AddRange(Canonical.Compare(sample["metadata"], ((Dictionary<string, object?>)got)["metadata"], p + "." + s.Key + ".metadata"));
                diffs.AddRange(Canonical.Compare(sample["first"], values.Take(3).ToList(), p + "." + s.Key + ".first"));
                diffs.AddRange(Canonical.Compare(sample["last"], values.Skip(Math.Max(0, values.Count - 3)).ToList(), p + "." + s.Key + ".last"));
            }
        }
        return diffs;
    }

    [Fact]
    public void UnknownCodecOpensButRefusesData()
    {
        using var reader = MeldReader.Open(TestData.Fixture("error-unknown-codec/unknown-codec.mld"));
        Assert.True(reader.IsCompressed);
        Assert.NotNull(reader.Codec);
        ReconTable table = reader.Tables.First();
        var e = Assert.Throws<UnsupportedCodecException>(() => table.GetValues(table.Variables.First()));
        Assert.Equal(reader.Codec, e.Codec);
    }

    [Fact]
    public void BadIdentifierIsRefused()
    {
        Assert.Throws<ReconFormatException>(() => ReconReader.Open(TestData.Fixture("error-bad-identifier/bad-identifier.mld")));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(TestData.Fixture("error-bad-identifier/bad-identifier.mld")));
    }

    [Fact]
    public void FormatsAreDetected()
    {
        using (var wall = ReconReader.Open(TestData.Fixture("wall-full/full.wll"))) Assert.IsType<WallReader>(wall);
        using (var meld = ReconReader.Open(TestData.Fixture("meld-gzip/gzip.mld"))) Assert.IsType<MeldReader>(meld);
        Assert.Throws<ReconFormatException>(() => WallReader.Open(TestData.Fixture("meld-gzip/gzip.mld")));
        Assert.Throws<ReconFormatException>(() => MeldReader.Open(TestData.Fixture("wall-full/full.wll")));
    }
}

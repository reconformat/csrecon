// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using Xunit;

namespace ReconFormat.Tests;

/// <summary>
/// Files this library writes, read by recon-spec's tools/reference_reader.py.
/// Runs only when RECON_SPEC (a recon-spec checkout) and RECON_PYTHON (a
/// Python with msgpack) are set, as CI does; otherwise each test passes
/// without checking anything.
/// </summary>
public sealed class ReferenceReaderTests
{
    private static readonly string? Spec = Environment.GetEnvironmentVariable("RECON_SPEC");
    private static readonly string? Python = Environment.GetEnvironmentVariable("RECON_PYTHON");

    private static bool Enabled => !string.IsNullOrEmpty(Spec) && !string.IsNullOrEmpty(Python);

    /// <summary>The reference reader's canonical JSON of a file, parsed.</summary>
    private static object? Reference(byte[] file, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), "csrecon-ref-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllBytes(path, file);
        try
        {
            var psi = new ProcessStartInfo(Python!)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            psi.Arguments = "-I \"" + Path.Combine(Spec!, "tools", "reference_reader.py") + "\" \"" + path + "\"";
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, "reference_reader.py failed: " + stderr);
            return Canonical.ParseJson(stdout);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Agrees(byte[] file, string extension)
    {
        if (!Enabled) return;
        Dictionary<string, object?> ours;
        using (var r = ReconReader.Open(file)) ours = Canonical.Of(r);
        Assert.Empty(Canonical.Compare(Reference(file, extension), ours));
    }

    [Fact]
    public void Wall() => Agrees(WriterTests.SampleWall(binary: false), ".wll");

    [Theory]
    [InlineData(MeldCodec.Gzip, true, false)]
    [InlineData(MeldCodec.Gzip, false, false)]
    [InlineData(MeldCodec.None, false, false)]
    [InlineData(MeldCodec.Gzip, true, true)]
    public void Meld(MeldCodec codec, bool shuffle, bool single) =>
        Agrees(WriterTests.SampleMeld(new MeldWriterOptions { Codec = codec, Shuffle = shuffle, Single = single }, binary: false), ".mld");

    [Theory]
    [MemberData(nameof(WriterTests.WallFixtures), MemberType = typeof(WriterTests))]
    public void ConvertedWallFixture(string file)
    {
        if (!Enabled) return;
        var ms = new MemoryStream();
        using (var w = WallReader.Open(File.ReadAllBytes(TestData.Fixture(file))))
        {
            WallToMeld.Convert(w, ms, new MeldWriterOptions { LeaveOpen = true });
        }
        Agrees(ms.ToArray(), ".mld");
    }
}

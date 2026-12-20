// Copyright (c) 2026 CAE Tech Limited
// SPDX-License-Identifier: MIT
using System.Linq;
using System.Reflection;
using Xunit;

namespace ReconFormat.Tests;

public class AssemblyTests
{
    private static readonly Assembly Library = typeof(Recon).Assembly;

    [Fact]
    public void ReferencesOnlyNetStandard()
    {
        // D14: the library brings no other assembly with it, so it cannot clash
        // with the versions a host application (or Aras Innovator's bin folder) loads.
        var references = Library.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.Equal(new[] { "netstandard" }, references);
    }

    [Fact]
    public void TargetsNetStandard20()
    {
        var target = Library.GetCustomAttribute<System.Runtime.Versioning.TargetFrameworkAttribute>();
        Assert.NotNull(target);
        Assert.Equal(".NETStandard,Version=v2.0", target!.FrameworkName);
    }

    [Fact]
    public void IdentifiersAreFourteenAsciiBytes()
    {
        Assert.Equal(Recon.IdentifierLength, System.Text.Encoding.ASCII.GetByteCount(Recon.WallIdentifier));
        Assert.Equal(Recon.IdentifierLength, System.Text.Encoding.ASCII.GetByteCount(Recon.MeldIdentifier));
        Assert.Equal(Recon.IdentifierLength + 4, Recon.HeaderOffset);
    }
}

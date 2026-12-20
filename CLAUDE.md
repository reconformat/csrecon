# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`csrecon` (NuGet package and root namespace `ReconFormat`) is the C# / .NET implementation of the
recon `wall` and `meld` simulation-results formats. The format is specified in
`../recon-spec/SPEC.md` plus the normative `../recon-spec/CLARIFICATIONS.md`;
`../recon-spec/tools/reference_reader.py` is an executable reference and `../recon-spec/fixtures`
the conformance fixtures. Siblings, each with a CLAUDE.md: `../pyrecon` (reference), `../jrecon`,
`../crecon`, `../tsrecon`, `../mrecon`, `../ReconFormat.jl`. The work plan is `../PLAN.md`,
phase N (N1 scaffold, N2 core, N3 readers, N4 writers, N5 conformance + console tools, N6/N7 Aras
integration beside the library, N8 release).

Public framing (user rule): a generic .NET library for recon. README, csproj `Description` and
`PackageTags` may say it is compatible with Aras Innovator (one DLL, no dependencies, loads on
.NET Framework 4.8 and .NET 8/10), as one compatibility note among others, but never that it was
written for or targets Aras.

Licence: MIT, Copyright (c) 2026 CAE Tech Limited. Every source file starts with
`// Copyright (c) 2026 CAE Tech Limited` and `// SPDX-License-Identifier: MIT`.

## Decisions (../PLAN.md)

- D13: ONE `netstandard2.0` library assembly. No `Span`/`Memory`/`System.Memory`/
  `BinaryPrimitives`: big-endian reads and writes are done by hand. Tests run on net48 (Windows
  only), net8.0 and net10.0.
- D14: ZERO package dependencies for the library: own msgpack, gzip through
  `System.IO.Compression`, own bzip2 decoder (N3). Test projects may use packages.
- D15: repo `csrecon`, package and namespace `ReconFormat`. Never name a type `ReconFormat`
  (it would shadow the namespace).

## Commands

There is no system-wide SDK on the development machine: use a portable .NET 10 SDK via
`DOTNET_ROOT` (set `DOTNET_CLI_TELEMETRY_OPTOUT=1`, `DOTNET_NOLOGO=1`). Memory is tight there:
build with `-m:1 -p:UseSharedCompilation=false` and run `dotnet build-server shutdown` after.

```
dotnet build
dotnet test                                    # net8.0 + net10.0 (+ net48 on Windows)
dotnet test -f net48                           # one framework
dotnet test --filter FullyQualifiedName~Msgpack
dotnet pack src/ReconFormat/ReconFormat.csproj -c Release -o artifacts
```

Without a .NET 8 runtime beside the SDK, `DOTNET_ROLL_FORWARD=Major` runs the net8.0 tests on the
10 runtime locally; CI runs them on a real 8.0 runtime.

## Layout and conventions

- `src/ReconFormat/`: the library. `Directory.Build.props` sets C# `latest`, nullable,
  warnings as errors, deterministic builds and the package's Authors/Copyright. C# `latest` is
  fine only for features that need no runtime types: no records/`init` (no `IsExternalInit`),
  no `Index`/`Range`, no nullable attributes from the BCL (`NotNullWhen` etc. are absent from
  netstandard2.0; declare internal copies if ever needed). SourceLink is built into the SDK.
- `tests/ReconFormat.Tests/`: xUnit 2. `TargetFrameworks` adds `net48` only on Windows
  (`Microsoft.NETFramework.ReferenceAssemblies` for building it). `AssemblyTests` checks the
  library references only `netstandard` and targets .NET Standard 2.0.
- CI (`.github/workflows/ci.yml`): ubuntu-latest and windows-latest build and `dotnet test`
  (Windows includes net48); a `package` job packs and fails if the nuspec has any `<dependency>`
  or the package holds anything but `lib/netstandard2.0/ReconFormat.dll` + XML docs. No macOS
  (free-plan runners never start).
- Commits start with the ClickUp task id (`CU-...`).

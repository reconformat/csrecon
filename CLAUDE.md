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
  (`Microsoft.NETFramework.ReferenceAssemblies` for building it, and a `System.Net.Http`
  reference, which .NET Framework projects lack by default). `AssemblyTests` checks the
  library references only `netstandard` and targets .NET Standard 2.0. `TestHttpServer` is a
  loopback `TcpListener` HTTP/1.1 server (one request per connection) that honours or ignores
  Range, sends 416 past the end, short 206s, error statuses, ETag/Last-Modified, and records
  each request: HTTP tests never touch the internet (no `HttpListener`: it needs URL ACLs on
  Windows). `Hex` builds msgpack test bytes from hex.
- CI (`.github/workflows/ci.yml`): ubuntu-latest and windows-latest build and `dotnet test`
  (Windows includes net48); a `package` job packs and fails if the nuspec has any `<dependency>`
  or the package holds anything but `lib/netstandard2.0/ReconFormat.dll` + XML docs. No macOS
  (free-plan runners never start).
- Commits start with the ClickUp task id (`CU-...`).

## Architecture

- `Errors.cs`: `ReconException` (base) → `ReconFormatException` (corrupt data) →
  `ReconTruncatedException` (data ends early: msgpack cut short, `ReadExactly` past the end) and
  `InvalidTransformException` (`Transform`: the text); `UnsupportedCodecException` (`Codec`, 7.5),
  `UnsupportedFilterException` (`Filter`, `Variable`, 7.7), `MissingDataException` (6.4, wall
  aliases of no signal), `ReconHttpException` (`StatusCode`, 0 = no response; `Uri`),
  `SourceChangedException`. Wrong arguments are the `ArgumentException` family.
- `Msgpack/` (namespace `ReconFormat.Msgpack`): `MsgpackReader` over a range of a `byte[]`
  (`Read`, `Skip` (iterative, any depth), `PeekType`, `TryReadNil`/`TryReadArrayHeader`/
  `TryReadMapHeader`/`TryReadString`, and the column fast paths `TryReadFloat64Array` (all
  0xcb, one pass), `TryReadFloat32Array`, `TryReadNumberArray` (any float, integers within
  ±2^53); each returns false leaving the value unread). Values: nil `null`, `bool`, integers
  `long` (or `ulong` only above `long.MaxValue`), float 32 `float`, float 64 `double`, str
  `string`, bin `byte[]` (copied), array `object?[]`, map `ReconMap`, ext `MsgpackExt` (kept
  opaque; 0xc1 refused). Lengths are checked against the bytes left before allocating (array
  n ≤ remaining, map 2n ≤ remaining); nesting beyond `MaxDepth` (256) is refused (IIS threads
  have small stacks). `ReconMap`: ordered, any keys incl. nil, keys compared as Python does
  (`KeyComparer`: 1, 1.0 and true one key; strings ordinal; byte[]/arrays by content); a
  repeated key keeps its first position and last value (Python's dict); linear scan below 9
  entries, then a `Dictionary` index. `MsgpackWriter`: smallest int format by value (as Python
  msgpack), `double` always float 64, `float` float 32, shortest str (str 8 too), strings must
  be valid UTF-16, `WriteUInt64Full` (9-byte uint 64 for meld placeholders, N4),
  `WriteFloat64Array`, `WriteValue(object)` for all the above plus IDictionary,
  `IEnumerable<KeyValuePair<string, object?>>` and any IEnumerable. `MsgpackCodec.Decode`
  (exactly one value) / `Encode`. `BigEndian` (hand byte swaps; float bits through an explicit-
  layout struct, since netstandard2.0 lacks `BitConverter.SingleToInt32Bits`), `Utf8`.
- `IO/` (namespace `ReconFormat.IO`): `RandomAccessSource` (abstract, `IDisposable`, thread
  safe): `GetLength()`/`GetLengthAsync()` (null if unknowable), `Read(offset, buffer, index,
  count)` and `Read(offset, count)` short only at the end of the file, `ReadExactly`
  (`ReconTruncatedException`), async twins; subclasses implement `ReadCore` (and optionally
  `ReadCoreAsync`). Factories: `FromBytes` (not copied), `FromStream` (seekable; seek+read under
  a lock; length asked each time so a growing wall is seen), `FromFile` (FileStream, buffer 1,
  `FileShare.ReadWrite` by default so a wall still being written can be opened; an overload takes
  the sharing), `FromUrl` → `HttpSource` (as tsrecon's `fromUrl`): the first read starting within
  `Prefetch` (64 KiB) fetches `[0, max(prefetch, end))` and keeps it (concurrent first reads share
  one task; a failed one is retried); 206 checks Content-Range's start and takes its total; 200
  keeps the whole body; 416 = end of file; a short 206 is completed by more requests; the first
  ETag (else Last-Modified) must not change; other statuses `ReconHttpException`. `GetLength`:
  the prefetch's Content-Range, else HEAD Content-Length (not with Content-Encoding).
  `HttpSourceOptions`: `Client` (not disposed by the source; else it owns one), `Headers`,
  `Prefetch`. The sync API blocks on the async one (`ConfigureAwait(false)` everywhere, so no
  deadlock under a synchronisation context). `RequestCount` for tests.
- `Transform.cs` (section 8): `Transform.Parse` (null for null/""/spaces; strips U+0020 only;
  hand-written check of the 8.1 grammar, ASCII digits only; numbers by `double.Parse` in the
  invariant culture) / `TryParse`; `Kind` (`Inverse`/`Affine`), `Scale`, `Offset`; `Format()`
  for writers (shortest round trip, refuses non-finite); `Apply(object?)` (bool: not / unchanged;
  integers: exact negation (`long`, `ulong` for 2^63, `double` only below -2^63), aff →
  `double` `x*s + o`; float negated as float, aff in double; everything else unchanged),
  `Apply(object?[])`, `Apply(double[])` (copy), `ApplyInPlace(double[])`.

## Traps

- `?:` between `long` and `double` (or `float` and `double`) converts both to `double` before
  boxing: `inv ? -(long)i : x * s + o` returned -5.0 for -5. Box each branch separately.
- .NET Framework's `double.Parse` throws `OverflowException` for `1e400` (.NET Core and Python
  give infinity) and returns +0 for `"-0"`; `ToString("R")` drops the sign of -0 and can give 15
  digits that do not round-trip. `Transform` handles all three (G17 fallback, sign restored).
- .NET Framework's UTF-8 decoder does not replace invalid bytes per maximal subpart as Python,
  TextDecoder and .NET Core do; `Utf8` decodes invalid input itself (valid input goes to
  `Encoding.UTF8`, where every runtime agrees).
- `Encoding.UTF8.GetBytes` silently replaces unpaired surrogates; the writer uses a throwing
  `UTF8Encoding` and refuses them.
- Python msgpack, the reference, decodes repeated map keys last-value-wins and treats 1, 1.0
  and True as one key; `ReconMap` does the same.
- A `netstandard2.0` library that uses `HttpClient` adds no NuGet dependency (it is part of
  netstandard), but a .NET Framework *caller* that names `HttpClient` needs a `System.Net.Http`
  reference.

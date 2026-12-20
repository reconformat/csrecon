# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`csrecon` (NuGet package and root namespace `ReconFormat`) is the C# / .NET implementation of the
recon `wall` and `meld` simulation-results formats. The format is specified in
`../recon-spec/SPEC.md` plus the normative `../recon-spec/CLARIFICATIONS.md`;
`../recon-spec/tools/reference_reader.py` is an executable reference and `../recon-spec/fixtures`
the conformance fixtures. Siblings, each with a CLAUDE.md: `../pyrecon` (reference), `../jrecon`,
`../crecon`, `../tsrecon`, `../mrecon`, `../ReconFormat.jl`. The work plan is `../PLAN.md`,
phase N (N1 scaffold, N2 core, N3 readers, N4 writers, N5 conformance + console tools (done), N6/N7 Aras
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
  Windows). `Hex` builds msgpack test bytes from hex. `WriterTests`: a sample with every value
  type, metadata of every owner, aliases and objects written as wall and meld (each codec,
  shuffle, `Single`, wall2meld) and compared; header shrink and zero gap; interrupted writers and
  missing data; offsets past 4 GiB through a positional callback into a sparse source; a wall read
  while written; refusals; gzip determinism; every wall fixture converted and every meld fixture
  re-written, compared value for value. `ReferenceReaderTests` run recon-spec's
  `reference_reader.py` on written files when `RECON_SPEC` (checkout) and `RECON_PYTHON` (with
  msgpack) are set, as CI sets them (recon-spec pinned at the fixtures' commit); otherwise they
  pass without checking.
- `tests/fixtures/`: recon-spec's conformance fixtures, copied verbatim from recon-spec main at
  2cba175 (`git archive origin/main fixtures`). Refresh them the same way when recon-spec changes
  them. `FixtureTests` reads every fixture of `index.json` and compares with `expected.json` (or
  `checks.json`) as recon-spec's `tools/compare.py` does; error fixtures must throw
  `ReconException` (`data_only`: on reading data, not on opening), `truncated` must match
  `WallReader.IsTruncated`, `corrupt` may throw `ReconFormatException`. `Canonical` (tests only)
  builds the canonical form from a reader, compares exactly (ints vs floats by value through
  `BigInteger`) and parses JSON itself, with doubles correctly rounded by an exact `BigInteger`
  check (.NET Framework's `double.Parse` is not always correctly rounded). `TestData` finds
  `tests/` by walking up from the test assembly. `TestFiles` builds melds (header sized with
  9-byte offsets, zero padding after) and walls byte by byte, and shuffled columns;
  `CountingSource` counts reads and disposal; `TrickleStream` is forward only, a few bytes per read.
- `tools/ReconDump`, `tools/ReconWrite`: net8.0 console projects (`RollForward` Major,
  `InvariantGlobalization`) referencing the library; in the solution, not packed. `recon-dump
  FILE`: canonical JSON (`CanonicalJson`): doubles by "R" (shortest round trip on .NET Core),
  `.0` added to whole ones, whole ones of 2^53 or more rebuilt in exponent form ("R" leaves 2^53
  as digits; exponent only from about 1e16), `NaN`/`Infinity`/`-0.0` as Python; floats widened;
  strings with every non-ASCII char `\u`-escaped (so the console code page never matters; bytes
  written to stdout as UTF-8); non-string keys as Python's json (null/true/false/ints/floats;
  other keys and ext values refused, exit 1); bin as a list of bytes (as tsrecon). `recon-write
  SCENARIO OUT`: matrix scenarios (types float64/float32/int/bool/string; unknown types exit 3),
  wall rows in order, meld columns (`double[]`/`float[]`/values), meld objects merged.
  CI job `conformance`: recon-spec (pinned) `check.py` against recon-dump, and `matrix.py` with
  the reference and csrecon as writers and readers.
- `tests/ReconFormat.Tests/data/bzip2/`: test vectors made by `make.py` with Python's bz2
  (libbzip2): `python -I tests/ReconFormat.Tests/data/bzip2/make.py` rewrites the `.bz2` files and
  `cases.json` (output length and SHA-256) identically. `DamageTests` reads every truncation and
  flipped bytes (masks 01/10/80/ff) of each fixture under 2 KB: only `ReconException` may escape.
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
  `TryReadMapHeader`/`TryReadString`/`TryReadFloat64`/`TryReadFloat32` (one value, unboxed), and the column fast paths `TryReadFloat64Array` (all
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
- Readers (N3, namespace `ReconFormat`). `ReconReader` (abstract, `IDisposable`, thread safe):
  `Format` (`ReconFileFormat.Wall`/`Meld`), `Metadata`, `Tables`/`Objects` (header order, first of
  a repeated name wins), `GetTable`/`TryGetTable`/`GetObject`/`TryGetObject` (`KeyNotFoundException`),
  static `Open(path | RandomAccessSource | byte[] | Uri | Stream, ReconReaderOptions?)` and
  `OpenAsync(source | Uri)` detecting the format from the identifier. `WallReader`/`MeldReader`
  have the same `Open`s (`static new`) for one format, plus `WallReader.OpenAsync(Stream)`.
  `ReconTable`: `Name`, `Metadata`, `Variables` (meld: `vars` order; wall: sigs then als),
  `Contains`, `GetVariableMetadata`, `GetTransform` (text as stored, null for none/blank),
  `IsAvailable`, `GetDoubles` (transformed; ints converted, nil NaN, anything else
  `ReconFormatException`), `GetValues` (transformed msgpack values; float 32 columns box back to
  `float`), async twins; results are the caller's own (values deep-copied out of the cache).
  `ReconObject`: `Name`, `Metadata`, `IsAvailable`, `GetFields`/`GetFieldsAsync`.
  `ReconReaderOptions`: `LeaveOpen` (default false: a source/stream passed in is disposed by the
  reader; ones it opens itself always are), `CacheSize` (meld, bytes, 64 MiB, 0 off), `MaxBlockSize`
  (256 MiB: largest meld block stored or decompressed, wall entry, header), `Http`. Metadata maps
  are shared: callers must not change them. Subclassing is internal (`private protected` ctors).
  - `ReconTable`'s internals: `VariableInfo` (name, metadata, transform parsed lazily; an invalid
    one, or a non-string `t`, throws `InvalidTransformException` on every read of that variable:
    8.3 "refuse that variable", not read untransformed), abstract `ReadColumn(Async)` giving an
    untransformed `Column`.
  - `Column` (internal): `Float64`/`Float32` kinds hold `double[]` (float 32 widened), `Values`
    holds `object?[]`. `Decode`: `TryReadFloat64Array`, then `TryReadFloat32Array`, then value by
    value (`TryReadNumberArray` is not used: it would turn integers into doubles); the array must
    fill the block. `Unshuffle` (7.7, as the reference: fix/16/32 array header, n records of 9 or
    5 bytes, first plane all CB or all CA; bytes after an empty column refused).
  - `MeldReader`: opening reads 18 bytes then the header (2 reads); `Codec` (null, "bzip2",
    "gzip", or `comp` as text), `IsCompressed`, `ClearCache`. Header structure is checked at
    opening (maps where maps belong, `vars` an array of strings, names strings: else
    `ReconFormatException`); `i`/`l` are checked at reading. A read: location (not two unsigned
    integers → `MissingDataException`, 6.4; a `vars` name with no `toff` entry too) → codec
    (unknown → `UnsupportedCodecException`, before any read) → filter (`f` with a non-string comp,
    or not "shuffle" → `UnsupportedFilterException`) → bounds (offset < end of header →
    `ReconFormatException` 1.3.3; past the end → `ReconTruncatedException` from `ReadExactly`; over
    `MaxBlockSize`) → read → decompress → decode → `BlockCache` (LRU by bytes, keyed by offset,
    length and shuffle, so aliases reuse their signal's column) → the table's row count (first
    column read sets `MeldTable.RowCount`; a different length is `ReconFormatException`, 5.3.4).
    `MeldTable.GetFilter`. `MeldObject` decodes its block each time; it must be a map.
  - `WallReader` reads in one pass at opening through `WallParser` (push: `Feed(chunk)` /
    `Finish()`), 1 MiB chunks from a source (until a short read) or a stream, then disposes the
    source unless `LeaveOpen`; it keeps only decoded columns. Each entry is first `Skip`ped: one
    that is not exactly one msgpack value (incl. an empty entry) stops reading with `IsTruncated`
    (9.2, as the reference), as does a file ending inside an entry or its length (9.1). Entries
    that decode but break the format (not a one-key map, row of the wrong length, field value not
    a map) are `ReconFormatException`; keys that name nothing are ignored. Rows are decoded into a
    scratch row and filed whole; `ColumnBuilder` keeps doubles while a column is all float 64 (or
    all float 32), else boxed values. An entry over `MaxBlockSize` is skipped without buffering:
    complete → `ReconFormatException`, cut short → truncated. `WallTable`: `Signals`, `Aliases`,
    `RowCount`, `TryGetAlias` (alias of no signal or of an alias → not available,
    `MissingDataException`). `WallObject`: fields applied in order (ReconMap.Set: first position,
    last value), deep-copied out.
- Writers (N4, namespace `ReconFormat`; internals in `Writing/`). Shared: `WriterSupport` (names
  non-empty valid UTF-16, pre-encoded as msgpack str; metadata/field maps accepted as `ReconMap`,
  `IDictionary` or `KeyValuePair<string, object?>`s, string keys only (2.3.3), encoded at
  declaration, empty = none; transforms checked by `Transform.Parse`, blank = none; writers'
  `MsgpackWriter`s have `RefuseExt`, 2.3.1), `TableDefinition`/`VariableDefinition` (one
  namespace per table, an alias names a signal declared before it), `FileDefinition` (tables and
  objects share names), `Sink` (`StreamSink`: the file starts at the stream's position;
  `ForFile`: `FileShare.Read`; append and positional callbacks). Headers always carry
  `fmeta`/`tmeta`/`vmeta` (and `als` in walls, `comp` in melds), empty if need be, because older
  readers (pyrecon 1.x, Appendix A) require them, as tsrecon and ReconFormat.jl do; `vmeta` holds
  only variables with metadata; nothing is ever nil; `t` only when there is a transform.
  - `WallWriter` (path / Stream / append callback; `WallWriterOptions`: `Metadata`, `LeaveOpen`,
    `BufferSize` 64 KiB): `AddTable`/`AddObject` → `WallTableWriter` (`AddSignal`, `AddAlias`
    (string or `Transform`), `AddRow(double[])` fast path, `AddRow(params object?[])`),
    `WallObjectWriter` (`AddFields`, `SetField`). The header is queued at `WriteHeader` or the
    first entry; entries go into one `MsgpackWriter` buffer with a 4-byte length patched at the
    end (`PatchUInt32`), and an entry that throws half way is cut off (`Truncate`), so never a
    partial row; the buffer goes to the sink when full, at `Flush` (also flushes the stream) and
    `Close`. A failed sink write is kept; later calls throw `InvalidOperationException`.
  - `MeldWriter` (path / seekable Stream / positional callback; `MeldWriterOptions`: `Metadata`,
    `Codec` (`Gzip` default, `None`; `Bzip2` → `UnsupportedCodecException`, D12), `Shuffle`
    (default true, only with gzip), `Single` (column doubles as float 32; objects and metadata keep
    float 64), `LeaveOpen`). `WriteHeader` (or the first write) writes the header with a 9-byte
    placeholder (fixstr `"????????"`) for every `i`/`l` and, with gzip + shuffle, `"f": "shuffle"`
    on every variable. `MeldTableWriter.Write(signal, double[] | float[] | IEnumerable)`: each column
    once, all the table's columns one length (5.3.4); an `IEnumerable` that is all `double` (or all
    `float`) takes the typed path; non-empty float columns are shuffled
    (`WriteFloat64ArrayShuffled`/`WriteFloat32ArrayShuffled`), then gzip'd by `GzipWriter` and
    appended at `_end`. `MeldObjectWriter.Write(map)`. `Close(allowMissing = false)` rewrites the
    header with 9-byte uint 64s (`WriteUInt64Full`); dropped filters shrink it: length field
    updated, gap zeroed (6.2, 6.3); unwritten data keeps placeholders (6.4); `Close()` refuses
    unwritten signals/objects (leaving the placeholders and closing). `Dispose` = `Close(true)`.
    `vars` is declaration order; an alias gets its signal's `i`/`l`/`f` plus its own `t`.
    `SkipForTesting` (internal) leaves a gap, for the 4 GiB test.
  - `WallToMeld.Convert(WallReader, path | Stream, MeldWriterOptions?, Action<string>? warning)`:
    signals as stored (`WallTable.RawColumn`: float 64 → `double[]`, float 32 → `float[]`, else
    values, so types are kept), aliases with their stored transform text; an alias of no signal or
    with an invalid transform is left out with a warning (as crecon and tsrecon); objects merged;
    the meld's `fmeta` is the wall's.
- `Codecs/GzipWriter` (internal): one member per block, header written by hand (MTIME 0, XFL 0,
  OS 255), deflate from `DeflateStream` (`CompressionLevel.Optimal`), an empty deflate stream
  (`03 00`) if it wrote nothing, CRC-32 and ISIZE. Every runtime's `DeflateStream` is zlib
  (bundled since .NET Framework 4.5; zlib-ng from .NET 9): output valid everywhere (net48 tests
  read back and the reference reader agrees), identical within a runtime, not across runtimes.
- `Codecs/` (internal, namespace `ReconFormat.Codecs`): `Crc32` (gzip reflected, bzip2 MSB-first).
  `Gzip.Decompress`: walks members itself (RFC 1952 header parsed here, FHCRC not checked, as
  Python; zero bytes between/after members skipped, as Python's `gzip.decompress`; anything else
  refused), inflates with `DeflateStream` over a `FeedStream`, checks CRC-32 and ISIZE. Output
  bounded by min(`MaxBlockSize`, 1032 × input + 4096). `Bzip2.Decompress`: own decoder (D14),
  every concatenated stream, block and stream CRCs, 2-6 tables, up to 32767 selectors, canonical
  Huffman with a 10-bit lookup, runs bounded by the block size, randomised blocks refused,
  bytes after the last stream refused (Python ignores trailing garbage that is not bzip2; we are
  stricter, as crecon). Output bounded only by `MaxBlockSize` (bzip2 can legitimately exceed
  10^6:1). `OutputBuffer` grows to one byte past its limit so overflow is seen.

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
- .NET Framework's `GZipStream` stops after the first gzip member, and no runtime's
  `DeflateStream` says where the deflate data ended or that it was cut short (it just returns 0).
  `Gzip` finds each member's end by handing the inflater the byte before the expected trailer on
  its own: if it asks for that byte and finishes without asking for more, the data ends exactly
  there; otherwise (several members, damage) it re-inflates feeding one byte per read, so the
  bytes taken are exactly the deflate data. A request after the last byte = truncated.
- `GZipStream` given no bytes writes nothing at all (not an empty member): tests use a hand-made
  empty member.
- `* text=auto` would let git rewrite line endings inside binary fixtures that happen to hold no
  NUL byte: `.gitattributes` marks `*.mld`, `*.wll`, `*.bz2`, `*.gz`, `*.bin` binary and
  `tests/fixtures/**` `-text`.
- On net8.0 targets, `array.Reverse()` binds to the span `MemoryExtensions.Reverse` (void) with C# 14 first-class spans, not LINQ: write `Enumerable.Reverse(array)`. net10.0 and net48 compile the LINQ call, so only CI (or building net8.0) shows it.
- A static method in a derived class with the same signature as the base's (`WallReader.Open`
  vs `ReconReader.Open`) needs `new`, or warnings-as-errors fails the build.
- `dotnet` on a matrix command line: `matrix.py` splits commands with `shlex` (POSIX), so
  Windows paths with backslashes break; use forward slashes.
- A method named `Finalize` warns (CS0465, an error here): the writers use `WriteHeader`.
- Python's `json.dumps(sort_keys=True)`, the reference reader's output, cannot write bin values
  or maps whose keys mix types: `ReferenceReaderTests` use the sample without them.
- In shuffle, "f" + "shuffle" is 10 bytes of header per variable: what a column that was not
  shuffled gives back at the rewrite.
- A `netstandard2.0` library that uses `HttpClient` adds no NuGet dependency (it is part of
  netstandard), but a .NET Framework *caller* that names `HttpClient` needs a `System.Net.Http`
  reference.

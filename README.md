# ReconFormat for .NET (csrecon)

A C# implementation of the [recon](https://github.com/reconformat/recon-spec) `wall` and `meld`
formats for simulation results.

- **One assembly, no dependencies.** `ReconFormat.dll` targets `netstandard2.0` and references
  nothing but the framework: its own msgpack codec, gzip through `System.IO.Compression`.
- **Runs on .NET Framework 4.8, .NET 8 and .NET 10**, on Windows and Linux, and on anything else
  that implements .NET Standard 2.0 (Mono, Unity, PowerShell 7, and Windows PowerShell 5.1 on
  .NET Framework 4.7.2 or later).
- **Compatible with Aras Innovator.** Because it is a single dependency-free DLL that loads on
  both .NET Framework 4.8 and .NET 8/10, it can be referenced from Aras Innovator server methods
  (copy it to the server's `bin` folder and list it in `method-config.xml`).
- **Reads from anywhere:** a byte array, a seekable `Stream`, a file, or a URL with HTTP `Range`
  requests, so only the parts of a meld that are asked for are fetched. A wall still being
  written can be read from its path or from a forward-only stream.
- **Every codec of the format:** uncompressed, gzip (through `System.IO.Compression`) with the
  shuffle filter, and bzip2 (its own decoder, so still no dependencies). Decompression is
  bounded, so a damaged or hostile file cannot exhaust memory.

Status: in development. Reading and writing are complete: msgpack, sources, transforms, the wall
and meld readers (checked against recon-spec's conformance fixtures), the wall and meld writers
and wall-to-meld conversion (read back by recon-spec's reference reader). The format is specified in
[recon-spec](https://github.com/reconformat/recon-spec) (`SPEC.md` and the normative
`CLARIFICATIONS.md`); sibling implementations are
[pyrecon](https://github.com/reconformat/pyrecon), [jrecon](https://github.com/reconformat/jrecon),
[crecon](https://github.com/reconformat/crecon), [tsrecon](https://github.com/reconformat/tsrecon),
[mrecon](https://github.com/reconformat/mrecon) and
[ReconFormat.jl](https://github.com/reconformat/ReconFormat.jl).

## Reading

```csharp
using ReconFormat;

using ReconReader reader = ReconReader.Open("results.mld");   // or .wll; also a Stream,
                                                             // byte[], Uri or RandomAccessSource
foreach (ReconTable table in reader.Tables)
{
    foreach (string name in table.Variables)                 // signals and aliases
        Console.WriteLine($"{table.Name}.{name} {table.GetVariableMetadata(name)["units"]}");
}
ReconTable t = reader.GetTable("results");
double[] time = t.GetDoubles("time");      // transformed (inv, aff) as the file says
object?[] modes = t.GetValues("mode");     // any msgpack values: long, string, bool, ...
ReconMap parameters = reader.GetObject("parameters").GetFields();
```

A meld reads only its header when opened and each column when first asked for, keeping decoded
columns in a cache (`ReconReaderOptions.CacheSize`); over HTTP that is one request per column. A
wall is read in one pass when opened; `WallReader.IsTruncated` says it ended inside an entry, as a
file still being written does. Every read has an `...Async` twin.

What cannot be read is reported with an exception for that variable only: `MissingDataException`
(the data was never written), `UnsupportedCodecException`, `UnsupportedFilterException`,
`InvalidTransformException`, or `ReconFormatException` for damage.

## Writing

```csharp
using ReconFormat;

// A wall grows row by row while a simulation runs; readers may open it meanwhile
using (var wall = new WallWriter("results.wll", new WallWriterOptions { Metadata = new ReconMap { { "title", "run 1" } } }))
{
    WallTableWriter t = wall.AddTable("results")
        .AddSignal("time", new ReconMap { { "units", "s" } })
        .AddSignal("x")
        .AddSignal("mode")
        .AddAlias("neg_x", "x", "inv");              // transforms: inv, aff(scale,offset)
    WallObjectWriter p = wall.AddObject("parameters");
    p.AddFields(new ReconMap { { "k", 2.5 } });
    t.AddRow(0.0, 1.5, "start");                   // any values: double, float (float 32), long, string, ...
    t.AddRow(new[] { 0.1, 1.6, 2.0 });             // or a double[] in one pass
    wall.Flush();                                   // every complete row is now in the file
}

// A meld is written column by column, gzip-compressed with the shuffle filter by default
using (var meld = new MeldWriter("results.mld"))   // also a seekable Stream or a positional callback
{
    MeldTableWriter t = meld.AddTable("results").AddSignal("time").AddSignal("x").AddAlias("neg_x", "x", "inv");
    MeldObjectWriter p = meld.AddObject("parameters");
    t.Write("time", new[] { 0.0, 0.1 });
    t.Write("x", new[] { 1.5, 1.6 });              // also float[] and any values (long[], string[], ...)
    p.Write(new ReconMap { { "k", 2.5 } });
    meld.Close();                                   // refuses if a signal or object was never written
}

// A wall converted to a meld: types kept, aliases stored once with their transform
using (var wall = WallReader.Open("results.wll"))
    WallToMeld.Convert(wall, "results.mld", warning: Console.Error.WriteLine);
```

`MeldWriterOptions`: `Codec` (`Gzip`, the default, or `None`; bzip2 melds are read but not
written, and asking for one throws `UnsupportedCodecException`), `Shuffle` (default true), `Single`
(store column doubles as float 32). A meld's header is written first with 9-byte placeholders for
every offset and rewritten at close, so data never has to be held in memory and files may pass
4 GiB; a writer stopped before closing leaves a file whose data reads as missing. gzip members carry
no time stamp or host (OS 255), so a column always compresses to the same bytes with a given
runtime; the deflate data itself comes from the runtime's zlib, which differs between .NET
Framework, .NET 8 and .NET 9+, so files are valid everywhere but not byte-identical across runtimes.

## The layers underneath

```csharp
using ReconFormat;
using ReconFormat.IO;
using ReconFormat.Msgpack;

// Sources: random access to bytes, synchronous or asynchronous
using var file = RandomAccessSource.FromFile("results.mld");          // also FromBytes, FromStream
using var remote = RandomAccessSource.FromUrl("https://example.com/results.mld");
byte[] head = remote.ReadExactly(0, 18);  // the first read fetches 64 KiB and keeps it
long? size = await remote.GetLengthAsync();

// msgpack: values decode to plain .NET objects
object? value = MsgpackCodec.Decode(bytes);   // null, bool, long/ulong, float/double, string,
                                              // byte[], object?[], ReconMap, MsgpackExt
var reader = new MsgpackReader(bytes);
if (reader.TryReadFloat64Array(out double[] column)) { /* one pass, no boxing */ }
byte[] encoded = MsgpackCodec.Encode(new ReconMap { { "x", 1.5 } });

// Transforms (CLARIFICATIONS.md section 8)
Transform? t = Transform.Parse("aff(0.001,273.15)");   // null for no transform
double[] kelvin = t!.Apply(new[] { 20.0, 25.0 });      // x*scale + offset
```

Errors derive from `ReconException`: `ReconFormatException` (corrupt data; `ReconTruncatedException`
when it ends early, `InvalidTransformException` for a transform outside the grammar),
`UnsupportedCodecException`, `UnsupportedFilterException`, `MissingDataException`,
`ReconHttpException` and `SourceChangedException`.

On .NET Framework, code that passes its own `HttpClient` to `HttpSourceOptions` needs a reference
to `System.Net.Http`, as any use of `HttpClient` there does.

## Console tools

`tools/ReconDump` and `tools/ReconWrite` (net8.0, rolling forward to newer runtimes) are the
commands recon-spec's conformance checks run:

```
dotnet run --project tools/ReconDump -- results.mld          # canonical JSON (recon-spec fixtures/README.md)
dotnet run --project tools/ReconWrite -- scenario.msgpack out.wll   # a read/write matrix scenario
python ../recon-spec/tools/check.py dotnet tools/ReconDump/bin/Release/net8.0/ReconDump.dll
```

`recon-dump FILE` prints the file's canonical JSON (exit 1 if it cannot be read; a truncated wall
is printed with a warning). `recon-write SCENARIO OUT` writes a scenario of recon-spec's
read/write matrix as a wall (`OUT` ending in `.wll`) or a gzip meld; it supports every scenario
type, float 32 included.

## Building

Needs the .NET 10 SDK (it builds the `netstandard2.0` library, the `net8.0` tools and the
`net8.0`/`net10.0` tests; on Windows also the `net48` tests).

```
dotnet build
dotnet test
dotnet pack src/ReconFormat/ReconFormat.csproj -c Release -o artifacts
```

## Licence

MIT, Copyright (c) 2026 CAE Tech Limited. See [LICENSE](LICENSE). The library has no runtime
dependencies.

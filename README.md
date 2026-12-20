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

Status: in development. Reading is complete: msgpack, sources, transforms, and the wall and meld
readers, checked against recon-spec's conformance fixtures. The writers follow. The format is specified in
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

## Building

Needs the .NET 10 SDK (it builds the `netstandard2.0` library and the `net8.0`/`net10.0` tests;
on Windows also the `net48` tests).

```
dotnet build
dotnet test
dotnet pack src/ReconFormat/ReconFormat.csproj -c Release -o artifacts
```

## Licence

MIT, Copyright (c) 2026 CAE Tech Limited. See [LICENSE](LICENSE). The library has no runtime
dependencies.

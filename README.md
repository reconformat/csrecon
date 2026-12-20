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
  requests, so only the parts of a meld that are asked for are fetched.

Status: in development. This is the project scaffold; the msgpack layer, sources, readers and
writers follow. The format is specified in
[recon-spec](https://github.com/reconformat/recon-spec) (`SPEC.md` and the normative
`CLARIFICATIONS.md`); sibling implementations are
[pyrecon](https://github.com/reconformat/pyrecon), [jrecon](https://github.com/reconformat/jrecon),
[crecon](https://github.com/reconformat/crecon), [tsrecon](https://github.com/reconformat/tsrecon),
[mrecon](https://github.com/reconformat/mrecon) and
[ReconFormat.jl](https://github.com/reconformat/ReconFormat.jl).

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

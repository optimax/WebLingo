# WebLingo.Embed

Managed, AnyCPU embeddable MaxLingo/WebLingo scripting engine for .NET 10 (`net10.0`), exposing `MaxLingoEngine`, `MaxLingoCallContext`, `MaxLingoFunction`, `MaxLingoValue`, `MaxLingoResult`, and `MaxLingoDiagnostic` from a single NuGet package with zero native binaries and zero third-party NuGet dependencies.

## License and Third-Party Notices

- **Package:** `WebLingo.Embed`
- **License:** MIT (`LICENSE` is included in this package)
- **Copyright:** `Copyright (c) 2026 The WebLingo Authors`
- **Third-party package dependencies:** None. Every assembly bundled in `lib/net10.0/` is part of the WebLingo repository (MIT) and depends only on the .NET 10 framework (`Microsoft.NETCore.App`).

## Bundled Assemblies (`lib/net10.0/`)

All 19 managed AnyCPU assemblies required at compile time and run time are bundled inside this package so consumers restore and build without referencing WebLingo's source tree:

- `WebLingo.Embed.dll` (embedding facade: `MaxLingoEngine`, `MaxLingoCallContext`, `MaxLingoFunction`, `MaxLingoValue`, `MaxLingoResult`, `MaxLingoDiagnostic`)
- `WebLingo.Core.dll`, `WebLingo.Language.dll`, `WebLingo.Bytecode.dll`, `WebLingo.Compiler.dll`, `WebLingo.Runtime.dll`, `WebLingo.VM.dll`
- `WebLingo.Platform.Abstractions.dll`, `WebLingo.Platform.DotNet.dll`
- `WebLingo.StdLib.dll`, `WebLingo.StdLib.Console.dll`, `WebLingo.StdLib.Math.dll`, `WebLingo.StdLib.Path.dll`, `WebLingo.StdLib.Csv.dll`, `WebLingo.StdLib.Random.dll`, `WebLingo.StdLib.Url.dll`, `WebLingo.StdLib.Compression.dll`, `WebLingo.StdLib.Crypto.dll`, `WebLingo.StdLib.Tasks.dll`

## Sandboxed Capabilities

By default, scripts have access to WebLingo's built-in language types and 10 pure/sandboxed standard modules (`std:system`, `std:console`, `std:math`, `std:path`, `std:csv`, `std:random`, `std:url`, `std:compression`, `std:crypto`, `std:tasks`) with no disk, network, process, environment, or COM access. Hosts expose application APIs via `RegisterFunction`, `RegisterModule`, `SetParam`, and `OutputCallback`, and bound execution with `MaxInstructions`, `MaxCallDepth`, `MaxHeapUnits`, `TimeoutMilliseconds`, and `Cancel()`.

## Quick Start

```csharp
using WebLingo.Embed;

var engine = new MaxLingoEngine
{
    MaxInstructions = 1_000_000,
    TimeoutMilliseconds = 5_000
};
engine.RegisterFunction("host_greet", 1, call =>
    call.ReturnString("Hello, " + call.GetArgString(0) + "!"));

var result = engine.Run("""
    import { writeLn } from "std:console";
    writeLn(host_greet("MaxLingo"));
    """);
```

# MaxLingo Native Embedding Library

This archive contains the self-contained native C-ABI embedding library for **MaxLingo / WebLingo**, compiled directly to native machine code with the Native C# compiler (`ncs --target dll`) with **no .NET runtime required**, together with its C header and Delphi 13 wrapper:

- `maxlingo.dll` (Windows `x64`, `x86`, `arm64`), `libmaxlingo.so` (Linux `x64`, `arm64`), or `libmaxlingo.dylib` (macOS `arm64`, `x64`).
- `Bindings/C/maxlingo.h` — v2 `cdecl` UTF-8 C ABI header (`MAXLINGO_ABI_VERSION = 2`).
- `Bindings/Delphi/MaxLingo.pas` — Delphi 13 Win32/Win64 dynamic loader and wrapper (`TMaxLingoLibrary`, `TMaxLingoEngine`, `TMaxLingoFunction`, `TMaxLingoValue`, `TMaxLingoCall`, `TMaxLingoResult`).
- `LICENSE` and `THIRD_PARTY_NOTICES.md`.

## Sandboxed Capabilities

The embedded engine includes the full WebLingo/MaxLingo compiler, WLBC bytecode serializer, register VM, built-in types, and 10 statically registered sandboxed standard modules (`std:system`, `std:console`, `std:math`, `std:path`, `std:csv`, `std:random`, `std:url`, `std:compression`, `std:crypto`, `std:tasks`), with zero filesystem, network, process, or COM access by default. Host applications extend it with parameters (`maxlingo_engine_set_param`), `cdecl` host callbacks (`maxlingo_engine_register_function`), and virtual modules (`maxlingo_engine_register_module`).

## Managed .NET Alternative

Managed `.NET 10` hosts can instead reference the AnyCPU `WebLingo.Embed` NuGet package (built via `WebLingo/pack-embed.ps1`), which exposes the identical engine in-process with zero third-party NuGet dependencies.

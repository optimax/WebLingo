# MaxLingo Embedding C ABI (v1)

**Date:** 2026-12-13
**Status:** Approved direction (owner's answer A1 (b), 13 December 2026: thin Delphi wrapper over a C-ABI `maxlingo.dll` built from the single C# engine via .NET 10 NativeAOT for Win32 and Win64)

------

## 1. Overview

`maxlingo.dll` exposes the single C# WebLingo/MaxLingo compiler, WLBC bytecode serializer, runtime, register VM, and sandboxed standard modules to native hosts written in Delphi (32-bit and 64-bit), C, C++, or any language that speaks the C ABI. Built with .NET 10 NativeAOT (`PublishAot=true`, `NativeLib=Shared`), the DLL requires no installed .NET runtime on the host machine and supports both `win-x86` (32-bit MarkPad) and `win-x64` (64-bit MarkPad), as well as Linux and macOS shared libraries.

- **Calling convention:** `cdecl` on all platforms (no Win32 `stdcall` `@N` name decoration).
- **Strings:** UTF-8 everywhere (`const char*`). Input string parameters accept a `byte_len` parameter; pass `-1` for NUL-terminated UTF-8 strings or an explicit non-negative byte length (allowing embedded NULs or non-terminated slices).
- **Ownership:** Every string or byte buffer pointer returned from a `maxlingo_result*` or `maxlingo_call*` handle is owned by that handle and stays valid until the handle is destroyed (or until the host callback returns, for `maxlingo_call*`). Callers never free returned string pointers separately.
- **Exception safety:** No managed exception ever crosses the C ABI boundary; every error is captured as a structured `maxlingo_result*` or return status code.
- **Compiler stack:** Every compile/check/run call executes on a dedicated 16 MB compiler stack thread (`WebLingoParser.CompilerStackSize`) so deep recursion never overflows a 1 MB Windows GUI thread stack.

------

## 2. Handles and Status Codes

| Type / Constant | Meaning |
|---|---|
| `maxlingo_engine*` | Opaque engine configuration and host-binding handle (create with `maxlingo_engine_create`, free with `maxlingo_engine_destroy`). |
| `maxlingo_result*` | Opaque outcome of `check`, `run`, `compile`, or `run_bytecode` (free with `maxlingo_result_destroy`). |
| `maxlingo_call*` | Opaque invocation context passed into a registered host callback (valid only for the duration of the callback). |
| `MAXLINGO_ABI_VERSION` (`1`) | Returned by `maxlingo_abi_version()`. Hosts check this right after loading the library. |
| `MAXLINGO_STATUS_OK` (`0`) | Operation succeeded. |
| `MAXLINGO_STATUS_COMPILE_ERROR` (`1`) | Lexer, parser, binder, or bytecode verification error. |
| `MAXLINGO_STATUS_RUNTIME_ERROR` (`2`) | Unhandled runtime error or thrown script exception. |
| `MAXLINGO_STATUS_BUDGET_EXCEEDED` (`3`) | Instruction, call-depth, or heap budget exceeded (`WL3003`). |
| `MAXLINGO_STATUS_CANCELLED` (`4`) | Cancelled via `maxlingo_engine_cancel` or wall-clock timeout. |
| `MAXLINGO_STATUS_INVALID_ARGUMENT` (`5`) | Invalid handle, null required pointer, or invalid ABI argument. |

### Value Kinds (`maxlingo_value_kind`)

| Value | Constant | Meaning |
|---|---|---|
| `0` | `MAXLINGO_KIND_NULL` | `null` |
| `1` | `MAXLINGO_KIND_BOOL` | Boolean (`0` or `1`) |
| `2` | `MAXLINGO_KIND_INT64` | 64-bit signed integer |
| `3` | `MAXLINGO_KIND_DOUBLE` | IEEE-754 binary64 floating-point number |
| `4` | `MAXLINGO_KIND_STRING` | UTF-8 string |
| `5` | `MAXLINGO_KIND_ARRAY` | WebLingo array (readable via `maxlingo_call_arg_json`) |
| `6` | `MAXLINGO_KIND_MAP` | WebLingo map (readable via `maxlingo_call_arg_json`) |
| `7` | `MAXLINGO_KIND_OTHER` | Any other runtime value (object, set, date, decimal, bytes, etc.; formatted string via `arg_string` or JSON via `arg_json`) |
| `8` | `MAXLINGO_KIND_FUNCTION` | Callable script function, closure, bound method, or built-in (managed hosts retain via `MaxLingoCallContext.GetArgFunction` and invoke via `MaxLingoEngine.Call`) |

------

## 3. Built-In Sandboxed Modules and Host Extensions

Because NativeAOT does not dynamically load external .NET assemblies at run time, `maxlingo.dll` statically registers WebLingo's safe, non-web standard modules in-process with zero disk, network, process, or COM capabilities by default:

- `std:system` (implicit `delay`), `std:console` (`write`, `writeLn`, `writeError`, `writeErrorLn` routed to the engine's captured output / streaming callback), `std:math`, `std:path`, `std:csv`, `std:random`, `std:url`, `std:compression`, `std:crypto`, and `std:tasks`.
- Built-in language classes (`String`, `Array`, `Map`, `Set`, `Json`, `DateTime`, `Regex`, `Bytes`, `BytesBuilder`, `Decimal`, `Error`, `Iterator`) are always available.

Hosts extend the scripting environment in three ways:

1. **Parameters (`maxlingo_engine_set_param`):** Supplies string values for top-level `param name;` declarations in scripts.
2. **Host functions (`maxlingo_engine_register_function`):** Registers C/Delphi callbacks exposed directly as global built-ins with fixed arity. Callbacks inspect arguments as primitives, UTF-8 strings, or JSON, return primitives, UTF-8 strings, or JSON (parsed into native WebLingo arrays/maps/values), or raise catchable WebLingo `Error` exceptions via `maxlingo_call_set_error`.
3. **Virtual modules (`maxlingo_engine_register_module`):** Registers in-memory WebLingo source under any module name (for example `markpad:editor`), letting the host expose ergonomic classes and methods on top of registered host functions so scripts can write `import { editor } from "markpad:editor";`.

------

## 4. Building and Testing

- **C# library & tests:** `WebLingo/src/WebLingo.Embed` and `WebLingo/tests/WebLingo.Embed.Tests` are part of `WebLingo/WebLingo.slnx` and build/test normally on Windows, Linux, and macOS without requiring C++ linkers.
- **NativeAOT DLL build (Windows Win32 + Win64):** run `WebLingo\build-embed.bat` (from any directory or by double-clicking it). Outputs `WebLingo/publish/embed/win-x64/maxlingo.dll` and `WebLingo/publish/embed/win-x86/maxlingo.dll` alongside `maxlingo.h` and `MaxLingo.pas`.

- **Delphi 13 wrapper and tests:** `Bindings/Delphi/MaxLingo.pas` dynamically loads `maxlingo.dll` and exposes `TMaxLingoLibrary`, `TMaxLingoEngine`, `TMaxLingoCall`, and `TMaxLingoResult` with Delphi anonymous-method callbacks. `Bindings/Delphi/Tests/MaxLingoTest.dpr` compiles with both `dcc32` (Win32) and `dcc64` (Win64) and verifies every ABI surface end to end against the matching 32-bit and 64-bit `maxlingo.dll`.
- **Managed .NET 10 NuGet package (`WebLingo.Embed`):** Managed .NET hosts (both 32-bit and 64-bit processes) can consume `WebLingo.Embed` as a single self-contained AnyCPU `net10.0` NuGet package bundling all 19 `WebLingo.*` assemblies under the MIT license with zero third-party NuGet dependencies (only `.NET 10` / `Microsoft.NETCore.App`). Raise `<PackageVersion>` in `WebLingo/src/WebLingo.Embed/WebLingo.Embed.csproj`, commit, and run `WebLingo\pack-embed.bat` (from any directory or by double-clicking it). It writes `WebLingo.Embed.<PackageVersion>.nupkg` into `WebLingo/packages/` and copies it into any sibling client repository's `LocalPackages` folder (pass `-CopyOnly` to distribute an already-packed version without repacking, `-NoCopy` to skip client copying, or `-Clients <paths>` for explicit targets). `pack-embed.ps1` refuses uncommitted source changes and refuses to pack an existing version twice.

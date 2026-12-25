# MaxLingo Embedding C ABI (v2)

**Date:** 2026-12-13 (updated 2026-12-25)
**Status:** Approved direction (owner's answer A1 (b), 13 December 2026: thin Delphi wrapper over a C-ABI `maxlingo.dll`; updated 18 December 2026, A1 (a) & A2 (a) on `Native Compilation for All Targets`: compiled directly with `ncs --target dll` across all 7 native targets with zero `.NET` dependency, while retaining managed `WebLingo.Embed` NuGet for `.NET 10` hosts; updated 25 December 2026, ABI v2 adding retained script functions, argument builder, and result return-value inspection in the native C ABI and Delphi wrapper)

------

## 1. Overview

`maxlingo` exposes the single C# WebLingo/MaxLingo compiler, WLBC bytecode serializer, runtime, register VM, and sandboxed standard modules to native hosts written in Delphi (32-bit and 64-bit), C, C++, Python, or any language that speaks the C ABI. Compiled directly with `ncs --target dll` (joining `NativeCore` in-process with zero `.NET` runtime dependency), the shared library supports all 7 concrete native targets: Windows (`win-x64`, `win-x86`, `win-arm64` -> `maxlingo.dll`), Linux (`linux-x64`, `linux-arm64` -> `libmaxlingo.so`), and macOS (`macos-arm64`, `macos-x64` -> `libmaxlingo.dylib`). Managed `.NET 10` hosts continue to consume the same engine as the AnyCPU `WebLingo.Embed` NuGet package.

- **Calling convention:** `cdecl` on all platforms (no Win32 `stdcall` `@N` name decoration).
- **Strings:** UTF-8 everywhere (`const char*`). Input string parameters accept a `byte_len` parameter; pass `-1` for NUL-terminated UTF-8 strings or an explicit non-negative byte length (allowing embedded NULs or non-terminated slices).
- **Ownership:** Every string or byte buffer pointer returned from a `maxlingo_result*` or `maxlingo_call*` handle is owned by that handle and stays valid until the handle is destroyed (or until the host callback returns, for `maxlingo_call*`). Callers never free returned string pointers separately.
- **Exception safety:** No managed exception ever crosses the C ABI boundary; every error is captured as a structured `maxlingo_result*` or return status code.
- **Compiler stack:** Every compile/check/run call executes on a dedicated 16 MB compiler stack thread (`WebLingoParser.CompilerStackSize`) so deep recursion never overflows a 1 MB Windows GUI thread stack.

------

## 2. Handles and Status Codes

| Type / Constant | Meaning |
|---|---|
| `maxlingo_engine*` | Opaque engine configuration and host-binding handle (create with `maxlingo_engine_create`, free with `maxlingo_engine_destroy`, which also disposes all live retained sessions). |
| `maxlingo_result*` | Opaque outcome of `check`, `run`, `compile`, `run_bytecode`, or `engine_call` (free with `maxlingo_result_destroy`). |
| `maxlingo_call*` | Opaque invocation context passed into a registered host callback (valid only for the duration of the callback). |
| `maxlingo_function*` | Opaque handle to a retained script function, closure, bound method, or callable (obtained via `maxlingo_call_arg_function`, invoked via `maxlingo_engine_call`, returned to scripts via `maxlingo_call_return_function`, compared via `maxlingo_function_equals`, checked via `maxlingo_function_is_released`, and freed via `maxlingo_function_release`). Keeps its originating run's heap and captured globals alive until every retained handle from that run is released or the engine is destroyed. |
| `maxlingo_args*` | Opaque mutable argument list passed to `maxlingo_engine_call` (`maxlingo_args_create`, `maxlingo_args_clear`, `maxlingo_args_push_*`, `maxlingo_args_destroy`; `NULL` may be passed for zero arguments). |
| `MAXLINGO_ABI_VERSION` (`2`) | Returned by `maxlingo_abi_version()`. Hosts check this right after loading the library. |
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
| `8` | `MAXLINGO_KIND_FUNCTION` | Callable script function, closure, bound method, or built-in (retain via `maxlingo_call_arg_function` / `MaxLingoCallContext.GetArgFunction` and invoke via `maxlingo_engine_call` / `MaxLingoEngine.Call`) |

### Retained Functions and Return Values (ABI v2)

ABI v2 keeps every v1 export intact and adds 22 `cdecl` exports for retained script callbacks matching `WebLingo.Embed`:

- **Retain & return in host callbacks:** `maxlingo_call_arg_function(call, index)` retains a callable argument as a `maxlingo_function*` (or `NULL` if out of range or not callable); `maxlingo_call_return_function(call, fn)` returns a retained function back to the calling script (`NULL` returns `null`).
- **Lifecycle & identity:** `maxlingo_function_release(fn)` releases the handle (and frees the run's VM session once no handles from that run remain); `maxlingo_function_is_released(fn)` reports whether the handle or its engine/session has been released; `maxlingo_function_equals(a, b)` checks value identity within the same session. Destroying an engine (`maxlingo_engine_destroy`) immediately disposes all live sessions; callers still release each `maxlingo_function*` handle once to free the handle wrapper.
- **Arguments & invocation:** `maxlingo_args_create`, `maxlingo_args_destroy`, `maxlingo_args_clear`, and `maxlingo_args_push_{null,bool,int64,double,string,json,function}` build argument lists (strings and JSON are copied on push). `maxlingo_engine_call(engine, fn, name_utf8, args)` invokes `fn` (with `args = NULL` for zero arguments) either between runs or re-entrantly from inside a host callback, enforcing the engine's current budgets, timeout, run-scoped `maxlingo_engine_cancel`, host callbacks, and output callback.
- **Result return value:** `maxlingo_result_return_kind`, `maxlingo_result_return_bool`, `maxlingo_result_return_int64`, `maxlingo_result_return_double`, `maxlingo_result_return_string`, and `maxlingo_result_return_json` expose the value returned by `maxlingo_engine_call` with handle-owned UTF-8 buffers.

------

## 3. Built-In Sandboxed Modules and Host Extensions

Because the embedded library does not dynamically load external modules at run time, `maxlingo` statically registers WebLingo's safe, non-web standard modules in-process with zero disk, network, process, or COM capabilities by default:

- `std:system` (implicit `delay`), `std:console` (`write`, `writeLn`, `writeError`, `writeErrorLn` routed to the engine's captured output / streaming callback), `std:math`, `std:path`, `std:csv`, `std:random`, `std:url`, `std:compression`, `std:crypto`, and `std:tasks`.
- Built-in language classes (`String`, `Array`, `Map`, `Set`, `Json`, `DateTime`, `Regex`, `Bytes`, `BytesBuilder`, `Decimal`, `Error`, `Iterator`) are always available.

Hosts extend the scripting environment in three ways:

1. **Parameters (`maxlingo_engine_set_param`):** Supplies string values for top-level `param name;` declarations in scripts.
2. **Host functions (`maxlingo_engine_register_function`):** Registers C/Delphi callbacks exposed directly as global built-ins with fixed arity. Callbacks inspect arguments as primitives, UTF-8 strings, or JSON, return primitives, UTF-8 strings, or JSON (parsed into native WebLingo arrays/maps/values), or raise catchable WebLingo `Error` exceptions via `maxlingo_call_set_error`.
3. **Virtual modules (`maxlingo_engine_register_module`):** Registers in-memory WebLingo source under any module name (for example `markpad:editor`), letting the host expose ergonomic classes and methods on top of registered host functions so scripts can write `import { editor } from "markpad:editor";`.

------

## 4. Building and Testing

- **C# library & tests:** `WebLingo/src/WebLingo.Embed` and `WebLingo/tests/WebLingo.Embed.Tests` are part of `WebLingo/WebLingo.slnx` and build/test normally on Windows, Linux, and macOS without requiring C++ linkers.
- **Native C-ABI shared library build (`ncs --target dll`, all 7 targets):** run `WebLingo\build-embed.bat` (from any directory or by double-clicking it; pass `-Targets all|windows|linux|macos|win-x64|win-x86|win-arm64|linux-x64|linux-arm64|macos-arm64|macos-x64`). Outputs `WebLingo/publish/embed/<target>/maxlingo.dll` (Windows), `libmaxlingo.so` (Linux), or `libmaxlingo.dylib` (macOS) alongside `maxlingo.h` and `MaxLingo.pas`, with zero `.NET` runtime dependency. Distribution archives (`MaxLingo-<ver>-<target>-native.zip` / `maxlingo-<ver>-<target>-native.tar.gz`) are produced by `Installers\Windows\package-native.bat`.

- **Delphi 13 wrapper and tests:** `Bindings/Delphi/MaxLingo.pas` dynamically loads `maxlingo.dll` and exposes `TMaxLingoLibrary`, `TMaxLingoEngine`, `TMaxLingoFunction`, `TMaxLingoValue`, `TMaxLingoCall`, and `TMaxLingoResult` with Delphi anonymous-method callbacks. `Bindings/Delphi/Tests/MaxLingoTest.dpr` compiles with both `dcc32` (Win32) and `dcc64` (Win64) and verifies every ABI surface end to end against the matching 32-bit and 64-bit `maxlingo.dll`.
- **Managed .NET 10 NuGet package (`WebLingo.Embed`):** Managed .NET hosts (both 32-bit and 64-bit processes) can consume `WebLingo.Embed` as a single self-contained AnyCPU `net10.0` NuGet package bundling all 19 `WebLingo.*` assemblies under the MIT license with zero third-party NuGet dependencies (only `.NET 10` / `Microsoft.NETCore.App`). Raise `<PackageVersion>` in `WebLingo/src/WebLingo.Embed/WebLingo.Embed.csproj`, commit, and run `WebLingo\pack-embed.bat` (from any directory or by double-clicking it). It writes `WebLingo.Embed.<PackageVersion>.nupkg` into `WebLingo/packages/` and copies it into any sibling client repository's `LocalPackages` folder (pass `-CopyOnly` to distribute an already-packed version without repacking, `-NoCopy` to skip client copying, or `-Clients <paths>` for explicit targets). `pack-embed.ps1` refuses uncommitted source changes and refuses to pack an existing version twice.

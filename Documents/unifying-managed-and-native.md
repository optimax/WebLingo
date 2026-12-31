# Unifying Managed and Native WebLingo

**Date:** 2026-12-05
**Status:** Approved direction (single repository, dual CLR + Native C# delivery with full functional parity on supported targets)

------

## 1. Goal

Deliver both **managed WebLingo** (.NET 10 / CLR) and **native WebLingo** (compiled with the self-hosted Native C# compiler `ncs`, with zero CLR, GC, or JIT dependency) from the **exact same C# source tree** in the `WebLingo` repository, with full functional parity across `weblingo`, `weblingow`, `wasp`, WASP templates, standalone HTTP, FastCGI, IIS out-of-process hosting, the DAP debugger, all standard library modules (`std:*`), Windows COM (`windows:com`), and all four database providers (`sqlite`, `postgresql`, `mysql`, `sqlserver`).

Linux and macOS native builds remain deferred until `ncs` supports those targets; managed Linux and macOS builds and CI continue working uninterrupted throughout unification.

------

## 2. Starting Point and Architectural Seams

The experimental `WebLingo.Native` port already proved that almost the entire codebase compiles cleanly under both .NET 10 (`dotnet`) and `ncs` (`-d NATIVE_CSHARP`), requiring only 14 `#if NATIVE_CSHARP` / `#if !NATIVE_CSHARP` directives across 6 files. Unifying it back into `WebLingo` eliminates dual-repository drift while preserving WebLingo's specification, manuals, examples, editor extensions, multi-platform managed installers, and GitHub CI.

The unified repository keeps four deliberate, minimal boundaries between CLR and native builds:

| Area | Managed (.NET 10 / CLR) | Native (`ncs`, `-d NATIVE_CSHARP`) |
|---|---|---|
| Explicit object lifetime (`.Free()`, `FreeAndNil`) | Zero-overhead MIT no-op shim in `WebLingo.Core/NativeLifetimeShim.cs` (`#if !NATIVE_CSHARP`), keeping standalone `.NET` and Linux/macOS CI completely independent of `DevTools` | Lowered directly by `ncs` to deterministic `Free` operations |
| Threaded VM dispatch (`Perf 10`) | Standard register VM loop in `WebLingoVirtualMachine.cs` (retains `Perf 1–9` gains: direct `WebLingoValue[]` array storage, superinstructions, fast constant remainder, object pools) | Adds `WebLingoVirtualMachine.Threaded.cs` (`#if NATIVE_CSHARP`) with `preserve_none` / `musttail` tail-call dispatch |
| Standard and Windows module loading | Managed assembly loading via `WebLingoNativeModuleLoader` (`#if !NATIVE_CSHARP`) | Native DLL loading via `LoadLibraryW` / `GetProcAddress` calling `weblingo_native_module` (`NativeModuleEntry.cs`, guarded by `#if NATIVE_CSHARP`) |
| Platform, HTTP client, processes | `WebLingo.Platform.DotNet` uses `SocketsHttpHandler` / `HttpClient` and `UnixProcessCapture` on Linux/macOS (`#if !NATIVE_CSHARP`) | Same `WebLingo.Platform.DotNet` uses its built-in HTTP/1.1 client over `TcpClient`/`SslStream` (`#if NATIVE_CSHARP`) and `WindowsProcessCapture` |
| Database providers (`std:db`) | `WebLingo.Data.DotNet` (ADO.NET providers: SQLite, SQL Server, MySQL, PostgreSQL) | `WebLingo.Data.Native` (MIT native implementations: `NativeSqlite` over `e_sqlite3.dll`, plus pure Native C# wire-protocol clients `NativePostgreSql`, `NativeMySql`, and `NativeSqlServer` over `TcpClient`/`SslStream`) |
| Web hosting (`wasp`) | Standalone HTTP, FastCGI, and ASP.NET Core / IIS (`WebLingo.Hosting.AspNetCore`, `--host aspnetcore`) | Standalone HTTP, FastCGI, and IIS out-of-process hosting via `AspNetCoreModuleV2` (`ASPNETCORE_PORT` + `MS-ASPNETCORE-TOKEN`) with zero ASP.NET Core dependency |

### Invariants Preserved

- **Portable core rules (`WebLingo.Architecture.Tests`):** `PortabilityTests`, `DependencyTests`, and `ThirdPartyNoticesTests` remain green on every commit. Every `[UnmanagedCallersOnly]` module entry point and unsafe threaded dispatch file is guarded with `#if NATIVE_CSHARP` so portable CLR assemblies stay free of P/Invoke, forbidden namespaces, and extra references.
- **Public MIT hygiene:** No private paths, machine names, or hardcoded local compiler locations appear in committed files. `build-native.ps1` discovers `ncs.exe` via `-NcsPath`, `$env:NCS_EXE`, `PATH`, or a relative sibling `../DevTools/artifacts/ncp-dist/bin/ncs.exe`.
- **Self-hosted native compiler:** Native builds are verified with the self-hosted native `ncs.exe` distribution (`DevTools` treated as frozen unless a genuine compiler blocker is discovered).
- **Zero extra native database libraries beyond SQLite:** Pure Native C# wire-protocol drivers for PostgreSQL (v3), MySQL (v10 / prepared protocol), and SQL Server (TDS 7.4) avoid GPL/LGPL or proprietary client binaries, keep `WebLingo` 100% MIT, and will automatically carry over to Linux and macOS once `ncs` supports those targets.

------

## 3. Feature Parity Matrix

| Capability | Managed (.NET 10) | Native (`ncs`, Windows x64) | Target Part |
|---|---|---|---|
| `weblingo` CLI (`run`, `check`, `compile`, `disasm`, `test`, `--version`, `--debug-adapter`) | Yes | Yes | Parts 1–2 |
| `weblingow` windowed GUI runner | Yes | Yes | Parts 1–2 |
| `wasp` CLI (`run`, `check`, `serve`, `fastcgi`, `sessions`, `--version`, `--debug-adapter`) | Yes | Yes | Parts 1–2 |
| All 21 `std:*` modules + `windows:com` | Yes | Yes | Parts 1–2 |
| WASP templates (includes, layouts, components, context-aware escaping, hot reload) | Yes | Yes | Parts 1–2 |
| Standalone HTTP/1.1 host + FastCGI host (TCP + named pipes) + DAP debugger | Yes | Yes | Parts 1–2 |
| `std:db` SQLite (`sqlite:`) + `wasp sessions create` | Yes | Yes | Part 2 |
| `std:db` PostgreSQL (`postgresql:`) + pool gate + TLS + transactions + sessions | Yes | Planned (pure wire v3) | Part 3 |
| `std:db` MySQL (`mysql:`) + pool gate + TLS + transactions + sessions | Yes | Planned (pure wire v10) | Part 4 |
| `std:db` SQL Server (`sqlserver:`) + pool gate + TLS + SQL/SSPI auth + transactions + sessions | Yes | Planned (pure TDS 7.4) | Part 5 |
| IIS hosting (`web.config` + `AspNetCoreModuleV2` out-of-process) | Yes (ASP.NET Core + standalone) | Planned (standalone under ANCM) | Part 6 |
| Windows x64 distribution packages (`Installers/Windows`, `Install/Uninstall WebLingo.bat`, VSIX) | Yes | Planned (native x64 zip + smoke tests) | Part 7 |
| Linux & macOS native packages | Yes (CLR) | Deferred until `ncs` supports Linux/macOS | Part 8 (`[DEFER]`) |

------

## 4. Phased Delivery Plan

### Part 1 — Dual-Build Core, Runtime, VM, and Standard Library Modules

Add `WebLingo.Core/NativeLifetimeShim.cs` (`#if !NATIVE_CSHARP`), enable `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `Directory.Build.props`, and port the explicit lifetime management, `Perf 1–10` VM/heap optimizations (`WebLingoHeap.cs`, `WebLingoVirtualMachine.cs`, `WebLingoVirtualMachine.Threaded.cs`), and `#if NATIVE_CSHARP`-guarded `WebLingoNativeModuleEntry.cs` + 22 `NativeModuleEntry.cs` shims into `WebLingo.Bytecode`, `WebLingo.Runtime`, `WebLingo.VM`, `WebLingo.StdLib*`, and `WebLingo.Windows.Com`. Verify full Release build (`0 warnings / 0 errors`) and `WebLingo.Architecture.Tests` (`PortabilityTests`, `DependencyTests`, `ThirdPartyNoticesTests`) plus core/VM/runtime test suites.

### Part 2 — Unified Platform, Hosting, CLI, WASP, Native Build Script, and Native Test Suite

Merge `WebLingo.Platform.Native` into `WebLingo.Platform.DotNet` (keeping `UnixProcessCapture.cs` and `SocketsHttpHandler` under `#if !NATIVE_CSHARP` so Linux/macOS CLR builds remain intact) and merge `WebLingo.Hosting.Native` into `WebLingo.Hosting.DotNet`. Unify `WebLingo.Hosting.Abstractions`, `WebLingo.Hosting`, `WebLingo.Hosting.Standalone`, `WebLingo.Hosting.FastCgi`, `WebLingo.Cli`, and `WebLingo.Wasp.Cli` (keeping `WebLingo.Hosting.AspNetCore` and `--host aspnetcore` cleanly under `#if !NATIVE_CSHARP`). Add `WebLingo.Data.Native` (`NativeDatabases.cs` + `NativeSqlite.cs`) to `WebLingo.slnx`, add portable `WebLingo/build-native.ps1`, `WebLingo/package-native.ps1`, and `WebLingo/tests/WebLingo.Native.Tests`, build all 27 native binaries with self-hosted `ncs.exe`, and pass the entire CLR + native test suite.

### Part 3 — Native PostgreSQL Wire-Protocol Driver (`postgresql:`)

Implement `NativePostgreSql.cs` in `WebLingo.Data.Native` speaking PostgreSQL wire protocol v3.0 over `TcpClient` / `SslStream`: connection string parsing (`Host`, `Port`, `Database`, `Username`/`User ID`, `Password`, `SSL Mode`, `Max Pool Size`, `Pooling`, `Timeout`), `SSLRequest` TLS upgrade, `AuthenticationOk` / `CleartextPassword` / `MD5Password` / `SASL` (`SCRAM-SHA-256`) authentication, extended query protocol (`Parse`/`Bind`/`Describe`/`Execute`/`Sync`) with `@name` to `$1` parameter translation, decoding and encoding of all WebLingo types (`null`, `bool`, `int64`, `decimal`/`NUMERIC`, `double`, `string`, `Bytes`/`BYTEA`, `DateTime` `DATE`/`TIMESTAMP`/`TIMESTAMPTZ`, `UUID`), `RETURNING`, `BEGIN ISOLATION LEVEL ...`/`COMMIT`/`ROLLBACK`, `ErrorResponse` formatting (`SQLSTATE: message\n\nPOSITION: N.`), and pooled connection reuse with `IWebLingoConnectionGate`. Verify both under CLR and natively with `weblingo.exe` / `wasp.exe` against a faithful in-process PostgreSQL wire-protocol test server (and real PostgreSQL when present).

### Part 4 — Native MySQL Wire-Protocol Driver (`mysql:`)

Implement `NativeMySql.cs` in `WebLingo.Data.Native` speaking the MySQL client/server protocol over `TcpClient` / `SslStream`: connection string parsing (`Server`/`Host`, `Port`, `Database`, `User`/`Uid`, `Password`/`Pwd`, `SslMode`, `Maximum Pool Size`/`Max Pool Size`, `Pooling`, `Connection Timeout`), `HandshakeV10`, `SSLRequest` TLS upgrade, `mysql_native_password` and `caching_sha2_password` authentication, `COM_QUERY` and prepared statements (`COM_STMT_PREPARE`/`COM_STMT_EXECUTE`/`COM_STMT_CLOSE`) with `@name` to `?` parameter translation, binary and text resultset decoding for all WebLingo types (`utf8mb4` strings, `TINYINT(1)`/`BOOLEAN`, signed/unsigned integers, `DECIMAL`, `DOUBLE`/`FLOAT`, `DATE`/`DATETIME`/`TIMESTAMP`, `BLOB`/`BINARY`), `LAST_INSERT_ID()`, `SET TRANSACTION ISOLATION LEVEL ...`/`START TRANSACTION`/`COMMIT`/`ROLLBACK`, `ERR_Packet` formatting, and pooled connection reuse with `IWebLingoConnectionGate`. Verify both under CLR and natively with `weblingo.exe` / `wasp.exe` against a faithful in-process MySQL wire-protocol test server (and real MySQL when present).

### Part 5 — Native SQL Server Wire-Protocol Driver (`sqlserver:`)

Implement `NativeSqlServer.cs` in `WebLingo.Data.Native` speaking TDS 7.4 over `TcpClient` / `SslStream`: connection string parsing (`Server`/`Data Source`, `Database`/`Initial Catalog`, `User ID`, `Password`, `Integrated Security`/`Trusted_Connection`, `Encrypt`, `TrustServerCertificate`, `Max Pool Size`, `Pooling`, `Connect Timeout`), `PRELOGIN` + TDS-framed TLS handshake, `LOGIN7` with SQL authentication and Windows SSPI Integrated Security via `secur32.dll` (`AcquireCredentialsHandleW` / `InitializeSecurityContextW`), `SQL_BATCH` (`0x01`) and `sp_executesql` RPC (`0x03`) with typed `@name` parameters, `COLMETADATA`/`ROW`/`NBCROW` decoding for `NVARCHAR`/`VARCHAR`, `INT`/`BIGINT`/`SMALLINT`/`TINYINT`, `BIT`, `DECIMAL`/`NUMERIC`, `FLOAT`/`REAL`, `DATE`/`DATETIME`/`DATETIME2`/`DATETIMEOFFSET`, `VARBINARY(MAX)`/`BINARY`, and `UNIQUEIDENTIFIER`, `OUTPUT INSERTED.*`, `DONE`/`DONEPROC`/`ERROR`/`ENVCHANGE`, transactions + isolation levels, and pooled connection reuse with `IWebLingoConnectionGate`. Verify both under CLR and natively with `weblingo.exe` / `wasp.exe` against a faithful in-process TDS 7.4 wire-protocol test server (and real SQL Server when present).

### Part 6 — Native IIS Out-of-Process Hosting (`wasp serve` under ANCM)

Extend `WebLingoHttpServer`, `WebLingoWaspStandalone`, and `WebLingoWaspCommandLine` so WebLingo's own HTTP/1.1 server runs directly under IIS's `AspNetCoreModuleV2` (`hostingModel="outofprocess"`): listen on `127.0.0.1:<ASPNETCORE_PORT>`, enforce `MS-ASPNETCORE-TOKEN` against `ASPNETCORE_TOKEN` (`400 Bad Request` when missing or mismatched), strip `ASPNETCORE_APPL_PATH` path base when mounted under a sub-application, fall back to the working directory when `ASPNETCORE_IIS_PHYSICAL_PATH` is `/LM/W3SVC/...`, trust ANCM's `X-Forwarded-For` / `X-Forwarded-Proto` headers, honor ANCM graceful shutdown (`POST /iisintegration` / `ASPNETCORE_SHUTDOWN_PATH`), and emit `WASP serving under IIS ({environment}).`. Under `#if NATIVE_CSHARP`, `wasp serve` uses this path automatically when `UnderIis` is true; on CLR, `wasp serve --host standalone` supports it as well. Verify with end-to-end ANCM simulation tests on both CLR and native `wasp.exe`.

### Part 7 — Unified Windows Packaging, Full Parity Verification, and Handoff

Integrate native Windows x64 packaging cleanly into `Installers/Windows` (alongside the managed packages, reusing `Install WebLingo.bat`, `Uninstall WebLingo.bat`, `uninstall.ps1`, `Scripts/setup.wlg`, `Scripts/install.wlg`, `VSCode/WebLingo.vsix`, `LICENSE`, and `THIRD_PARTY_NOTICES.md`) and `WebLingo/package-native.ps1`. Run the full parity test matrix — CLR Release build + all 10 test projects, self-hosted native `ncs.exe` full build, `Examples.wlg`, `Examples.wasp`, `WebLingoForum`, standalone HTTP, FastCGI, IIS ANCM out-of-process, DAP debugger, all 4 `std:db` providers, `windows:com`, and outside-repository extracted package smoke verification — and update `implementation.md`, `HANDOFF.md`, `TO-DO.md`, and `DONE.md`.

### Part 8 (Deferred) — Native Linux and macOS Targets

Blocked until `ncs` supports Linux (`x64`/`arm64`) and macOS (`arm64`/`x64`). Once available, enable `UnixProcessCapture.cs` in native Unix builds and add native archive outputs to `Installers/Linux/package.sh` and `Installers/macOS/package.sh`.

------

## 5. All-Targets Native Compilation and MaxLingo (`ncs --target dll`)

**Approved:** 2026-12-18 (owner's answers A1 (a) and A2 (a) on `Native Compilation for All Targets`).

**Decisions recorded:**

- **All 7 concrete native targets:** Native compilation with `ncs` covers Windows (`win-x64`, `win-x86`, `win-arm64`), Linux (`linux-x64`, `linux-arm64`), and macOS (`macos-arm64`, `macos-x64`) from the single unified C# source tree.
- **MaxLingo native embedding via `ncs --target dll`:** Replace `.NET 10 NativeAOT` in `WebLingo/build-embed.ps1` with `ncs --target dll` exporting the v1 `cdecl` UTF-8 C ABI (`[UnmanagedCallersOnly]` functions in `MaxLingoExports.cs`) as `maxlingo.dll` (Windows `x64`, `x86`, `arm64`), `libmaxlingo.so` (Linux `x64`, `arm64`), and `libmaxlingo.dylib` (macOS `arm64`, `x64`) with zero `.NET` runtime dependency.
- **Retained managed `.NET 10` alternative:** Fully managed WebLingo, MaxLingo (`WebLingo.Embed` AnyCPU `net10.0` NuGet package), and WASP (including `WebLingo.Hosting.AspNetCore`) remain a supported first-class alternative for embedding into managed `.NET` projects, with the single source tree remaining dual-compilable under both `ncs` and `.NET 10`.
- **Self-hosted `ncs` discovery:** Build scripts prefer a self-hosted `ncs` that supports the requested `--platform`, falling back automatically to the sibling `DevTools` compiler build when a target (`win-x86`, `linux-x64`, `linux-arm64`) requires a newer `ncs` build than the currently installed self-hosted binary. Once self-hosted `ncs` is rebuilt and reinstalled from `688124d` or later, all 7 targets build on self-hosted `ncs` with no script changes.

### Delivery Parts

- **Part 1 — Native WebLingo and WASP for All 7 Targets:** Generalize Unix/Linux/Win32/Win-ARM64 preprocessor guards and dynamic loaders (`UNIX`, `LINUX`, `MACOS`, `WIN32`, `ARM64`, `libdl.so.2`/`libsqlite3.so.0`, `win-x86`/`win-arm64` `e_sqlite3.dll`, Win32 `stdcall` COM vtables, and 32-bit pointer safety), extend `WebLingo/build-native.ps1` to all 7 targets with platform-aware `ncs` and `linux-sysroot-*` discovery, and build and verify all 7 targets (executing `win-x64` and `win-x86` natively on Windows, binary-verifying cross targets, and verifying the 4 targets supported by the installed self-hosted `ncs`).
- **Part 2 — Native `ncs`-Built MaxLingo Embedding Library for All 7 Targets:** Make `WebLingo.Embed` (`MaxLingoEngine.cs` and `MaxLingoExports.cs`) cleanly dual-compilable under `#if NATIVE_CSHARP` and `.NET 10`, replace `.NET NativeAOT` in `WebLingo/build-embed.ps1` / `build-embed.bat` with `ncs --target dll` across all 7 targets (`maxlingo.dll`, `libmaxlingo.so`, `libmaxlingo.dylib`), verify `win-x64` and `win-x86` `maxlingo.dll` end-to-end with Delphi 13 (`dcc64` and `dcc32` `MaxLingoTest.dpr`), verify cross-target PE/ELF/Mach-O exports, verify the 4 targets supported by the installed self-hosted `ncs`, and confirm managed `WebLingo.Embed.Tests` and `pack-embed.ps1` remain green.
- **Part 3 — Native Packaging and Documentation for All 7 Targets:** Extend `Installers/Windows/package-native.ps1` (and `package-native.bat`) to support Windows (`win-x64`, `win-x86`, `win-arm64`), macOS (`macos-arm64`, `macos-x64`), Linux (`linux-x64`, `linux-arm64`, via `Installers/Linux/package-native.ps1` and `Installers/Linux/readme-native.md`), and MaxLingo native embedding archives (`maxlingo-<ver>-<platform>-native.zip` / `.tar.gz` bundling the shared library, `maxlingo.h`, `MaxLingo.pas`, and readme). Verify all generated archives and update `Documents/maxlingo-embedding-abi.md`, `Documents/maxlingo.md`, `implementation.md`, and `HANDOFF.md`.

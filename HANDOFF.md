# Native Compilation for All 7 Targets (`ncs`, Zero `.NET` NativeAOT — 2026-12-18)

**Objective achieved:** MaxLingo, WebLingo, and WASP now compile natively with `ncs` (zero `.NET` / zero NativeAOT) across all 7 concrete targets (`win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `macos-arm64`, `macos-x64`) from the single unified C# source tree, while retaining fully managed `.NET 10` builds and packages (including `WebLingo.Embed` NuGet and `WebLingo.Hosting.AspNetCore`) as a supported alternative (`Documents/unifying-managed-and-native.md`, section 5, Parts 1–3 complete).

## Completed Work

- **Part 1 (`5513d23`) — Native WebLingo & WASP for all 7 targets:** Generalized `#if MACOS` guards to `#if UNIX` / `#if MACOS` / `#if LINUX` across CLI, WASP FastCGI, `WebLingo.Data.Native`, and `WebLingo.Platform.DotNet`; added Linux `.so` module loading (`libdl`), Linux `libsqlite3.so.0` lookup, Linux `posix_spawn` (`libc` / `__errno_location` / `F_DUPFD_CLOEXEC`), Windows `win-x86`/`win-arm64` `e_sqlite3.dll` lookup, and explicit Win32 `cdecl`/`stdcall` function pointer conventions (`NativeSqlite`, `WebLingoNativeModuleLoader`, `WebLingoConsoleSession`); extended `WebLingo/build-native.ps1` and `WebLingo/build-native.sh` to all 7 concrete targets with target-aware `ncs` discovery (preferring installed self-hosted `ncs` when it supports the target, falling back cleanly to the latest sibling `DevTools` compiler build for `win-x86` and `linux-*` until self-hosted `ncs` is rebuilt from `688124d`+).
- **Part 2 (`2b177fc`) — Native `ncs --target dll` MaxLingo for all 7 targets:** Replaced `.NET 10 NativeAOT` in `WebLingo/build-embed.ps1` and `build-embed.bat` with `ncs --target dll` producing self-contained `maxlingo.dll` (Windows `x64`/`x86`/`arm64`), `libmaxlingo.so` (Linux `x64`/`arm64`), and `libmaxlingo.dylib` (macOS `arm64`/`x64`) with zero `.NET` dependency. Made `WebLingo.Embed` (`MaxLingoEngine.cs`, `MaxLingoExports.cs`) and `WebLingo.StdLib.Compression` cleanly dual-compilable under both `ncs` and `.NET 10` (`Marshal.AllocHGlobal`/`FreeHGlobal`, direct UTF-8 decoding, lazy static buffers, `#if NATIVE_CSHARP` `MaxLingoBuildInfo`, `#if !NATIVE_CSHARP` finalizer). Managed `WebLingo.Embed` AnyCPU `net10.0` NuGet packing (`WebLingo/pack-embed.ps1`) and tests remain intact.
- **Part 3 (this commit) — Native packaging & documentation for all 7 targets:** Added `Installers/Linux/package-native.ps1`, `Installers/Linux/readme-native.md`, and `Installers/MaxLingo/readme-native.md`; extended `Installers/Windows/package-native.ps1` and `package-native.bat` to package and verify all 14 native archives (7 WebLingo+WASP + 7 MaxLingo) for `win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `macos-arm64`, and `macos-x64`; updated `Documents/maxlingo-embedding-abi.md`, `Documents/maxlingo.md`, and `implementation.md`.
- **Windows WiX 5.0.2 MSIs (`win-x64` & `win-x86`):** Added `Installers/Windows/Msi/` (`WebLingo.Setup.wixproj` pinned to `WixToolset.Sdk/5.0.2` and `WixToolset.UI.wixext` `5.0.2`, `Package.wxs`, `en-us.wxl`) and `Installers/Windows/package-msi.ps1` / `package-msi.bat`. Built and verified `WebLingo-0.26-win-x64-native.msi` (`20.00 MB`, `0 warnings / 0 errors`) and `WebLingo-0.26-win-x86-native.msi` (`16.86 MB`, `0 warnings / 0 errors`) via non-interactive `msiexec /a /qn` administrative extract plus live `weblingo` (console + crypto + SQLite) and `wasp` template smoke tests; per-machine interactive GUI install was not run on the desktop.
- **Native Windows ZIP setup & uninstall fix (`Scripts/windows.wlg`, `Installers/Windows/package-native.ps1`, `Installers/Windows/uninstall.ps1`, `Installers/Windows/tests/uninstall.ps1`):** Updated `architectureOf` in `Scripts/windows.wlg` to read `<program>.deps.json` when present and otherwise fall back to reading the PE COFF machine header (`0x8664` / `0x014C` / `0xAA64`) of `<program>.exe` via `std:fs` `File.open(..., "rb")` so native builds (which have no `.deps.json`) work in `setup.wlg`, `install.wlg`, and `iis-install.wlg`. Updated `Installers/Windows/package-native.ps1` to also copy `Scripts/iis.wlg` (imported by `add-wasp-site.wlg`) and to verify `weblingo check` on all bundled scripts plus `setup.wlg` execution on extracted `win-x64` and `win-x86` zips. Updated `Installers/Windows/uninstall.ps1` so native packages bundling `wasp.exe` in their own `uninstall-files.json` check running `wasp.exe` and remove the machine `PATH` entry after deleting `wasp.exe` (with regression test in `Installers/Windows/tests/uninstall.ps1`). Repackaged and verified `WebLingo-0.26-win-x64-native.zip` (`25.07 MB`), `WebLingo-0.26-win-x86-native.zip` (`21.08 MB`), and `WebLingo-0.26-win-arm64-native.zip` (`23.18 MB`), verified `Install WebLingo.bat` (`q` cancel) on extracted `win-x64` and `win-x86` zips, verified `architectureOf` across native `win-x64`/`win-x86`/`win-arm64` and managed `.deps.json` (`11/11` on native x64, native x86, and managed Release), checked all 11 `Scripts/*.wlg`, and passed `Installers/Windows/tests/uninstall.ps1`; elevated UAC install and native ARM64 execution were not run on this x64 machine.

## Build and Verification Results (2026-12-18)

- **CLR Release build & tests:** `dotnet build WebLingo/WebLingo.slnx -c Release` (`0 warnings / 0 errors`), `WebLingo.Architecture.Tests` (`96/96`), `WebLingo.Embed.Tests` (`19/19`), `WebLingo.Native.Tests` (`76/76` against freshly built self-hosted `win-x64`), and managed `WebLingo.Embed.0.26.1.nupkg` packing passed.
- **All 7 native WebLingo+WASP builds & archives:** `win-x64` (`25.07 MB`), `win-arm64` (`23.17 MB`), `macos-arm64` (`28.92 MB`), `macos-x64` (`28.98 MB`) built with installed self-hosted `ncs`; `win-x86` (`21.07 MB`), `linux-x64` (`31.85 MB`), `linux-arm64` (`32.79 MB`) built with `ncs 688124d`. PE/ELF/Mach-O headers verified across all 7 targets; live execution verified on Windows x64, Windows x86 (WOW64, including `std:db` SQLite and `windows:com`), and Linux x64 (WSL extract + `install.sh` + `weblingo` + `wasp` + `std:db` SQLite + `std:process` + `uninstall.sh`).
- **All 7 native MaxLingo (`ncs --target dll`) libraries & archives:** `win-x64` (`maxlingo.dll` 10.58 MB / zip 2.97 MB), `win-arm64` (`10.53 MB` / zip 2.74 MB), `macos-arm64` (`10.80 MB` / tar.gz 2.77 MB), `macos-x64` (`10.97 MB` / tar.gz 2.96 MB) built with installed self-hosted `ncs`; `win-x86` (`9.10 MB` / zip 2.65 MB), `linux-x64` (`12.18 MB` / tar.gz 3.17 MB), `linux-arm64` (`12.87 MB` / tar.gz 3.06 MB) built with `ncs 688124d`. Delphi 13 `dcc64` (`12/12 PASS`) against `win-x64\maxlingo.dll`, Delphi 13 `dcc32` (`12/12 PASS`) against `win-x86\maxlingo.dll`, and live WSL `python3 ctypes` (`ABI=1`, `STATUS=0`) against extracted `linux-x64/libmaxlingo.so`.
- **Not executed on native hardware:** `win-arm64`, `linux-arm64`, `macos-arm64`, `macos-x64` (all PE/ELF/Mach-O headers, `LC_CODE_SIGNATURE`, tar permissions, and C-ABI export symbols verified on Windows). Once the installed self-hosted `ncs` is rebuilt from `688124d`+, all 7 targets build automatically on self-hosted `ncs` without script edits.

------

# MaxLingo Retained Script Callbacks & Run-Scoped Cancel (`WebLingo.Embed` 0.26.1 — 2026-12-17)

**Objective achieved:** Added retained script function handles (`MaxLingoFunction`) and host-to-script invocation (`MaxLingoEngine.Call`) backed by `WebLingoVmSession`, fixed `MaxLingoEngine.Cancel()` so cancelling a run never cancels the next run, and packed `WebLingo.Embed` `0.26.1` into `WebLingo/packages/` and `..\HtmlTools\LocalPackages`.

## Completed Work

- **Portable VM session (`WebLingo.VM`):** Added `WebLingoVmSession` and `WebLingoVirtualMachine.ExecuteSession` / `InvokeHostCallback` keeping a script execution and its `WebLingoHeap` alive while host-retained handles exist, rooting retained values in `Execution.CopyRoots`, supporting both top-level (sync and `async`) and re-entrant callback invocations (with isolated exception boundaries and array-growth repinning), and tearing down immediately when no handles are retained or when the last handle is released.
- **Embedding API (`WebLingo.Embed` `0.26.1`):** Added `MaxLingoValueKind.Function = 8` (synced in `Bindings/C/maxlingo.h`, `Bindings/Delphi/MaxLingo.pas`, and `Documents/maxlingo-embedding-abi.md`), `MaxLingoFunction : IDisposable` (explicit `Dispose()`, finalizer safety net, value-based `Equals`/`GetHashCode`), `MaxLingoValue`, `MaxLingoResult.ReturnValue`, `MaxLingoCallContext.GetArgFunction` / `ReturnFunction`, `MaxLingoEngine.Call` / `ReleaseFunction` / `Dispose`, and run-scoped `Cancel()` (active-signal tracking so cancelling a run never bleeds into subsequent runs).
- **Verification (Windows x64):** `dotnet build WebLingo/WebLingo.slnx -c Release` (`0 warnings / 0 errors`), `WebLingo.Embed.Tests` (`19/19`), `WebLingo.Architecture.Tests` (`96/96`), `WebLingo.VM.Tests` (`308/308`), `WebLingo.Embed.0.26.1.nupkg` (`567.6 KB`, 19 AnyCPU `net10.0` assemblies, MIT, 0 third-party dependencies, offline consumer test passed, copied to `..\HtmlTools\LocalPackages`), `WebLingo/build-embed.bat` (`win-x64` 5.46 MB + `win-x86` 4.75 MB, `0 warnings / 0 errors`), and Delphi 13 `dcc32`/`dcc64` (`12/12` each, `0 hints / 0 warnings / 0 errors`). Not tried locally: Linux and macOS (CI on push).

------

# MaxLingo Managed NuGet Package (`WebLingo.Embed`) (Current State — 2026-12-16)

**Objective achieved:** Packed `WebLingo.Embed` as a single self-contained managed AnyCPU `net10.0` NuGet package (`WebLingo.Embed.0.26.0.nupkg`) for managed .NET hosts such as HtmlTools, with independent pack versioning, duplicate-version refusal, client `LocalPackages` distribution (`WebLingo/pack-embed.ps1`), MIT license metadata, and zero third-party NuGet dependencies — without changing any existing WebLingo or NativeAOT `maxlingo.dll` build.

## Completed Work

- **NuGet package configuration:** Updated `WebLingo/src/WebLingo.Embed/WebLingo.Embed.csproj` (`IsPackable=true`, `PackageId=WebLingo.Embed`, independent `PackageVersion=0.26.0`, `PackageLicenseExpression=MIT`, `PackageReadmeFile=README.md`, `PrivateAssets="all"` on the 18 internal `ProjectReference`s, and `CopyProjectReferencesToPackage` bundling all 19 AnyCPU `WebLingo.*.dll` assemblies into `lib/net10.0/` plus `LICENSE` and `README.md`) and added `WebLingo/src/WebLingo.Embed/README.md`.
- **Packing & client distribution script:** Added `WebLingo/pack-embed.ps1` (refuses uncommitted edits unless `-AllowDirty`, refuses to repack an existing version in `WebLingo/packages/`, any client's `LocalPackages`, or the NuGet global cache, validates the `.nupkg` contents/metadata, copies into `-Clients` `LocalPackages` folders, and supports `-CopyOnly` for distributing an already-packed version).
- **Third-party notices for downstream consumers:** `WebLingo.Embed` `0.26.0` is under the **MIT License** (`Copyright (c) 2026 The WebLingo Authors`) and has **zero third-party NuGet dependencies** (depends only on `.NET 10` / `Microsoft.NETCore.App`), enforced by `MaxLingoEmbedTests.EmbedClosureHasZeroThirdPartyPackageDependencies`.
- **Verification (Windows x64):** `dotnet build WebLingo/WebLingo.slnx -c Release` (`0 warnings / 0 errors`), `WebLingo.Embed.Tests` (`13/13`), `WebLingo.Architecture.Tests` (`96/96`), `WebLingo/pack-embed.ps1` (`WebLingo.Embed.0.26.0.nupkg`, `560.2 KB`, 19 AnyCPU ILOnly assemblies, MIT, 0 dependencies; dirty-tree and duplicate-version refusal verified), isolated offline `LocalPackages`-only consumer restore/build/run (`x64` run + `x86` build passed), and `WebLingo/build-embed.ps1` (`win-x64` 5.43 MB + `win-x86` 4.73 MB `maxlingo.dll`, `0 warnings / 0 errors`). Not tried locally: Linux and macOS (CI on push).

------

# MaxLingo Embedding C ABI & Delphi 13 Wrapper (Current State — 2026-12-13)

**Objective achieved:** Implemented the approved C-ABI shared library (`maxlingo.dll`) and thin Delphi 13 Win32/Win64 wrapper (`Bindings/Delphi/MaxLingo.pas`) from the single C# WebLingo/MaxLingo source via .NET 10 NativeAOT (owner's answer A1 (b) on "Port MaxLingo/WebLingo to Native Pascal", 2026-12-13), ready for MarkPad integration on both 32-bit and 64-bit Windows with zero external `.NET` runtime dependency.

## Completed Work

- **Specification & decision record:** Created `Documents/maxlingo-embedding-abi.md` (v1 `cdecl` UTF-8 C ABI), recorded the 2026-12-13 approval in `Documents/maxlingo.md` (section 4, item 4), and updated `implementation.md` (sections 2 and 3).
- **C# embedding project (`WebLingo/src/WebLingo.Embed`):** Added `WebLingo.Embed.csproj` (registered in `WebLingo/WebLingo.slnx`, `IsAotCompatible=true`, `AssemblyName=maxlingo` when `NativeLib=Shared`, zero new third-party packages), `MaxLingoEngine.cs` (statically registers 10 sandboxed standard modules with zero disk/network/process/COM access, runs compiles/runs on a 16 MB compiler stack thread, supports virtual host modules, host callback functions with primitives/UTF-8/JSON and catchable WebLingo `Error` exceptions, WLBC bytecode compile/run, instruction/heap/call-depth budgets, and wall-clock timeout/cancellation), and `MaxLingoExports.cs` (43 `[UnmanagedCallersOnly]` `cdecl` exports with handle-owned UTF-8 strings and zero exceptions crossing the ABI).
- **Native bindings & build script:** Added `Bindings/C/maxlingo.h`, `Bindings/Delphi/MaxLingo.pas` (`TMaxLingoLibrary`, `TMaxLingoEngine`, `TMaxLingoCall`, `TMaxLingoResult`, `EMaxLingoHostError`, anonymous-method callbacks, dynamic `LoadLibrary`/`GetProcAddress`, safe exception catching across the C ABI), and `WebLingo/build-embed.ps1` (publishes `WebLingo/publish/embed/win-x64/maxlingo.dll` and `win-x86/maxlingo.dll` alongside `maxlingo.h` and `MaxLingo.pas`).
- **Tests:** Added `WebLingo/tests/WebLingo.Embed.Tests` (registered in `WebLingo/WebLingo.slnx`, 11 xUnit tests covering `MaxLingoEngine` and unmanaged `cdecl` function-pointer invocations of `MaxLingoExports`) and `Bindings/Delphi/Tests/MaxLingoTest.dpr` (12 end-to-end tests exercising ABI/version checks, syntax diagnostics, `std:console`/`math`/`csv`/`crypto`/`async`/`await`, params, streaming output, Delphi host callbacks with Unicode UTF-8/JSON/errors, virtual modules, WLBC bytecode round-trip, sandboxing, instruction budget, and wall-clock timeout).

## Build and Verification Results (Windows x64)

- **CLR Release build (`dotnet build WebLingo/WebLingo.slnx -c Release`):** `0 warnings / 0 errors` across all 56 projects.
- **xUnit tests:** `WebLingo.Embed.Tests` `11/11 passed`, `WebLingo.Architecture.Tests` `96/96 passed` (`0 failed`).
- **NativeAOT DLL build (`WebLingo/build-embed.ps1`):** `win-x64\maxlingo.dll` (`5.43 MB`) and `win-x86\maxlingo.dll` (`4.73 MB`), `0 warnings / 0 errors`.
- **Delphi 13 end-to-end verification:** `dcc32 -Q -B -H+ -W+` (Win32) and `dcc64 -Q -B -H+ -W+` (Win64) both compiled `MaxLingoTest.dpr` with `0 hints / 0 warnings / 0 errors` and passed `12/12` assertions against `win-x86\maxlingo.dll` and `win-x64\maxlingo.dll` respectively.
- **Not tried locally:** Linux and macOS NativeAOT shared library builds (CLR solution build/tests verified by GitHub Actions CI on push).
- **Remaining in `TO-DO.md` above `# END-OF-TO-DO`:** Only the two `[IDLE]` / `[QUESTION]` Beta Release tasks waiting on the owner to publish the GitHub draft release `v0.26`.

------

# Unified Managed and Native WebLingo (Current State — 2026-12-11)

**Objective achieved:** Managed (.NET 10 / CLR) and pure native (self-hosted `ncs`, zero CLR/GC/JIT) WebLingo + WASP now build from the exact same C# source tree in this repository with full functional parity on Windows x64, macOS arm64, and macOS x64 (`Documents/unifying-managed-and-native.md`, Parts 1–7 complete; macOS native PAL, build, and packaging added below).

## Completed Work on `main`

- **Windows-Hosted macOS Native Cross-Packaging (2026-12-11):** Added `Installers/macOS/package-native.ps1` to cross-compile and package `weblingo-<version>-osx-arm64-native.tar.gz` and `weblingo-<version>-osx-x64-native.tar.gz` from Windows using self-hosted `ncs` + `MacOSX.sdk` (pure POSIX USTAR `.tar.gz` with `0755`/`0644` `root:wheel` permissions, LF shell scripts, Mach-O architecture verification, and `LC_CODE_SIGNATURE` check on `arm64`). Added `-BuildStamp`, `--platform`-aware `ncs` discovery, and macOS `ld64.lld`/`MacOSX.sdk` fallback discovery to `WebLingo/build-native.ps1`, added `Installers/Windows/package-native.bat`, and switched `Installers/Windows/package-native.ps1` and `Installers/Windows/package.ps1` to explicit target selection (`-Targets` / `-NativeTargets`: `all`, `win-x64`, `macos`, `macos-arm64`, `macos-x64`). Built and verified all three native packages together in `Installers/` with matching build stamp `2026.12.11.122-c0ac76e`: `WebLingo-0.26-win-x64-native.zip` (`24.92 MB`, outside-repo Windows smoke verified), `weblingo-0.26-osx-arm64-native.tar.gz` (`28.77 MB`, 33 tar entries + 25 Mach-O ARM64 + `LC_CODE_SIGNATURE` verified on Windows), and `weblingo-0.26-osx-x64-native.tar.gz` (`28.79 MB`, 33 tar entries + 25 Mach-O X86_64 verified on Windows; live macOS execution of these cross-built archives not yet run).

- **macOS Native Build & Packaging (2026-12-07):** Added macOS native PAL support across `WebLingo.Cli` (`dlopen`/`dlsym` `.dylib` loader, `#if !MACOS` Win32 console guards), `WebLingo.Wasp.Cli` (`SafeSocketHandle(0)` FastCGI stdin under `#if !MACOS`), `WebLingo.Data.Native` (`libsqlite3.dylib` via `dlopen`/`dlsym`, `#if !MACOS` SSPI guard in `NativeSqlServer`), `WebLingo.Platform.DotNet` (native `TcpClient`/`SslStream` HTTP/1.1 client in `DotNetNetwork.cs`, POSIX `posix_spawn` `UnixProcessCapture` under `#if MACOS`), and `WebLingo.VM` (`EnterThreaded` `[NoInlining]` wrapper). Added `WebLingo/build-native.sh`, extended `WebLingo/build-native.ps1` with `-Platform <win-x64|macos-arm64|macos-x64>` / `-MacOsSdk` / `-OutputDir`, and added `Installers/macOS/package-native.sh` + `readme-native.md`. Built and verified on macOS 27.2.1 (Apple Silicon + Rosetta 2) with self-hosted macOS `arm64` `ncs` (`DevTools` `4ee31c93b`): `weblingo-0.26-osx-arm64-native.tar.gz` (29 MB; `package-native.sh` 100% PASS, `Examples.wlg` 23/23 applicable PASS including HTTPS TLS 1.3, `example1/index.wasp` PASS) and `weblingo-0.26-osx-x64-native.tar.gz` (29 MB; `package-native.sh` 100% PASS under Rosetta 2, `Examples.wlg` 22/23 applicable PASS — `23-network.wlg` only needs an `x86_64` `libssl.3.dylib` slice).
- **Part 1 (`709ccc1`):** Dual-build core, runtime, VM (`Perf 1–10` including `#if NATIVE_CSHARP` `preserve_none`/`musttail` threaded dispatch), zero-overhead MIT `#if !NATIVE_CSHARP` lifetime shim (`WebLingo.Core/NativeLifetimeShim.cs`), and `#if NATIVE_CSHARP`-guarded `NativeModuleEntry.cs` shims across all 21 `std:*` modules and `windows:com`.
- **Part 2 (`677b2a1`):** Unified `WebLingo.Platform.DotNet`, `WebLingo.Hosting.DotNet`, `WebLingo.Hosting*`, `WebLingo.Cli`, and `WebLingo.Wasp.Cli` (keeping `UnixProcessCapture`, `SocketsHttpHandler`, `WebLingo.Data.DotNet`, and `WebLingo.Hosting.AspNetCore` intact under `#if !NATIVE_CSHARP`); added `WebLingo.Data.Native` (`NativeDatabases` + `NativeSqlite`), portable zero-hardcoded-path `WebLingo/build-native.ps1` and `WebLingo/package-native.ps1`, and `WebLingo.Native.Tests` (with `[NativeBinariesFact]` so non-native CI skips cleanly when native binaries are absent).
- **Part 3 (`762b200`):** Pure Native C# PostgreSQL v3.0 wire-protocol driver (`WebLingo.Data.Native/NativePostgreSql.cs`) over `TcpClient`/`SslStream` (`SSLRequest` TLS, Trust/Cleartext/MD5/SCRAM-SHA-256 auth, extended query protocol with `@name` to `$1` rewriting, full OID mapping, `RETURNING`, transactions/isolation levels, `ErrorResponse` formatting, streaming cursors, pooling + `NativeConnectionGate`) and `NativePostgreSqlTests.cs` (10/10 CLR + native).
- **Part 4 (`25dc254`):** Pure Native C# MySQL v10 wire-protocol driver (`WebLingo.Data.Native/NativeMySql.cs`) over `TcpClient`/`SslStream` (`HandshakeV10`, `SSLRequest` TLS, `mysql_native_password` / `caching_sha2_password` / `AuthSwitchRequest`, `COM_QUERY` + prepared statements with `@name` to `?` rewriting, binary & text resultset decoding, `LAST_INSERT_ID()`, transactions/isolation levels, `ERR_Packet` formatting, streaming cursors, pooling + `NativeConnectionGate`) and `NativeMySqlTests.cs` (8/8 CLR + native).
- **Part 5 (`81c7e23`):** Pure Native C# SQL Server TDS 7.4 wire-protocol driver (`WebLingo.Data.Native/NativeSqlServer.cs`) over `TcpClient`/`SslStream` (`PRELOGIN` + TDS-framed TLS 1.2, `LOGIN7` SQL auth + Windows `secur32.dll` Negotiate SSPI, `SQL_BATCH` + `sp_executesql` RPC with `ALL_HEADERS` transaction descriptor propagation, `COLMETADATA`/`ROW`/`NBCROW` + PLP `MAX` decoding, `OUTPUT INSERTED.*`, transactions/isolation levels including `snapshot`, streaming cursors, pooling + `NativeConnectionGate`) and `NativeSqlServerTests.cs` (9/9 CLR + native).
- **Part 6 (`634554b`):** Native IIS out-of-process hosting (`WebLingoIisAncmOptions` + `WebLingoHttpServer` + `WebLingoWaspStandalone` + `WebLingoWaspCommandLine`) supporting `AspNetCoreModuleV2` (`ASPNETCORE_PORT`, `MS-ASPNETCORE-TOKEN`, `ASPNETCORE_APPL_PATH`, `/LM/W3SVC/...` fallback, loopback `X-Forwarded-*`, `POST /iisintegration` graceful shutdown) and `NativeIisAncmTests.cs` (6/6 CLR + native).
- **Part 7:** Unified Windows x64 native installer packaging (`Installers/Windows/package-native.ps1` + optional `-IncludeNative` in `Installers/Windows/package.ps1` + `WebLingo/package-native.ps1`).

## Build and Verification Results (Windows x64)

- **CLR Release build (`dotnet build WebLingo/WebLingo.slnx -c Release`):** `0 warnings / 0 errors` across all 54 projects.
- **Native self-hosted build (`WebLingo/build-native.ps1 -RebuildCore` with self-hosted `ncs.exe`):** all 27 native binaries built cleanly from scratch with `0 warnings / 0 errors` (`NativeCore.dll`, `WebLingo.Engine.dll`, 21 `std/*.dll`, `windows/com.dll`, `weblingo.exe`, `weblingow.exe`, `wasp.exe`, plus `e_sqlite3.dll`).
- **Full test suite (`dotnet test WebLingo/WebLingo.slnx -c Release --no-build`):** `3,895` passed, `0` failed (`22` skipped where optional local DB/nginx/Apache server downloads are absent): `Architecture` (96/96), `Bytecode` (75/75), `Language` (272/272), `Compiler` (62/62), `Runtime` (97/97), `VM` (308/308), `Hosting` (263/263), `Native` (76/76), `Conformance` (2,364 passed / 7 skipped), `Templates` (382 passed / 15 skipped).
- **Packages verified outside repository:** `WebLingo/publish/WebLingo-0.26-win-x64-native.zip` (`24.87 MB`, 30 files) and `Installers/WebLingo-0.26-win-x64-native.zip` (`24.90 MB`, full Windows installer layout with `VSCode/WebLingo.vsix` and `Install/Uninstall WebLingo.bat`).
- **Not tried locally:** Linux and macOS (verified by GitHub Actions CI on push), live SQL Server / PostgreSQL / MySQL servers (wire-protocol mock servers exercised both CLR and native), and live IIS 10 (ANCM out-of-process protocol exercised by `NativeIisAncmTests`).
- **Unresolved problems / known regressions:** None. `main` is ahead of `origin/main` locally and ready to push when requested.

------

# WebLingo debugger

Named imports in the Variables view resolve through the same module exports that the script reads.
The in-memory debug metadata is in `WebLingo/src/WebLingo.Bytecode/WebLingoFunctionDebugInfo.cs`, produced by
`WebLingo/src/WebLingo.Compiler/WebLingoLowerer.cs` and read by `WebLingo/src/WebLingo.VM/WebLingoVirtualMachine.cs`.
`WebLingo/tests/WebLingo.Conformance.Tests/DebugAdapterTests.cs` covers imported classes, functions, mutable exports,
null exports, and a standard module's built-in function. `implementation.md` records how inspection works.

The Windows Release solution built with zero warnings and zero errors. All three debugger protocol tests passed.
The installed debugger stopped on line 10 of `Examples.wlg/16-modules.wlg` and reported `Tea` as `class Tea`
(type `Class`) and `serve` as `function` (type `Function`). The example continued to completion.

## The beta release

The current objective, at the owner's request of 28 November 2026: WebLingo and WASP released to beta testers.
`Documents/beta-release.md` says what a beta is, where it stands, its five parts, each a task of `TO-DO.md`, and what
its testers are told; the specification's register, "Beta releases", and its section 12.1 record the direction.

Part 1, tried as a beta tester would, made every package from the branch, `package.ps1`'s twelve zips here in 339 s and
`package.sh`'s four Linux packages in WSL in 78 s, and followed the README, the getting-started guide's first lesson and
the WASP User Manual's first page from them, unpacked on Windows and installed without `sudo` in WSL: each step worked.
It fixed what a tester would have stumbled on: the manual's "Until WASP has an installer", the README's "Try it" without
Linux or a download, the guide's first lesson without an installation, and no way on Windows to install `wasp` without
IIS, now `iis-install.wlg iis=no`, tried only unelevated, where it stops as the installers do, since it copies into
`C:\Program Files\WebLingo`.

Part 2 made the version the release's, `0.26`, its tag `v0.26`, and added `.github/workflows/release.yml`, which makes
every package on GitHub's machines from a tag, `SHA256SUMS` and a draft pre-release whose notes are
`Installers/release-notes.md`; `Documents/beta-release.md`, section 5, says how a beta is made. Run by hand on `main`
at `7946ef5` (28 November 2026, Release #1, run 46185127634), every job passed in about five minutes, Visual Studio's
extension built on GitHub's Windows machine, the Linux packages tested, the release step skipped, as a run by hand
does; its WASP zips for x86 and arm64, self-contained, came out about 2 MB larger than this machine's, each publish
having taken a build number of its own, fixed by one for a run (`3508093`). Part 3 added GitHub's issue forms
and `CONTRIBUTING.md`; GitHub's private vulnerability reporting, which `SECURITY.md` names, is on, turned on by the
owner on 28 November 2026, as GitHub's API says (`/repos/optimax/WebLingo/private-vulnerability-reporting`). Part 4's release candidate is made locally by `package.ps1` into `Installers`, for the owner to install as a
tester would, then tried under IIS; `build.bat`'s installation was removed by hand first, its uninstaller refusing an
installation of another version, which found the uninstaller's administrator check never true, now fixed
(`implementation.md`, section 11, "`IsInRole` Given a String Looks for an Account"). Installed so, WASP's
`iis-install.wlg`, run as its readme says by the installed `weblingo`, waited for that `weblingo` itself to stop running
from the installation, and gave up, copying nothing; `Scripts/windows.wlg`'s `runningFrom` now leaves out the process
running the script (`a953dd3`). The owner's runs also wrote a stray `ComObject {}` and ended with WL3006, `null`
given `hasNext`, at the first `foreach` over a COM collection after `iis-install.wlg`'s `Module.import("./iis.wlg")`:
a module joined while the program runs kept its native members' built-ins by its own count, fixed in the VM's join
(`cafba79`); and then the classes such a module tells its native modules were freed, ComObject's `iterate` failing
with "The object was collected while in use", fixed by the heap keeping them as roots (`implementation.md`,
section 11, "A Module Joined While the Program Runs Moves Every Index It Holds"). `iis-install.wlg`'s IIS path, its
administrator-only calls replaced, was run here on a heap that collects every 16 units, which found the second fault
and passes with its fix. WASP's zips now have `Install WASP.bat`, which installs it by a double-click (`0d59f38`).
The candidate made from `0d59f38`, x64 framework-dependent, installed by the owner with its two bats on 29 November
2026, served under IIS, over HTTPS, every page linked from the examples' home pages, two levels deep, 55 in all, and
16 of the forum's to a visitor, a search among them, all 200; and `wasp --debug-adapter` attached to example1's running
`wasp`, stopped a request at a breakpoint in `index.wasp`, showed its variable and let it go on. The examples deployed
under `C:\WWW` were copies from 18 November, `.wl` handlers among them, example2's failing with WL2001 for `write`,
and were brought up to the repository's, their databases kept. Part 5's name check found no live WEBLINGO trademark,
and Livelink's "WebLingo" template files the closest use; the owner keeps the name for the beta, a lawyer's clearance
before a wider launch. `main` was pushed at `a4fe7de`, CI passing on both platforms, and the tag `v0.26` at it
(30 November 2026): the release's run, 46377216035, passed every job and made the draft pre-release, "WebLingo
0.26, a beta", its 16 packages, `SHA256SUMS` and notes, which waits for the owner to read and publish it (`TO-DO.md`,
"Beta Release, Part 5", Q4, answered (a), the owner to publish it and say "done"; GitHub's API still listed no release
on 30 November 2026, 19:02 UTC). Once published: check it is public and its packages match `SHA256SUMS`, record it
here, and close the beta's tasks. The draft was made from `a4fe7de`, before the forum's changes of that day and the
scripts' `std:process` change (`72ab0ac`), which `main` has, pushed at `f08f4c6`, CI passing there on Windows and
Linux, the Linux installer's job among them (run 46508548082); a later beta carries them.

How the products are to be announced and promoted is planned in `Documents/marketing-plan.md` (`36ca9d3`): the
private beta, a launch, the three months after, and, in its section 9, what the owner decides first.

## macOS

`Documents/macos-support.md`: WebLingo and WASP on macOS, arm64 and x64, as on Linux, its three parts done (1 December
2026), on `main` (`22d9530` to `74e9e12`), not pushed. CI's build and test run on `macos-latest` too, and passed there
from the first run; `std:process` stops a program's descendants on macOS as on Linux, `UnixProcessCapture` (renamed
from `LinuxProcessCapture`), its test run there; `Installers/macOS` makes the archives, signed ad hoc by the SDK,
otherwise unsigned for the beta, its readme saying how to lift macOS's quarantine, tried by CI's `macos-installer` job,
and the release workflow makes both, eighteen packages from 0.27. Tried on the branch `claude/macos-support`, pushed
with the owner's go-ahead (runs 46567916715, 46568866887 and 46569158300, all passing), then cherry-picked onto `main`
as Claude's; the branch on GitHub may be deleted once `main` is pushed. There is no Mac here: CI is where it is tried.
Not tried: an Intel Mac, a site served on a Mac, a release with macOS's archives.

## Debugging WASP pages

The specification's section 5.7, "Debugging WASP pages, parts", splits the task "Debugging WASP Pages" in four; part
1, a page under the debugger, is built. `wasp --debug-adapter` (`WebLingo/src/WebLingo.Wasp.Cli/Program.cs`) runs
`WebLingoDebugSession` (`WebLingo/src/WebLingo.Cli`), given the command line's program; a launch's `program` is a page,
`root` the site's root. `WebLingoCommandLine.RunDebugFile` compiles it for a debugger and gives the session the
compilation's `Locate` and `TextOf`, so that each point is found in its own file, an include's, a layout's, a
component's or a module's. VS Code's extension (`Editors/VSCode`, 0.3.0) has a debugger `wasp`, its executable named by
`weblingo.waspDebuggerPath`. `WaspDebugTests` (`WebLingo.Templates.Tests`) stops in a page, its layout, an include, a
component and a module, through `DebugAdapterSession`, the conformance tests' client, linked into that project.
A page's code under a layout is an anonymous function in the call stack, `function`. The extension was tried with a
stub of VS Code's API only, not in VS Code itself: install it again, from the folder or with `build.bat`, to try it.

Part 2, a site under the debugger, is built too: a launch without `program` serves the site at `root`
(`WebLingoWaspServer.ServeForDebugger`, Kestrel, `port`, 8080 by default), each request a thread of the session's
(`IWebLingoDebuggerThreads` in `WebLingo.VM`, `WebLingoApplicationOptions.Debugger`, `WebLingoDebugSession.DebugThread`),
named `GET /cart #12`. A request's stop makes `IWebLingoRegisterDebugger.Stopped` give false, and the VM returns waiting
with its frames kept (`_stopDepth`), resumed in `Run`'s prologue through `GoesOn` once the session posts to the request's
scheduler host; a script's and a page's stops still block their own thread. The send timeout leaves out time stopped
(`WebLingoResponseText`, `IWebLingoDebuggerThread.Stops`). Tests: `DebuggerStopTests` (`WebLingo.VM.Tests`),
`DebuggedRequestTests` (`WebLingo.Hosting.Tests`), `WaspDebugTests.ASiteStopsOnlyTheRequestAtABreakpoint`. The VS Code
extension, 0.4.0, has "Debug WASP Site"; it was not tried in VS Code itself. The benchmark against `main`, 12 rounds alternating: no workload slower by the rank test; the resumption first written inside the dispatch loop made `closures` 9 percent slower, so it is in `Run`'s prologue.

Part 3, conditional breakpoints, is built: the session reads a condition where it is set
(`WebLingo/src/WebLingo.Cli/WebLingoDebugCondition.cs`) into `WebLingoDebugExpression` (`WebLingo.VM`), checks its
names against its line's scope once the file is compiled, and the VM evaluates it at each visit (`TryTest`, outside
`Run`), never running the program's code: the built-in classes' read-only methods of strings, arrays, maps and sets,
and native properties, allowed. Tested by `DebugAdapterTests.ABreakpointsConditionStopsOnlyWhereItHolds` and
`WaspDebugTests.AConditionStopsOnlyTheRequestsItNames`. Part 4, another client, is documentation only (`2e27309`):
`Editors/README.md`, "Any debugger: the launch settings", and Visual Studio Community 2026 debugging a page through its
Debug Adapter Host, `DebugAdapterHost.Launch`, with no extension, tried by hand. An extension of Visual Studio's, so that
F5 starts the debugger, is built (`ef9dbde`, `Editors/VisualStudio`).

Debugging a site where it runs, under IIS and FastCGI, is in two parts (the specification's section 5.7, "Debugging a site
where it runs, parts"). Part 1 is built: a debugger attached to a site that runs, and detached, each a new generation
(`WebLingoApplication.Attach`, `WebLingoReloader.Attach`); a request under a debugger without its time limit
(`WebLingoDrain.Request.Debugged`); and the session's `attach` request, given a site in the adapter's own process
(`WebLingoRunningSite`). `WaspDebugTests.ADebuggerAttachesToASiteThatRunsAndDetachesFromIt` serves a site on WebLingo's
own server and runs the adapter in the test's process, which `DebugAdapterSession` now speaks to over a connection too.
Part 2 is built too: `wasp.config`'s `"debug": { "port": …, "token": … }`, in development only, lets a debugger in on
127.0.0.1 (`WebLingoWaspDebugListener`, started by `WebLingoWaspServer.Reloader` for every host of `wasp`'s), and `wasp
--debug-adapter` attaches through it (`WebLingoDebugRelay`); VS Code's extension, 0.5.0, has "WASP: Attach to a running
site". Tested under `wasp serve` on both its servers (`WaspServeTests.ADebuggerAttachesWhereTheSiteRuns` and the
refusals); not tried by hand under IIS or behind nginx, nor in VS Code itself, nor on Linux.

## Windows local installation

Users installing a release double-click `Install WebLingo.bat` in the extracted ZIP. Its source is
`Installers/Windows/Install WebLingo.bat`, the setup logic is in `Scripts/setup.wlg`, and
`Installers/Windows/package.ps1` builds the VSIX from the shipped editor sources. Setup elevates `install.wlg`.
The launcher applies the two optional integrations in the original account. The installed `VSCode/WebLingo.vsix`
can also be used after installing VS Code later. See `Installers/Windows/readme.md`, `Editors/README.md`,
`Scripts/README.md` and the root `README.md`. The approved design is in `Documents/weblingo-architecture.md`
under “Local source debugging” and packaging is described in `implementation.md`.

On x64 Windows the isolated launcher checks covered cancellation, invalid input, both defaults, each integration
individually, skipping both, missing VS Code, rerunning setup and failures in the machine and editor steps.
The temporary install ran the hello example and answered debugger initialization and disconnect. VS Code installed
the bundled extension in an isolated profile. The checks substituted the UAC boundary, machine PATH and account
registration. A first install from a standard account using a different administrator's credentials remains a manual
check on a disposable Windows machine.

Both the ZIP and the installed runtime include `Installers/Windows/Uninstall WebLingo.bat`. Its PowerShell helper,
`Installers/Windows/uninstall.ps1`, runs outside the runtime, elevates machine cleanup and restores the current
account's integrations. `Scripts/install.wlg` keeps the original PATH and merges package inventories on updates.
`Scripts/setup.wlg` records optional integrations before applying them. The root README and both Windows package
readmes describe removal, including the WASP dependency.

`Installers/Windows/tests/uninstall.ps1` checks registry restoration, side-by-side installations, file ownership,
WASP sharing, locks and retry. The x64 Windows round trip also exercised setup and update, cancellation, both uninstall
launchers, the previous release ZIP and the real VS Code CLI in an isolated profile. Machine elevation was simulated
and registry writes were confined to a disposable test key. Direct UAC consent using another account remains a manual check.

The repository-root `build.bat` publishes WebLingo and WASP together and updates the local installation.
The publish runs with the caller's permissions. The installer requests administrator access when needed.
The build and editor instructions are in `implementation.md` and `Editors/README.md`.

`WebLingo/publish.ps1` and `Installers/Windows/package.ps1` select their runtime files through
`WebLingo/Runtime.pubxml`. Both omit debugging symbols and satellite resource assemblies.
The existing Windows installation was updated and its 13 SqlClient translation DLLs and 18 symbol files removed.
All 84 runtime files in `C:\Program Files\WebLingo` matched the local publish by SHA-256. The installed CLI ran
`Examples.wlg/01-hello.wlg` and answered debugger initialization and disconnect requests. WASP rendered the sample website.
All 12 Windows ZIPs passed file-list checks, and the shared-file hashes in each WASP manifest matched its WebLingo ZIP.
A publish into a populated folder removed the obsolete generated files and preserved unrelated files in that folder.

An open WebLingo script window can keep the old executable in use after its script has finished. Close it and
double-click `build.bat` again. The VS Code extension uses the installed CLI when its debugger setting is `weblingo`
and the installation folder is on PATH.

## Request limits

A request under `wasp` is stopped once it passes its time, 60 s, its instructions, 1,000,000,000, or its heap's memory,
128 MB of strings, each `wasp.config`'s `"limits"` (`WebLingoSchemes.TryReadLimits`, `WebLingoWaspServer.Load`), a 503,
WL3003. The hosting core reports a cancellation whose signal says it passed a limit
(`WebLingoCancellationSignal.Exceeded`) as WL3003; the time is kept by `WebLingoRequestTimer`, which ASP.NET Core's host
and the FastCGI host start for each request, and which wakes a waiting request as a gone client does. No time limit
under the debugger. Specification, section 6.12, "A request's limits"; WASP User Manual, section 12.

M0.22's part 1, the drain: a request still running on an older generation once a reload has published a newer one is
stopped when `"limits"`' `"drain"` has passed since the reload, 60 s or `"requestTimeout"` by default, whichever is
longer, as its time limit stops it, WL3003, its message saying a reload ended it. `WebLingoDrain` (the ASP.NET Core
adapter's, one for each application, `WebLingoDrain.Of`) keeps it: each host's request begins its part, given to
`WebLingoApplication.Handle` as an `IWebLingoRequestWatch`, which `Handle` tells the generation and the debugger's
thread; `WebLingoReloader` tells it of each reload. A thread whose `Stops` changed, or is odd, has its drain begun anew.
`"requestTimeout": null` turns a site's time limit off. Not built: a page's or handler's declaration of no time limit,
and `finally` and disposal on cancellation, which no cancellation runs; both questions in `TO-DO.md`. Tests:
`RequestLimitTests`, `WaspServeTests.AReloadEndsARequestStillRunningOnTheSiteAsItWas_OnceItsDrainHasPassed`,
`FastCgiTests.ARequestOnAnOlderGenerationIsStoppedWhenTheDrainHasPassed`.

M0.22's part 2: `GenerationsLetGoTests` (`WebLingo.Hosting.Tests`) reloads a site 24 times or more under four clients,
drained requests, a page that does not compile and a refused reload among them, and checks by weak references that only
the generation served is held (`WebLingoApplication.CurrentGeneration`, an object to watch) and no request's heap (a
test built-in, `remember()`, given the heap); `FastCgiTests.OldGenerationsAreLetGoUnderFastCgi` does the same through
the FastCGI host and the real watcher, generations only. Nothing was found to fix; each fails with a leak put in on
purpose. Rebuild a test project after such a trial: its build is what runs.

## The hosts' own code

`WebLingo.Hosting.DotNet` (M0.23's part 1) holds what every host shares and is not ASP.NET Core's: `WebLingoWorkerPool`,
`WebLingoStreamingResponse` and `IWebLingoResponseSink`, `WebLingoFileSending` and `WebLingoFilePlan`, `WebLingoRequestTimer`,
`WebLingoDrain`, `WebLingoReloader`, `WebLingoMemorySessions`, `WebLingoDatabaseSessions` and `WebLingoExecutionClock`, and
two tables made from ASP.NET Core 10's, `WebLingoContentTypes` and `WebLingoReasonPhrases`, which `HostsOwnCodeTests`
compares with ASP.NET Core's own: a newer ASP.NET Core that adds an extension fails it, the table then made again.
`WebLingo.Hosting.AspNetCore` keeps `WebLingoAspNetCore` and `WebLingoAspNetCoreSink`; `WebLingo.Hosting.FastCgi` references
nothing of ASP.NET Core's (`DependencyTests.TheHostsOwnCodeUsesNothingOfAspNetCores`). The standalone host (M0.23's part 2)
builds on it.

M0.23's part 2: `WebLingo.Hosting.Standalone`, `WebLingoHttpServer` (connections, keep-alive, bodies by length and in
chunks, `100 Continue`, a response by its length or in chunks, a client's going seen by a read held open once the body
is in) and `WebLingoHttpParser` (strict, RFC 9112; never throws; `TryDecodePath` as ASP.NET Core decodes); `wasp serve
--host standalone` (`WebLingoWaspStandalone.Create`, which gives an `IWebLingoWaspServer` for either host); limits fixed
at Kestrel's defaults, `WebLingoHttpLimits`, until part 3 reads them. `WaspServeTests` is a base class now, its tests run
again by `StandaloneWaspServeTests` with `Host` "standalone".

M0.23's part 3: `WebLingoHttpLimits` moved to the hosting core (`WebLingoApplicationOptions.HttpLimits`), read from
`wasp.config`'s `"limits"`, `"requestLine"`, `"requestHeaders"`, `"requestArrival"` and `"keepAlive"`; the standalone
server keeps them, its body's pace counting only waits for the client (`Body.Waiting`); `WebLingoWaspServer.Create` gives
Kestrel the same (`ConfigureKestrel`).

M0.23's part 4: `IWebLingoHttpRequest.ClientAddress`, a script's `request.clientAddress`; `WebLingoProxies.Of(application)`
(`WebLingo.Hosting.DotNet`) reads `wasp.config`'s `"proxies"` and resolves a request's client and scheme from `Forwarded`,
else `X-Forwarded-For`/`-Proto`, where its peer is trusted; ASP.NET Core's `Translate`, the standalone server and (by
`REMOTE_ADDR`) FastCGI give the client. `WebLingoSchemes.TryLoadFolder` has one more out, `proxies`.

M0.23's part 5, passed: `WebLingo.Benchmarks --load --host standalone`; the load on both servers and a 3-hour soak with
reloads on the standalone one in the specification's section 9, "M0.23 parts", part 5, nothing rising.

M0.23's part 6: `wasp serve` runs the standalone server by default, `--host aspnetcore` ASP.NET Core's, and IIS ASP.NET
Core's whatever is given (`WebLingoWaspCommandLine.Serve`); the load benchmark's `--host aspnetcore` measures
ASP.NET Core's server by name, its `--host serve` the default.

## ReadyToRun

M0.25: `WebLingo/Runtime.pubxml` compiles a publish ReadyToRun wherever it names a runtime, as `publish.ps1`
(`--use-current-runtime`), `Installers/Windows/package.ps1` and `Installers/Linux/package.sh` do; the native modules in
`std/` and `windows/`, files the publish copies, marked for it (`PostprocessAssembly`); the VM left to the JIT
(`PublishReadyToRunExclude`, `implementation.md`, "ReadyToRun Leaves the VM to the JIT"); crossgen2 restored by
the publish from nuget.org. Its numbers in the specification's section 5.6, cause 7. Open: `bytes` slower in a
long-running process; Linux's packages, made only by CI, not yet made with it. Setup's Visual Studio extension
(`dea1ee8`): `package.ps1` builds it where Visual Studio is installed, `Scripts/setup.wlg` offers it, `uninstall.ps1`
removes it where setup added it.

## A cancelled request's cleanup

Defined in parts in the specification's section 9, "A cancelled request's cleanup, parts". Part 1: WLBC 0.3, each
`WebLingoHandler` with its `Kind` (`WebLingoHandlerKind`, a `catch`'s, a `finally`'s or a `using`'s) and a cleanup's
`CleanupEnd`, the instruction after its `Rethrow`, given by `WebLingoCodeGenerator.EndCleanup` and checked by the
verifier. Part 2: the VM's loop, every 1,024 instructions, begins a cancelled execution's cleanup (`Cleans`), its grace
`WebLingoExecutionContext.CleanupInstructions` and `CleanupMilliseconds`; the throwing path, while `_cancelling`, asks
`CleanupHandler` which handler an exception goes to, the cleanup that runs marked on its frame (`Frame.CleanupStart`,
`CleanupEnd`, `int.MaxValue` for a frame all of whose code is cleanup); `Unwinds` leaves a frame without faulting its
task; a yield goes on when cancelled (`GoesOn`). Part 3: `CleanWaiting`, in `TryResume`, resumes each task that waited
when the cleanup began with the cancellation thrown at its `await` (`WebLingoHeap.WaitingTasks`, `Withdraw`,
`WebLingoScheduler.DropReady`), and ends the execution once nothing is left; `WaitFor` keeps a wait within the grace. A
cleanup on its normal way out, listed in WLBC 0.4 (`WebLingoFunction.WaysOut`), postpones the cancellation until the frame
has left it (`OnItsWayOut`, `LeftItsWayOut`, `Suspending`); the cancellation is thrown as `CancellationThrown`, by its
identity, which no catch catches.

## The soak with reloads

M0.22's part 3, landed whole: `WebLingo.Benchmarks --load --soak HOURS --reload-every SECONDS`
(`WebLingoLoad`), each measure's growth for each reload by least squares and a rising trend a failure
(`WebLingoSoakTrend`, tested in `LoadTests`), the server's .NET heap among them, read through its `System.Runtime`
counters (`WebLingoServerCounters`); run 3 hours on each server, and an hour with the heap, nothing rising (the
specification's section 9, "M0.22 parts", part 3).

## The load site under IIS

`WebLingo.Benchmarks --load --prepare FOLDER` makes the load site for IIS, a `web.config` and its SQLite database beside
its pages, and writes the `Scripts` commands that add it. It is added on this machine, `wasp.load` at
`https://load.wasp.localhost/` from `C:\WWW\wasp.load`, and measured (the specification's section 5.6, "Under IIS"), every
page at 1 to 256 clients and a reload, none failing; `--folder C:\WWW\wasp.load` with `--url` lets `--reload` replace its
page there. The load and soak tests' four parts are done.

## The collector

`wasp` runs .NET's server collector with DATAS (`WebLingo.Wasp.Cli.csproj`), chosen by the load and soak tests, the
specification's section 5.6, "The collector"; `weblingo` the workstation one; `DOTNET_gcServer=0` chooses the
workstation one for a site's process (the WASP User Manual's section 19); `StandaloneHttpTests` checks both programs'
`runtimeconfig.json`.

## The quantum

M0.24's part 2: a suspending execution's VM yields once its quantum (`WebLingoExecutionContext.Quantum`, `wasp.config`'s
`"limits"`' `"quantum"`, 100,000 by default) has passed: `WithQuantum` (not inlined) makes it the budget `Run` runs to,
where it comes first, `_yields` then true; `BudgetPassed` (not inlined), where the budget passes, yields or stops the
program; `Yield` stops it as the debugger's stop does, `_stopDepth` and `_yielded`, returning `Waits(0)`, and `GoesOn`
goes on at once. Reading the context's properties in `Run` made the benchmark up to 8 percent slower; with the
budget's message out of `Run` too, it is up to 21 percent faster than before. The worker
pool wakes a yield by its timer for 0 ms, as a due timer, a new request getting in during that moment, a worker taking
its own queue before the shared one. A version that queued it at once and let one new request of the shared queue in
first (`671b1c6`) was reverted when `StandaloneHttpTests.AClientThatGoesEndsItsRequest` failed beside it; that test failed
on `e0d8718`, before the quantum, too, a fault of the standalone server's, fixed since: a request woken before it was
cancelled (`implementation.md`, "A Token's Callbacks Run Last First"), so the reverted pool is no worse for it, and cheaper a yield, about 70 us each now. `QuantumTests` (`WebLingo.Hosting.Tests`).

## Values copied between heaps

M0.26's part 1: `WebLingoMessage` (`WebLingo.Runtime`): `TryCopy(heap, value, errorClass, thrownAt)` copies a value out,
whole, with no heap handle, iteratively, cycles and shared references kept by node index; `TryRead(heap, errorClass)`
makes it anew, every value first, then the collections filled, its values rooted meanwhile. An error crosses as `Error`
with `className` and `thrownAt`. No LINQ in the portable core: `PortabilityTests` refuses it.

## Workers

M0.26's part 2: `std:workers` (`WebLingo.StdLib.Workers`), `Worker` and `parent`, each with `post` and `receive`,
through `IWebLingoWorkers` (`WebLingo.Runtime`, `WebLingoWorkerContracts.cs`), which `weblingo` implements in
`WebLingoCommandLine.Workers.cs`: a worker's module compiled on the parent's thread where `new Worker` runs, then run on
a thread of its own; `Mailbox` the locked queue each way. The VM: a worker's execution (`IsWorker`) goes on after its
top level while `WebLingoScheduler.HasWork` (the outer `Run` loop and `TryResume`'s `_drains`, outside `Run`'s loop),
and copies an uncaught exception into `WebLingoExecutionResult.Thrown` (`CopyThrown`, not inlined). A native module's
`IWebLingoNativeRegistry.Value` is a constant made by a built-in; its `MakesErrors` makes an importer bind `Error`.
The CLI's `TextWriterOutput` locks its writer, workers sharing it. Part 3, the pool: `workers.run(path, name, args)`
through `IWebLingoWorkers.TryPool`; the CLI's `Pool` parses the module's exports (`Pool.Exports`), writes a driver
(`Pool.Driver`, a `switch` over them, never on disk), and runs it on part 2's workers, one call at a time each, an
exception ending that worker. Part 4, the limits: `"limits"`' `"workers"` and the `"worker…"` three, in
`WebLingoLimitSettings`; `Workers.Running` counts the program's workers (`Launch` takes one, `Body`'s end gives it
back, telling the pools, whose waiting calls `Retry`); a worker's `Timer` sets its cancellation's limit, each call's for
a pool's (`Time`, `Untime`); its clock waits in slices so that a cancellation ends a `delay`.

## The memory a site's requests share

`std:shared` (`WebLingo.StdLib.Shared`) keeps values by key in a store of the host's, `IWebLingoSharedStore`
(`WebLingo.Platform.Abstractions`), `DotNetSharedStore` on .NET, under one lock: one for a site, made in
`WebLingoWaspServer.Load` and kept across its reloads, and one for a `weblingo` program, which its workers are given.
Values cross as `WebLingoMessage`s, without errors (`TryCopyData`), an integer as itself so that `add` adds to it. Its
most is `"limits"`' `"shared"`, 64 MB by default, a `set` past it WL3025, `SharedMemoryError`. `SharedTests`
(`WebLingo.Conformance.Tests`) and `WaspServeTests.ASitesRequestsShareItsMemory_KeptAcrossAReload`, on both servers.
`weblingo test` gives each test file's run a store, and the debugger a script it runs. WebLingo Forum counts a topic's
views with it, written to its database 20 at a time or a minute after the first (`site/lib/topics.wlg`, `viewed`).

## The work off the workers

`DotNetBlockingPool` (`WebLingo.Platform.DotNet`) runs work that blocks, a database's, a file's, a subprocess's, a mail
server's, on threads of its own: four for each processor at most (`MaxThreads`, M0.24's part 1), an open of a database
whose pool is full waiting in the queue, holding no thread, until its gate, `DotNetDatabases`' count of the pool's
connections, `IWebLingoConnectionGate`, has a place (`Run(work, gate)`), work beyond them queued
in order. Its queue and its counts are under one lock, a waiting thread pulsed for each piece of work; before, a thread
that had just taken work still counted as waiting, and work queued then waited with a thread to spare. Work that opens a
connection (`RunBlocking`'s `opensConnection`, `std:db`'s `open` and the database sessions') runs on three of every four
threads at most (`MaxOpening`), so that the queries of requests holding SqlClient's 100 connections always find a
thread; without it SQL Server's page deadlocked at 256 clients.
`BlockingPoolTests` (`WebLingo.Conformance.Tests`) holds the process's threads for a moment only, other tests sharing them.

## Logging

`std:log` (`WebLingo.StdLib.Log`, `std/log.dll`): `log.debug/info/warn/error(text)` through the execution's
`IWebLingoLogWriter`; under `weblingo` and `wasp run` the standard error, every level (`DotNetLog`, given by
`WebLingoCommandLine`'s host). Under `wasp`, `WebLingoWaspServer.Load` makes the site's `DotNetLog` from `wasp.config`'s
`"log"` (`WebLingoSchemes.TryReadLog`, `WebLingoLogSettings`): the host's writer, or a file a day outside the site; the
application's `Log` (`IWebLingoLog`), each request's lines through a `WebLingoRequestLog`, numbered when it first
writes. The hosting core logs a 500's and a 503's errors, in every mode, and failures while sending at `error`, a
cross-site refusal at `warn`; reloads at `info`. `wasp fastcgi`'s log is now always its standard error. Specification,
section 6.12, "Logging" and its parts; WASP User Manual, section 12, "The log"; `LogTests`, `LogModuleTests`,
`WaspServeTests.ASitesLogIsTheFileItsConfigurationNames`. A runtime error's stack (part 2): the VM keeps the calls an
error is raised in (`KeepStack`, through `Raised` and `Thrown`), an uncaught one's `WebLingoDiagnostic.Stack`, which the
hosting core logs after the error, each `  at f in file(line,col)` (`CompiledPage.DescribeStack`); tests
`VirtualMachineTests.AnErrorNothingCaughtHasTheCallsItWasRaisedIn`, `LogTests.ARequestsErrorIsLoggedWithTheCallsItWasRaisedIn`.

## Cross-site request forgery

A POST, PUT, PATCH or DELETE another site sent is a 403 before its page runs (`WebLingoApplication.CrossSite`, called in
`Run`): by `Sec-Fetch-Site`, else `Origin` against the request's host, one with neither taken. A page opts out by
`crossorigin allowed;` (`WebLingoTemplateParser`, `WebLingoTemplateCompiler.CrossOriginAllowed`), a handler by
`export const crossorigin = "allowed";` (`ExportsOf`), misplaced WL5010. The token: `request.csrfToken`, a `WASPCSRF`
cookie's, and `await request.checkCsrf(token = null)`, written in WebLingo (`WebLingo.Hosting/Request.wlg`), taking the
`X-CSRF-Token` header or the form's `csrfToken` where given none (`WebLingoHttpObjects`). Specification, section 6.12,
"Cross-site request forgery"; WASP User Manual, section 9, "Requests from other sites"; `CsrfTests`.

## Linux installation

`Installers/Linux/package.sh`, run on Linux, makes a self-contained archive with `install.sh` and a Debian package for
x64 and arm64, each holding `weblingo`, `wasp` and the standard modules in `/opt/weblingo`; its `readme.md` is a user's
steps, and `implementation.md`, section 8, how it is built. A script's first line `#!/usr/bin/env weblingo` is
skipped by the lexer, so that an executable `.wlg` runs by its name. CI's job `linux-installer` makes the x64 packages
and installs, runs and removes them with `Installers/Linux/tests/test.sh` on every push, and this machine's WSL 2 runs
the same since 27 November 2026, below. The
arm64 packages are made by `package.sh` but tried nowhere. `Installers/Linux/tests/serve.sh`, its next step, failed on
every push from `2e27309` to `b79f11e`, taking nginx's 502 for the site being served before `wasp fastcgi` listened;
`eef7703` waits for a success instead, and CI's run #95 (`c275684`) passed, its three jobs. The build and its tests passed on `ubuntu-latest` and
`windows-latest` on each of those pushes. On this machine's WSL 2, Ubuntu 26.04 (27 November 2026, at `31792ce`):
`package.sh` made the x64 archive and Debian package, and `test.sh` and `serve.sh` passed, `example1` served behind nginx
and Apache httpd through `mod_proxy_fcgi` and `mod_fcgid` (`implementation.md`, section 8, says how to run them
there).

## The console module

`std:console` holds the console's writing and reading, `write`, `writeLn`, `writeError`, `writeErrorLn`, `readLine`,
`readLineSync`, `prompt` and `readPassword`; `std:system` keeps `delay`. It is `WebLingo/src/WebLingo.StdLib.Console`,
installed as `std/console.dll`, which `wasp`'s loaders refuse (WL2015). A page's blocks have their own `write` and
`writeLn`, which only a template's code sees, and a handler writes with `response.write`. On Windows, `weblingo.exe`'s
manifest says `detached` and `weblingow.exe` (`WebLingo.Windowed.Cli`) is a Windows application: either, started with
no console, makes one only for a script that imports `std:console`, and shows a failure in a message box
(`WebLingoConsoleSession`). `Console` and `ConsoleColor` control the console through the platform's `IWebLingoConsole` (`DotNetConsole`), which
`weblingo` gives a script; Ctrl+C's handler runs on the script's worker. These are the specification's section 9,
"Console module, parts", all four landed. Part 4 registers `.wlg` files to run
`weblingow.exe`, under the keys `Scripts/add-wlg-file-type.wlg` wrote before, which the uninstaller removes for either
program; this machine's own registration and installation change only once its owner runs `build.bat` and setup.

In-process test hosts give `write` and `writeLn` as their own built-ins (`WebLingoStandardBuiltins`), which `std:system`
exports to them, so the VM tests still import them from there. The conformance tests that compile programs in process
use `ConformanceHost`, which loads the real `std:console` from the `std` folder beside the tests.

## Commands the scripts run

`Scripts/windows.wlg`'s `run` starts `cmd.exe` through `std:process`, with no window, the command in a variable of the
process's environment that `cmd.exe` expands, and `runningFrom` finds the script's own process through a PowerShell
`std:process` starts; `runningFrom` is `async` now, its four callers awaiting it. `WScript.Shell`'s `Exec`, which they
used, gave each command a console of its own where the script had none, under `weblingow`, and Windows ended about one
in five with 0xC000013A (`implementation.md`, section 11, "A Console Program Started Without a Console Gets
One of Its Own"). Tried here, 30 November 2026: every script checks (`weblingo check`); `run` on quoted paths,
`%names%`, pipes, `&`, `^`, exit codes and a missing program, under `weblingow` and `weblingo` alike; 60 of 60 under
`weblingow`; `iis-install.wlg` and `install-weblingo.wlg` unelevated, each stopping at its administrator's check. Not
run as administrator since.

## Adding ASP.NET Core sites to IIS

`Scripts/add-aspnetcore-site.wlg` adds an ASP.NET Core site that is not WASP's to IIS, as `add-wasp-site.wlg` adds a
WASP site: both now call `iis.wlg`'s `addSite`, which holds what `add-wasp-site.wlg` did, unchanged but for the new
script's option to load the pool's profile. All of the scripts compile (`weblingo check`) with the WebLingo the
repository publishes; the WebLingo installed on this machine, from 20 November 2026, predates `std:console`, which
`iis.wlg` imports, so they run with `WebLingo\publish\WebLingo\weblingo.exe` until `build.bat` installs it again.
Neither has been run as administrator since the move.

## Versions and build numbers

The solution's version is the release's, `0.26`, with no designation, and each build has a number, its local time, its
year, month, day, and hour and minute, each without a leading zero, `2027.1.5.7` for 00:07 on 5 January 2027, as MaxPad
makes it: `WebLingo/Directory.Build.props` makes it every assembly's file version, the product version staying the
version, which the uninstaller compares. After it comes the commit the build was made of, its first seven characters,
every assembly's metadata `Commit` (`WebLingo/Directory.Build.targets`, `WebLingoBuildCommit`, from the SDK's
`SourceRevisionId`); a build outside a repository has none. `weblingo --version` prints
`WebLingo 0.26 (2026.11.28.846-841150b)`, and `wasp --version` the same after `WASP`
(`WebLingoCommandLine.VersionAndBuild`). A build more than a minute after the last compiles every project again;
`-p:BuildStamp=…` gives a build a fixed number. The installers' ZIPs are named from the version,
`WebLingo-0.26-win-x64-…`. A run of `Installers/Windows/package.ps1` or `Installers/Linux/package.sh` gives all its
publishes one build number, its start (`-BuildStamp`, `--build-stamp`), and `.github/workflows/release.yml` one
for both machines: with a number for each publish, GitHub's WASP zips for x86 and arm64 held every assembly of
WebLingo's a second time, built a minute later.

## Debug information in bytecode

`weblingo compile --debug` compiles with `WebLingoCompilerOptions.Debugging`, and `WebLingoBytecodeFile` writes the
metadata as an eighth section, debugging, after the source positions, which a file without it does not have, its bytes
unchanged. `disasm` (`WebLingoDisassembler`, `WebLingoDisassemblyNames`) names the functions,
classes and files instructions refer to, and, from a debug file, captures, statements' lines and columns, and variables.
The VS Code debugger still compiles from source: nothing runs a debug file under a debugger yet.

## Built-ins written in WebLingo

The built-in classes, the array methods, the spread, `std:test` and the methods `Console`, `Database` and `Response`
declare in WebLingo are `.wlg` files: `WebLingo/src/WebLingo.Compiler/Builtins/`, and `Console.wlg`, `Database.wlg` and
`Response.wlg` in their projects. `WebLingo/Directory.Build.targets` makes each a constant of `WebLingoSources`, written
to `obj` when its text changes; the C# that used a string uses the constant. A runtime error's class is
`RuntimeError.wlg` with its name put in. Moved from the strings without a change but three final line breaks, which
`ArrayMethods`, `Database` and `Response` had, and the line breaks of `Html`, `Test` and `Console`, CRLF in a Windows
checkout before, LF now. `BuiltinSourcesTests` checks the five that `weblingo check` can.

## A native module's named imports

`WebLingoBinder` binds the program's native modules before its statements (`BindNativeUnit`), and a name an import
takes of one is its export itself: a function the built-in, a call a `CallBuiltin` where it gives the function's
arguments, else a call of its value, so that its error stays a runtime one; a class, a constant or a function written in
WebLingo the local the program makes it in (`ImportedNative`, `ImportedLocal`). Each native module's instance is made by
a function of its own, registered as its file, which a whole import or a dynamic one runs once; an import whose every
name is bound so is dropped, but in a debug build, whose view of a named import reads the module. An export is bound
only when a name an import takes is it, or when the module's instance may be made (`TryNativeExport`,
`FinishNativeUnit`): a whole import, an import kept, or a `Module.import` whose path is not a string naming a file the
program has (`NoteImportWhileRunning`), a scheme's naming only its module; a `MadeByModule` class always. A module
compiled while the program runs joins the program's native modules by name, keeping the program's: never leave the
program's without exports where one could be joined, or the VM's `MakeModule` finds its exports missing. `WebLingoClassTables`
lets a native module's file have that function, older files having none. The benchmark's `imports` workload calls
`std:math`'s `abs` and `sign` imported by name. Nothing of it is installed on this machine until `build.bat` runs.

## One VM

The owner chose the register VM (23 November 2026, WL-BC002; specification, section 5.2). The stack VM was removed:
`WebLingo.VM.Stack`, `WebLingoStackCodeGenerator`, `WebLingoStackCompiler`, the stack bytecode, its verifier and its
disassembler, `IWebLingoStackModuleLoader`, the hosts' and the command lines' stack paths, `--register`, `--stack`,
`--vm` and the configurations' `"vm"`, the benchmark's stack engine, and the tests that ran it. The tag `stack-vm-end`
(`de0cc94`) is the last commit with it. A bytecode file is `.wlb` (`WebLingoBytecodeFile.Extension`); an earlier
build's `.wlbr` and `.wlbc` are read as one, by the header, and a `.wlbs`, or a header naming VM 2, is refused with
WL4001 (`WebLingoBytecodeKind.Stack` kept only to recognize it). Some tests still take a VM parameter or loop over a
flag that now has the one value, `"register"` or `false` (`FileSystemTests`, `WaitingTests`, `BytesTests`,
`DateTimeTests`, `HostParameterTests`, `OperatorTests`, and `BytecodeCommandLineTests`' `Extension(vm)`): a cleanup
left for later. The conformance programs every-program tests take are `ConformancePrograms.All`.

## Speed and the collector

The specification's section 5.6 has where WebLingo's time went ("Where the time goes"), the eight remedies, each a
task in `DONE.md`, and their measurements against `da0bd06` ("After the remedies"): in one process `objects` 2.8
times as fast, `loops` 1.4; as a user runs them, since arithmetic's slow paths left `Run` (`d3b1b47`), `objects`
about 2.2 times, `loops` and `sort` about twice, `maps` 1.5, `calls` and `closures` as they were. Start-up is
unchanged, .NET's JIT at work: its remedy is the
deferred task "`weblingo` and `wasp` Published ReadyToRun". The benchmark's `io` measures .NET's thread pool more than
the VM, and falls at about 1.1 s or 2.7 s by build.

M0.21 is in three parts (the specification's section 9, "M0.21 parts"), each a task of `TO-DO.md`. Part 1, the call's
own cost, landed: a call reads what it checks from the VM's own `Callable`, fields, since past `Run`'s switch .NET has
spent its budget of inlining and every property's getter is a call; a frame keeps the function, code and cells it holds
already; a return clears its registers in a loop. `calls` 22 percent faster, `closures` 10, `objects` 4, none slower
(section 5.6, "The call's own cost"). `DOTNET_JitDisasm=Run` on the benchmark prints `Run`'s machine code, which is how
it was found (`implementation.md`, "A VM's Dispatch Method Is Sensitive to Its Locals"). Part 2, fixed places
for a class's fields, landed: the lowerer gives each class the fields its constructor and methods assign to `this`
(`WebLingoIrLayout`; `WebLingoClassInfo.Fields`, WLBC 0.2), an instance a place for each, and `this.x` in the class's
own methods is `GetField`/`SetField`, which fall back to `GetMember`/`SetMember` wherever the place does not hold the
field; `objects` 17 percent faster, none slower (section 5.6, "Fields in places"). `FieldPlaceTests` runs each case
through places and by name and compares. Part 3, a member's cache, landed: `GetMember`, `SetMember` and `CallMethod` on an
instance remember what they found in their function's `MemberSites`, by the class's definition, so that every
execution of a module, a site's every request, shares them (`FieldSite`, `MethodSite`; `MemberCacheTests`); a
method's call 26 percent faster, `objects` 4, none slower (section 5.6, "A member's cache"). M0.21 is whole. M0.26 is
whole too, its five parts landed (26 November 2026), before M0.22 to M0.25: the version 0.26.0.

A young generation for the collector (the specification, section 4.2, "A young generation") was built on a branch,
measured, and dropped by the owner (24 November 2026): about 1.7 times as fast where much is live, but four of the
benchmark's workloads 1 to 3 percent slower. Its design stays in the specification, Proposed; nothing of it is on `main`.

Since `071ad6b` the heap reads the VM's frames when it collects (`WebLingoHeap.Frames`, `IWebLingoRootSource`), and
since `9c2cc3b` it keeps what is being stored or made while it collects; `implementation.md`, "A Value Just
Made Is No Root", says how to find such places with a heap that collects every 16 units, a local trial never
committed. Under it, every conformance case passes but one that counts collections.

## Mail

`std:mail` sends mail by SMTP to a relay (the specification, section 7.17, the owner's answers of 23 November 2026):
`WebLingo.StdLib.Mail`, `std/mail.dll`, in the portable core, through the platform's `IWebLingoMail`; on .NET,
`DotNetMail`, with an SMTP client and a MIME writer of WebLingo's own (`WebLingoSmtpClient`, `WebLingoMimeWriter`, in
`WebLingo.Platform.DotNet`), STARTTLS or TLS from the start, PLAIN, LOGIN and XOAUTH2. Its servers are
`"mail"` in `weblingo.config` and `wasp.config`, read by `WebLingoSchemes`; a password, and a database's connection
string, may be kept in an environment variable or a file (`WebLingoSecret`, read by `IWebLingoSecrets`,
`DotNetSecrets`, each time it is used). Its error is `MailError`, WL3023, Proposed. `MailTests` (`WebLingo.Conformance.Tests`)
send through `SmtpTestServer`, a server of the tests' own on 127.0.0.1 with a self-signed certificate made for each
test; nothing reaches a real server. Not built, as the owner left them for later: SMTPUTF8, DKIM, IMAP and POP3, and
a class `MailMessage`.

## Uploaded files

A form posted as `multipart/form-data` is read as it arrives by the hosting core's own reader (`WebLingoMultipartReader`),
`request.form()` its fields and `request.files()` its files, each an `UploadedFile` (`WebLingoHttpObjects`), a file past
64 KB kept in a temporary file through the platform's `IWebLingoTemporaryFiles` (`DotNetTemporaryFiles`), removed as the
request ends (`WebLingoApplication.Ended`). A site's limits are `wasp.config`'s `"maxBodySize"` and `"uploads"`
(`WebLingoSchemes`, `WebLingoUploads`), a body larger by its `Content-Length` a 413 before the page runs; the ASP.NET
Core adapter raises Kestrel's own limit to the site's, but IIS's request filtering keeps its own, which a site raises in
its `web.config` (the WASP User Manual, section 17). `UploadTests` (`WebLingo.Hosting.Tests`) and
`WaspServeTests.AFormsFilesAreUploaded`, through Kestrel, 30.5 MB among them.

## Sessions and cookies

The specification's section 6.12, "Sessions and cookies", has the owner's answers, and "Sessions and cookies, parts"
splits the task in three. Part 1, cookies, is built: `request.cookies`, `response.setCookie` and `response.deleteCookie`
(`WebLingo/src/WebLingo.Hosting/WebLingoCookies.cs`, the glue in `WebLingoHttpObjects`, the two methods written in
WebLingo in `Response.wlg`), tested by `CookieTests` and `AspNetCoreTests.CookiesAreReadAndEachIsSetByAHeaderOfItsOwn`.
Part 2, sessions in memory, is built: a request's session (`WebLingo/src/WebLingo.Hosting/WebLingoSessions.cs`,
`WebLingoSession`, its values JSON text, `WebLingoSessionValues`, and the store's contract, `IWebLingoSessionStore`) is
opened, its lock taken, in `WebLingoApplication.Run` before the page runs, a request that waits for it a `Waiting`
outcome, and closed in `Ended`; `request.session` and the class `Session` are in `WebLingoHttpObjects`; the store in
memory is `WebLingoMemorySessions` (`WebLingo.Hosting.AspNetCore`), which `WebLingoWaspServer.Load` gives a site, from
`wasp.config`'s `"sessions"` (`WebLingoSchemes`, `WebLingoSessionSettings`); `session readonly;` is the template
parser's (`AddSession`), a handler's `export const session = "readonly";` read with its exports (`ExportsOf`). Tested by
`SessionTests` (`WebLingo.Hosting.Tests`), `PageTests`' session cases and `WaspServeTests.ASessionIsKeptBetweenRequestsAndOneAtATime`.
Part 3, sessions in a database, is built: `WebLingoDatabaseSessions` (`WebLingo.Hosting.AspNetCore`), through the
platform's `IWebLingoDatabases`, its table's statements in `CreateStatements`, which `wasp sessions create`
(`WebLingo/src/WebLingo.Wasp.Cli/WebLingoWaspSessions.cs`) runs or prints; the store's contract gained a failure for
opening and a close done off the worker (`WebLingoApplication.Ended` waits for it before the response ends). Tested by
`DatabaseSessionTests` (`WebLingo.Hosting.Tests`, which references `WebLingo.Data.DotNet` for it, on SQLite),
`WaspServeTests.SessionsAreKeptInTheSitesDatabase`, `SessionsAreKeptInSqlServer`, `SessionsAreKeptInMySql` and
`SessionsAreKeptInPostgreSql`, the last three a session kept and locked.

## Security headers and sensitive files

Every response a site gives has `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin`,
`Content-Security-Policy: frame-ancestors 'self'` and `X-Frame-Options: SAMEORIGIN`, from `wasp.config`'s `"headers"`
(`WebLingoHeaderSettings`, `WebLingo/src/WebLingo.Cli/WebLingoSchemes.cs`), which `WebLingoApplicationOptions.Headers`
carries: set on a page's response before it runs (`WebLingoApplication.Handle`), again on an error page's
(`WebLingoErrorPages`), and on a site's file by its host (`WebLingoFileSending.SendSiteFileAsync`).
A file whose extension is `WebLingoRouteTable.Sensitive`'s, a database, a log, a key, has no route unless `"serve"` allows
it. Tested by `ApplicationTests` (`WebLingo.Hosting.Tests`), `WaspServeTests.EveryResponseHasTheSecurityHeadersWaspConfigChanges`
and `FastCgiTests.AStatusAHeaderAndErrorsAreCgis`.

## Visual Studio's extension

`Editors/VisualStudio` (the README's "Visual Studio, with WebLingo's extension") debugs a script or a page in a folder
Visual Studio opens: `WebLingoLaunch.cs`, launch targets for F5 on a `.wlg` or a `.wasp` file and for `launch.vs.json`'s
configurations of the type `weblingo`, a path in them from the folder, `IVsFolderWorkspaceService`'s location, read by
reflection so that the assembly names no type of Visual Studio's threading library; `WebLingo.pkgdef`, the adapters as
engines of the Debug Adapter Host; and `build.ps1`, which compiles it with Visual Studio's own compiler and assemblies and
packs it, `manifest.json` and `catalog.json` among its files, which Visual Studio's installer requires. Tried with Visual
Studio Community 2026, installed by `VSIXInstaller.exe /quiet`, driven by clicks: a script's configuration, a page by
F5, and a relative `program`, each stopping at its breakpoints with its locals. A site's configuration, without
`program`, was not tried.

## Files sent

`response.write(bytes)` writes bytes as they are, and `await response.sendFile(path, type, { download })` makes a file the
response, in a page or a handler (the specification's section 6.12, "Files sent"; the WASP User Manual, section 9,
"Sending a file"). The response's natives are `__writeBytes` and `__sendFile` (`WebLingo/src/WebLingo.Hosting/WebLingoHttpObjects.cs`,
called by `Response.wlg`): the path found off the worker through the script's files, `IWebLingoFileSystem.ReadablePath`
(`DotNetFileSystem`), the output kept as bytes and text in order (`WebLingoResponseText.WriteBytes`), and a file sent
leaving the response uncommitted, its outcome's `Sent` a `WebLingoSentFile` (`WebLingoApplication.Finished`). Both hosts
send it, and a site's own files, through `WebLingoFileSending` (`WebLingo/src/WebLingo.Hosting.AspNetCore/`), the plan its
`Plan`: `ETag`, `Last-Modified`, 304, one range a 206, a 416, `Content-Disposition`. ASP.NET Core's sink
(`WebLingoStreamingResponse.AspNetCoreSink`, internal now) takes the place of `SendFileAsync`. Tested by `SentFileTests`
(`WebLingo.Hosting.Tests`), `WaspServeTests.FilesAreSentWithTheirTagsRangesAndNames` and
`FastCgiTests.AFileAPageSendsIsSentWithItsTagAndRanges`; the manual's example tried with `wasp serve` and curl. Page text
written around `sendFile` is not sent, where the task's guess had writing after it an error.

## A site over a base

A site's `wasp.config` may name the site it lies over, `"base": "C:/WebLingoForum/site"` (the specification's section
6.12, "A site over a base"; the WASP User Manual, section 14): `WebLingoSchemes.TryFindBase`
(`WebLingo/src/WebLingo.Cli/WebLingoSchemes.cs`) reads it, and the base's settings the site's own does not give, each
path from the base's folder; `WebLingoBaseFiles` (`WebLingo/src/WebLingo.Hosting/`) reads a path from the site's folder,
else the base's, which `WebLingoApplication.Load` puts over the site's files where `WebLingoApplicationOptions.Base` is
given; `WebLingoApplication.PathOf` gives both hosts a site's file where it is, so that `WebLingoAspNetCore.Serve` and
`WebLingoFastCgiServer` take no root of their own now; and `WebLingoReloader` watches both folders. Tested by
`BaseTests` (`WebLingo.Hosting.Tests`) and `WaspServeTests.ASiteIsServedOverItsBase`. `wasp run` and `wasp check` read
no base.

## License and notices

WebLingo is under the MIT License, `LICENSE`, its copyright The WebLingo Authors'; `SECURITY.md` has vulnerabilities
reported through GitHub's private vulnerability reporting, which the owner turned on on 28 November 2026; and
`THIRD_PARTY_NOTICES.md` lists the packages the programs ship, with their licenses' texts and Microsoft's notices for
.NET, which `ThirdPartyNoticesTests` (`WebLingo.Architecture.Tests`) checks against the programs' `.deps.json` files: a
package added, upgraded or removed updates it (`implementation.md`, section 10). Both files ship in every
installer's package (`Installers/Windows/package.ps1`, `Installers/Linux/package.sh`).

## Strings read by their index

A string's count of Unicode scalar values is kept with it in the heap once counted, and, for a string with a surrogate
pair, where each of its scalar values starts, made the first time a position in it is asked for
(`WebLingo/src/WebLingo.Runtime/WebLingoHeap.cs`, `ScalarCount`, `ScalarStart` and `ScalarsBefore`, freed with the
string by the collector): `length`, `s[i]`, `slice`, `indexOf`, `lastIndexOf`, `padStart` and `padEnd`
(`WebLingoMembers.cs`, `WebLingoMembers.Strings.cs`) take constant time after the first, where they counted the string
from its start each time. 20,000 lookups of a string of 20,000 characters, 700 ms before, take 13 ms. The benchmark's
workload `indexing` measures it (the specification, section 5.6, "A string read by its index");
`RuntimeTests.AStringsScalarValuesAreCountedOnceAndFoundWithoutCountingAgain` tests it.

## MySQL and PostgreSQL

`std:db`'s MySQL and PostgreSQL are tried by `MySqlTests` and `PostgreSqlTests` (`WebLingo.Conformance.Tests`), and
sessions in each by `WaspServeTests`, on servers the tests run from the repository's `Databases` downloads, which git
ignores (`WebLingo/tests/WebLingo.Conformance.Tests/DatabaseServer.cs`, shared by `WebLingo.Templates.Tests`;
`implementation.md`, "Trying MySQL and PostgreSQL"), skipped where they are not there. What they found, fixed in
`DotNetDatabases`: a date went to MySQL as its time in UTC and came back as one on the server's clocks; and Npgsql's
messages broke their lines as the platform does, a provider's message's line breaks now LF everywhere.

## WebLingo Forum

The forum written in WASP, `Examples.wasp/WebLingoForum`, the task "Extensive WASP Example", is designed in
`Documents/weblingo-forum.md` (`c05087f`), its ten parts in its section 6, each a task of `TO-DO.md`. Parts 1 to 9 have
landed. Its foundations (`cdfa20a`): the schema, `site/lib/schema.wlg`, made on SQLite, SQL Server, MySQL and PostgreSQL
through `site/lib/sql.wlg`; `setup/setup.wlg`, run with `weblingo`, making the database and its first administrator, or
upgrading it; and the front page, boards and topics, paged. Its members (`ae49457`): sign-up confirmed by mail, signing
in and out, a password reset, a limit on failed sign-ins for each account, WASP giving no client's address, profiles and
the member list. Its modules' own tests, `tests/*.wlg`, run by `weblingo test`; `ForumTests` (`WebLingo.Templates.Tests`)
runs them, then serves the forum on each database, its mail through `SmtpTestServer`, and walks a member's pages: its 5
tests passed on Windows, MySQL and PostgreSQL from the `Databases` downloads. The forum's pages read their own line
breaks, since a Windows checkout gives its files CRLF, so the tests compare pages with their line breaks made LF.

Its writing (part 3), in Markdown: `site/lib/markdown.wlg`, the forum's own renderer, every member's text escaped, links
to http, https, mailto and the forum's own paths only, images only where the settings' `"images"` allows them, nesting
and every search bounded, so that a post renders in time linear in its length; `site/lib/posts.wlg`, a topic started, a
reply, an edit and a deletion, each keeping its topic's, its board's and its author's counts and latest posts, and who
may change a post, its author while its topic is not locked, until part 4's permissions; `site/lib/reading.wlg`, what
is new to a member, the posts after the last they saw and after they joined, and the topics they watch, a watcher
mailed of a reply once until they read the topic again, the schema's version 3 adding `topic_reads` and
`topic_watches`; and `site/lib/writing.wlg` with `site/post/`, the pages, each with a preview, posts and signatures
rendered by `components/post.wasp`. Tested by `tests/writing-tests.wlg` and `tests/markdown-tests.wlg`, and by
`ForumTests`' walk of writing (`WritingAsync`), on all four databases; the pages looked at in a browser, served by
`wasp serve`. The guesses it made are marked in the design document's section 2.

Its permissions and moderation (part 4): `site/lib/permissions.wlg`, each board's permissions for each group, a member
having every permission any of their groups gives, a guest the guests' group's, an administrator all of them, each
request's in its forum (`site.can(board, name)`), applied to every page, `posts.wlg`'s checks among them; and
`site/lib/moderation.wlg` with `site/lib/moderating.wlg`, `site/mod/` and `site/post/report.wasp`: topics locked,
pinned, moved, deleted and restored, others' posts edited, deleted and restored, posts reported, members banned, which
keeps them from signing in, and the moderation log. The schema's version 4 adds `board_permissions`, `bans`, `reports`
and `moderation_log`; `setup.wlg` gives each board its groups' permissions by default, upgrading too. Tested by
`tests/moderation-tests.wlg`, and by `ForumTests`' walk of moderation (`ModerationAsync`), on a second board, the
staff's, on all four databases; the upgrade from version 3, and the pages, tried by hand. Its guesses are marked in the
design document's section 2.

Its administration (part 5), for administrators alone: `site/lib/administration.wlg`, the changes, checked first, and
`site/lib/administering.wlg` with `site/admin/`, the pages: the forum's settings, kept in `settings` as JSON;
categories and boards made, changed and removed, a board's groups' permissions set, a new board given each group's by
default; groups made, renamed and removed, the forum's own four kept; and members' groups, and their addresses confirmed.
No change to the schema. Tested by `tests/administration-tests.wlg`, and by `ForumTests`' walk of administration
(`AdministrationAsync`), on all four databases; the pages looked at in a browser. The logo the design names waits for
part 8, which sends files back. And mail to anyone, `/admin/mail` (1 December 2026, the owner's request): recipients by
address or member's name (`admin.recipientsOf`), each mailed on their own through `mail.wlg`'s `sendWritten`, and
logged; tested by `tests/administration-tests.wlg`, by `ForumTests`' `AdministratorsMailAsync`, on all four databases,
and by the example client's mail that cannot be sent. Every mail the forum sends, sent or not, is recorded in `mail_sent`,
the schema's version 9, and listed in "Mail sent", `/admin/sent` (1 December 2026, the owner's request, "Record Mail
Sent"): `mail.wlg`'s `deliver` records each, a record that fails a warning in the site's log, the mail sent all the
same; never its text. Tested by `tests/mail-tests.wlg` and `ForumTests`, on all four databases. A forum's database made
before needs `setup.wlg` run again to be upgraded.

Its private messages (part 6): `site/lib/messages.wlg`, conversations of a member and up to ten others, the last message
each member has read, and how many are new to them, which the header shows (`site.unread`, counted in `begin`); and
`site/lib/messaging.wlg` with `site/messages/`, the pages: a member's conversations, a new one, and one read, replied to
or left. The schema's version 5 adds `conversations`, `conversation_members` and `messages`. Tested by
`tests/messages-tests.wlg`, and by `ForumTests`' walk of messages (`MessagesAsync`), on all four databases; the pages
looked at in a browser.

Its Markdown editor (the task "WebLingo Forum: MarkdownEditor.Web in the Post Form"): the forms' textareas marked
`data-markdown`, which `site/js/forum-editor.js`, in the layout's head, replaces with MarkdownEditor.Web's
`<markdown-editor>` where the editor's files are in `site/js/markdown-editor`, the form working without them as before;
`setup/copy-editor.wlg` copies them there from MarkdownEditor.Web's checkout, the copy committed with its `LICENSE`,
MIT's (MarkdownEditor.Web's `be093fb`), and named in `THIRD_PARTY_NOTICES.md`: run it again when the editor changes. The renderer reads
MarkdownEditor.Web's extensions: tables, task lists, underline, subscript, superscript and front matter. Tried in a
browser with the copy in a scratch forum: written, bold by Ctrl+B, previewed, posted as Markdown.

Its search (part 7): `site/lib/search.wlg`, the forum's own index of words, `post_words`, the schema's version 6, kept
by `posts.wlg` as a post is written and edited, a topic's title with its first post; and `search.wasp`, the posts with
every word given, on the boards the reader may read, on one of them and by an author where asked (`searchPage` in
`site/lib/pages.wlg`). `setup.wlg` indexes the posts there are, on making and on upgrading. Tested by
`tests/search-tests.wlg`, and by `ForumTests`' walk of search (`SearchAsync`), on all four databases; the page looked at
in a browser.

Its members' files (part 8): `site/lib/uploads.wlg`, a file known by its first bytes, a PNG, JPEG, GIF or WebP picture,
a PDF, a ZIP or UTF-8 text, never by its name, kept in `data/uploads` under 32 random hexadecimal digits, its row in
`uploads`, the schema's version 7, and sent back by `response.sendFile`; a member's avatar on the profile page, shown on
their posts and their page, `/avatar?id=7` (`site/avatar.wlg`); a post's attachments, on a new topic's, a reply's and
an edit's forms, now `multipart/form-data`, a preview keeping none, an edit removing ticked ones, `/attachment?id=12`
(`site/attachment.wlg`) to whoever may read the board; and the forum's logo, on the settings page, `/logo`
(`site/logo.wlg`), in the header. The settings' `"avatarSize"`, `"attachmentSize"`, in kilobytes, and `"attachments"`,
a post's most, each 0 for none, and `"logo"`; `setup.wlg` makes the folder, from where it runs or where `uploads=` says,
and the site's `wasp.config` lets it write it alone. SQLite gives a new row the id after the largest, so that a removed
attachment's id may name the next one. Tested by `tests/uploads-tests.wlg`, and by `ForumTests`' walk of files
(`FilesAsync`), on all four databases.

Its customization (part 9): a client's folder a site over the forum's, its base; `site/lib/hooks.wlg`, the plugins
`plugins/index.wlg` lists, at the events `"post.created"` and `"member.signedUp"` and the filters `"html"` and
`"nav.links"`; the look's files reaching no logic, a text's HTML and the header's links from the request's forum,
`site.html` and `site.links`; `css/custom.css`, `texts/custom.wlg` and `plugins/index.wlg`, empty in the forum's site,
for a client to replace; and an example client, `clients/acme`, with its own stylesheet, texts, plugin, `tea`, and page.
Tested by `tests/hooks-tests.wlg`, and by `ForumTests.TheExampleClientIsServedOverTheForum`, Acme's forum over a copy of
the forum's on SQLite.

Its deployment (part 10): the README's "Deploying it", under IIS by `Scripts/add-wasp-site.wlg`, behind nginx and
Apache through `wasp fastcgi`, and a client's forum; `WebServerTests.NginxServesTheForumFromWaspFastCgi`, the forum
behind nginx; and `WebLingo.Benchmarks --load --site forum`, its pages measured, in the design's section 6, part 10.
It is deployed under IIS on this machine, at `https://forum.wasp.localhost/` from `C:\WWW\forum`, and measured there
(27 November 2026, the design's section 6, part 10, "Under IIS"). Under load (the task "WebLingo Forum: Pages Under Load"), the forum's pages gained 1.4 to 4.6 times from
SQLite's WAL, which `setup.wlg` sets, and English's texts imported statically; what is left, the collector `wasp` runs
with and a topic's view's write, are tasks of their own; a module a page imports while it runs, compiled anew each
request until "Dynamic Imports Joined Once", is compiled once on each worker now, as a component is
(`CompiledPage.Modules`, a `CachedLoader`; `ApplicationTests.AModuleAPageImportsWhileItRunsIsCompiledOnceOnEachWorker`).

Found while writing it: in WebLingo, `s[i]` and a string's `length` took time in proportion to its length, its scalar
values counted from its start each time, so the renderer reads an array of a line's characters (`charsOf` in
`markdown.wlg`). Fixed since, below, "Strings read by their index".

The branch `claude/forum-writing` on GitHub holds part 3 unfinished (`9093b78`), which `main` has whole, in one commit,
instead: it may be deleted there.

The owner's changes of 30 November 2026, each a task of `TO-DO.md`, now in `DONE.md`, and each in
`Documents/weblingo-forum.md`: the forum named WASP Forum, "Powered by WASP", its header as the owner's mockup, a band
of rounded tabs with icons, the page's section lit (`2e46d92`, `4cd17df`); the private messages called so on every
link and page (`413e2ad`); the trail above a page as breadcrumbs (`ce8706d`); the pages denser and their type larger,
17 px, 18 on a phone, the column 1292 px (`de098cd`); the members' list and a member's page for members alone, a guest
sent to sign in (`214a777`, the page with the list a guess, marked so); a topic pinned and locked as a moderator starts
it (`6dc0e5a`); and a board made members only, or opened to guests, by its moderators, through the guests' see and
read (`e9b63ae`, `/mod/board`). Pinning and locking a topic, which the owner asked for too, were there since part 4.
Then, on 1 December 2026, the owner's next tasks: signing up with a member's address tells nobody whose it is, the
member mailed instead (`fcbdcd9`); topics taken off-line and brought back, as deleting and restoring them was called,
and a board taken off-line by an administrator, kept in the settings' `offlineBoards` (`e1a58b6`); and a mail not sent
written to the site's log, no page saying it was sent (`63abcc4`); an administrator's mail to anyone, `/admin/mail`
(`565b71b`); and every mail the forum sends recorded, sent or not, and listed under Administration, Mail sent, the
schema's version 9 (`bf3333d`). "Troubleshoot Sending Emails" is done: the IIS forum sends its mail through Gmail, from
the forum's own address, its password in a file outside the site, passing SPF, DKIM and DMARC (`DONE.md`).

It is served under IIS here, at `https://forum.wasp.localhost/` from `C:\WWW\forum`, by WASP installed from the
beta's release candidate: its site the repository's at `bf3333d` but its own `wasp.config`, which names its mail server,
and its database upgraded to the schema's version 9 by `setup.wlg` (1 December 2026), each copy made with the owner's
yes, the files it replaced, and its database, backed up first. Its log folder, `C:\WWW\forum\data\logs`, has not been
written. The pilot, "WASP Pilot: the Forum in Real Use", ended on 28 November 2026.

The last full suite, on Windows, in Release (25 November 2026, MySQL's and PostgreSQL's tests among them): 3,661 tests
passing, none skipped, with the forum's parts 1 to 7 and strings read by their index. Since, each change was checked by
the tests it could affect: for the forum's of 30 November 2026, `ForumTests`, 7 of 7, on SQLite, SQL Server, MySQL and
PostgreSQL and under nginx, and the forum's own tests, 71 of 71, on Windows; and by CI at `f08f4c6`, passing on
Windows and Linux, the Linux installer's job among them (run 46508548082).

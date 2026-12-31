# WebLingo, WASP, and MaxLingo — Public Release Readiness Assessment

**Assessed:** 2026-12-18, at commit `32e3792`, version `0.26` (`WebLingo.Embed` `0.26.1`), against the live source tree, GitHub Actions CI history, published GitHub repository metadata, installer workflows, and project documentation.

**Scope:** Whether **WebLingo**, **WASP**, and **MaxLingo** are ready to be released to the public, judged under two distinct bars: a **Public Beta / Pre-Release** (explicitly unstable, for early adopters and external testers) and a **General Public Release (1.0 / Production)**. This document is a point-in-time assessment, not kept current; the live state of work stays in `HANDOFF.md` and `TO-DO.md`.

------

## 1. Executive Verdict

**Not ready to publish today — not even as a public beta — without fixing a broken CI pipeline and stale release artifacts first.** However, the underlying engineering is far closer to a public beta than it was at the November 24 production-readiness review (`Documents/production-readiness.md`): **WebLingo and WASP (managed .NET 10)** are **days away from a credible public beta**, **WebLingo and WASP (native `ncs` on Windows x64)** are **close to an experimental beta**, and **MaxLingo** is **ready only as an internal/private preview embedding library**, not yet as a public standalone product or public C-ABI package.

| Deliverable | Public Beta / Pre-Release | General Public Release (1.0 / Production) | Primary Blocker(s) |
|---|---|---|---|
| **WebLingo CLI & WASP (Managed .NET 10 — Windows, Linux, macOS)** | **Almost ready** (blocked by CI + publishing) | **Not ready** | 14 consecutive failing CI runs on `main` since `4020690`; zero published GitHub releases; stale `Installers/release-notes.md`; no 1.0 compatibility policy, trademark clearance, external pilot, or code signing. |
| **WebLingo CLI & WASP (Native `ncs` — Windows x64)** | **Conditional / Experimental beta** | **Not ready** | Not built by CI (`ncs` is private); DB drivers (`postgresql:`, `mysql:`, `sqlserver:`) and IIS ANCM only verified against mocks, not live servers; unsigned binaries; no `win-x86` native build. |
| **WebLingo CLI & WASP (Native `ncs` — macOS arm64 / x64)** | **Not ready** | **Not ready** | Windows-hosted cross-built archives (`weblingo-0.26-osx-*-native.tar.gz`) have not yet been executed on a Mac; macOS `x64` native earlier lacked an `x86_64` `libssl.3.dylib` slice for `23-network.wlg`; unnotarized. |
| **WebLingo CLI & WASP (Native `ncs` — Linux)** | **Not started** | **Not started** | Deferred (`TO-DO.md`, Part 8) until `ncs` targets Linux. |
| **MaxLingo Managed Embedding (`WebLingo.Embed` NuGet `0.26.1`)** | **Preview-ready** (needs publishing + docs) | **Not ready** | Distributed only to local sibling `LocalPackages` folders; not published to NuGet.org or GitHub Releases; no standalone user manual or API stability guarantee; no shared global scope across scripts yet. |
| **MaxLingo Native Embedding (`maxlingo.dll`, C / Delphi 13)** | **Not ready** | **Not ready** | Built with .NET 10 NativeAOT rather than self-hosted `ncs` (`ncs` lacks `win-x86`); C ABI v1 / Delphi wrapper lacks retained script callbacks (`MaxLingoFunction` / `Call`); Windows-only verified (no Linux/macOS `.so`/`.dylib` CI or tests); no public release package or installer. |
| **MaxLingo Standalone CLI (`maxlingo` / `.maxl` / `.maxb`)** | **Not built** | **Not built** | Approved in `Documents/maxlingo.md`, but no `maxlingo` executable, `.maxl`/`.maxb` CLI dialect, `maxlingo.config`, installers, manuals, or editor grammars exist yet. |

------

## 2. What Is Already Strong

Compared against the 24 November 2026 baseline (`Documents/production-readiness.md`), nearly every technical gap identified for WASP and WebLingo has been closed on `main`:

- **Complete language, bytecode, and VM (`M0.6`–`M0.26`):** The entire specification roadmap is implemented across 43 source projects, 12 test projects, and 1 benchmark project (56 projects total in `WebLingo/WebLingo.slnx`), building cleanly in Release with `TreatWarningsAsErrors=true`. The language covers lexical scoping, closures, classes, exceptions, `async`/`await`, modules, `using`, context-aware `.wasp` templates (includes, components, layouts), WLBC `.wlb` verified bytecode, DAP debugging (scripts, pages, running sites, conditional breakpoints), and 21 `std:*` modules plus `windows:com`.
- **Managed and native parity from one source tree:** Parts 1–7 of `Documents/unifying-managed-and-native.md` are complete on `main`. Both managed (.NET 10) and self-hosted native (`ncs`, zero CLR/GC/JIT) binaries compile from the same C# sources with `WebLingo.Data.Native` providing pure Native C# drivers for SQLite, PostgreSQL v3.0, MySQL v10, and SQL Server TDS 7.4, plus IIS `AspNetCoreModuleV2` out-of-process hosting in `WebLingo.Hosting.Standalone`.
- **Verified native VM performance (`Perf 10`):** As documented in `Documents/BENCHMARKS.md`, the self-hosted native VM improved by 5.1× over `Perf 1`, running the 6-workload comparative suite in 518.4 ms total — faster than Lua 5.4.2 (549.6 ms), 3.0× faster than CPython 3.14.7 (1,568.0 ms), and close to Node.js `--jitless` (417.5 ms).
- **WASP security and operational hardening:** Every engineering recommendation from `Documents/security-review.md` and `Documents/production-readiness.md` (except the deferred 1.0 compatibility policy) is implemented and covered by tests: default security headers, refusal of sensitive files (`.db`, `.sql`, `.bak`, `.log`, `.env`, config files in any subfolder), CSRF protection, structured request/error logging (`std:log`), per-site file/network/COM/env capabilities, request limits (timeout, instructions, memory, HTTP arrival/header limits, fair worker quantum, reload drain), reload leak checks (`GenerationsLetGoTests`), and documented multi-site process isolation (`Documents/wasp-user-manual.md`, section 19, and `SECURITY.md`).
- **Load, soak, and real-application validation:** `Examples.wasp/WebLingoForum` is a complete multi-page application running on all four databases, exercised by automated tests (`ForumTests`) and by the owner's live IIS HTTPS trial (`HANDOFF.md`). Managed WASP passed load and 3-hour soak-with-reloads testing on the standalone server, IIS, and Linux FastCGI behind nginx.
- **Documentation, licensing, and project hygiene:** `LICENSE` (MIT), `THIRD_PARTY_NOTICES.md`, `SECURITY.md` (with GitHub private vulnerability reporting enabled), `CONTRIBUTING.md`, GitHub issue forms, 17 documents in `Documents/` (including full Language, Standard Library, and WASP manuals), 26 verified `Examples.wlg` scripts, 4 `Examples.wasp` sites, and editor support for VS Code, Visual Studio, and Notepad++ are all in place.
- **Automated cross-platform packaging (managed):** `.github/workflows/release.yml` builds 18 managed packages (12 Windows ZIPs, 4 Linux `.tar.gz`/`.deb` packages, 2 macOS `.tar.gz` archives) with `SHA256SUMS` and draft release creation. Both `linux-installer` and `macos-installer` smoke-test jobs are currently passing on GitHub Actions.
- **MaxLingo embedding foundation (`WebLingo.Embed`):** A clean, MIT-licensed, zero-third-party-dependency embedding engine exists with 10 statically registered sandboxed `std:*` modules, virtual host modules, host callbacks, retained script function handles (`MaxLingoFunction` / `MaxLingoEngine.Call`), run-scoped cancellation, budgets/timeouts, WLBC round-tripping, a managed AnyCPU `net10.0` NuGet package (`0.26.1`), and a verified v1 C ABI (`Bindings/C/maxlingo.h`) + Delphi 13 Win32/Win64 wrapper (`Bindings/Delphi/MaxLingo.pas`, `12/12` passing on `dcc32` and `dcc64`).

------

## 3. Blockers Before Any Public Beta Release (WebLingo & WASP)

These issues directly affect what a public tester downloads, builds, or sees on GitHub today and must be resolved before announcing even a public beta:

### 3.1 CI on `main` Has Failed for 14 Consecutive Runs Across All Three Platforms

The last green `Build and test` workflow run on `main` was run `47491876550` at commit `dfcd6a4` (2026-12-05). Every push since the managed/native unification merge (`4020690` on 2026-12-06 through `32e3792` on 2026-12-18 — 14 consecutive runs) has failed in `dotnet test WebLingo.slnx` on `windows-latest`, `ubuntu-latest`, and `macos-latest` (even though `linux-installer` and `macos-installer` jobs pass). Inspection of the GitHub check-run annotations across the last 8 runs plus local reproduction on Windows identified three concrete causes:

1. **Managed cold-start / JIT latency regression tripping `ARequestsLimitsAreTheConfigurations` on Windows, Linux, and macOS:** Both `WaspServeTests.ARequestsLimitsAreTheConfigurations` and `StandaloneWaspServeTests.ARequestsLimitsAreTheConfigurations` fail across all three CI platforms and reproduced locally on Windows (`StandaloneWaspServeTests` failed against `32e3792`). Direct probing of `wasp.exe serve --host standalone` on `counts.wasp` showed the first request taking **1,255 ms** and returning `error WL3003: The request took longer than 0.5 seconds` instead of `error WL3003: The program ran 50000 instructions`, while the second request completed in **15 ms** with the expected 50,000-instruction error. Expanding `WebLingoVirtualMachine.Execution.Run` with inlined fast paths and superinstructions in `709ccc1` significantly increased .NET RyuJIT compilation cost on first/tiered execution. That is both a test failure and a real managed cold-start latency issue for sites with sub-second request timeouts.
2. **Loopback socket timeouts in `WebLingo.Native.Tests` on `windows-latest`:** Almost every Windows CI run fails in one or more of `NativePostgreSqlTests`, `NativeSqlServerTests`, `NativeMySqlTests`, or `NativeIisAncmTests` with `WebLingoDatabaseException: the database cannot be opened: Unable to read data from the transport connection: A connection attempt failed because the connected party did not properly respond after a period of time` (or `HttpClient.Timeout of 15 seconds`). Because these tests pass locally when less contended (`76/76`), the failures point to tight socket/connect timeouts or thread-pool contention in the in-process mock wire servers when `dotnet test` executes all 12 test assemblies concurrently on GitHub's Windows runners.
3. **Timing sensitivity in `QuantumTests` on `ubuntu-latest`:** `QuantumTests.APageThatComputesYieldsItsWorker_TheOthersAnsweredMeanwhile` and `WithoutAQuantumAPageThatComputesHoldsItsWorker` repeatedly fail on Ubuntu CI returning HTTP `503` instead of `200` (they passed `4/4` locally on Windows), indicating that the 3-second request timeout and 200 ms delay race with JIT compilation and CPU contention on Linux CI runners.

Shipping a public beta while the repository's own public CI badge/Actions tab shows 14 consecutive red builds undermines confidence and blocks `.github/workflows/release.yml` (whose `test` gate is part of every tagged release).

### 3.2 Zero Public Releases Exist While `README.md` Points Users to Them

Querying the GitHub Releases API for `optimax/WebLingo` returns **0 published releases**. Tag `v0.26` still points to `a4fe7de` (30 November 2026), whose draft pre-release has 16 Windows+Linux managed packages only (no macOS, no December fixes, no native builds, no MaxLingo) and was never published. Meanwhile, `README.md` instructs visitors to download WebLingo from the Releases page (`https://github.com/optimax/WebLingo/releases`), which currently appears empty. `TO-DO.md` already captures the pending owner decisions under `Publish Beta Release` (Q1: cut `v0.27` vs. re-tag `v0.26`; Q2: managed-only vs. managed + native packages).

### 3.3 `Installers/release-notes.md` and `Documents/marketing-plan.md` Are Stale

`Installers/release-notes.md` still reflects the 30 November state: it states "A native runtime comes later", claims WebLingo is "Faster than CPython at loops, slower at most else, and currently far slower than Node.js", omits the unified native `ncs` packages (`WebLingo-0.26-win-x64-native.zip`, `weblingo-0.26-osx-*-native.tar.gz`), and does not mention December changes or MaxLingo. Publishing a release without refreshing `Installers/release-notes.md` and `Documents/beta-release.md` will mislead testers.

### 3.4 Native Packaging Verification and Reproducibility Gaps

If native `ncs` archives are included in the public beta:

- **No CI builds for native binaries:** Because `ncs` resides in a separate private repository, GitHub Actions cannot build or test the native packages; they must be produced manually on Windows via `Installers/Windows/package-native.bat` and manually merged into `SHA256SUMS` on the GitHub release.
- **Cross-built macOS native archives are untested on macOS:** The Windows-hosted macOS native archives (`weblingo-0.26-osx-arm64-native.tar.gz` and `weblingo-0.26-osx-x64-native.tar.gz`) were verified structurally on Windows (Mach-O headers, tar permissions, `LC_CODE_SIGNATURE`), but have not been extracted and executed on an actual Mac. Earlier Mac-built `osx-x64` native testing also noted that `23-network.wlg` needed an `x86_64` `libssl.3.dylib` slice.
- **No native Linux or Windows x86 packages:** Native Linux is deferred (`TO-DO.md`, Part 8), and `ncs` is 64-bit only (no native `win-x86`). Release notes must state clearly which architectures are managed-only vs. native.

### 3.5 Unsigned Windows Binaries and Unnotarized macOS Archives

Windows executables are unsigned (triggering SmartScreen warnings and blocked outright on Windows 11 systems with Smart App Control enabled), and macOS archives are ad-hoc signed and unnotarized (requiring `xattr -dr com.apple.quarantine`). For a **public beta**, this is acceptable if documented prominently (as `Installers/macOS/readme.md` already does for macOS), though it will still create friction on Windows.

------

## 4. Specific Gaps for MaxLingo

MaxLingo is at an **earlier maturity stage** than WebLingo and WASP, and its three surfaces should be evaluated separately:

1. **Standalone MaxLingo does not exist yet (`Documents/maxlingo.md`):** Although the name (`MaxLingo`), CLI executable (`maxlingo` / `maxlingo.exe`), source extension (`.maxl`), and bytecode extension (`.maxb`) were approved, none of the standalone CLI, `.maxl`/`.maxb` file handling, `maxlingo.config`, standalone installers, editor syntax grammars (`Editors/VSCode`, `Editors/NotepadPlusPlus`), or standalone user manual have been implemented. Searching `WebLingo/src/` confirms `.maxl` appears only as a default virtual filename string inside `WebLingo.Embed`.
2. **Managed embedding (`WebLingo.Embed` `0.26.1`) is close to a public preview, not yet packaged for the public:** The managed AnyCPU `net10.0` NuGet package is cleanly engineered (MIT, zero third-party NuGet dependencies, 19 bundled assemblies, retained callbacks, run-scoped `Cancel()`, 19/19 tests passing), but it is only packed locally for sibling repositories (`WebLingo/pack-embed.ps1`). It is not built by `.github/workflows/release.yml`, not published to NuGet.org or GitHub Releases, has no standalone public documentation (only the brief package `README.md` and the C-ABI spec), and does not yet support shared global scope across multiple script executions (a common need for browser-like or multi-script hosts).
3. **Native C-ABI embedding (`maxlingo.dll`, `Bindings/C/maxlingo.h`, `Bindings/Delphi/MaxLingo.pas`) is not ready for public release:**
   - **Toolchain contradiction with the self-hosted goal:** `WebLingo/build-embed.ps1` builds `maxlingo.dll` using **.NET 10 NativeAOT** (5.46 MB Win64, 4.75 MB Win32), not self-hosted `ncs`. The practical reason today is that `ncs` only targets 64-bit platforms and cannot produce the `win-x86` DLL required by 32-bit hosts such as 32-bit Delphi applications; switching `maxlingo.dll` to self-hosted `ncs` requires deciding whether 32-bit Windows support is dropped or added to `ncs`, and implementing a C-ABI export build path in `ncs`.
   - **API parity gap between managed C# and C/Delphi ABI:** Commit `f81fbb6` added retained script callbacks (`MaxLingoFunction`, `MaxLingoEngine.Call`, `GetArgFunction`, `ReturnFunction`) to the managed C# `WebLingo.Embed` API, but the C ABI (`MaxLingoExports.cs`, `Bindings/C/maxlingo.h`) and Delphi wrapper (`Bindings/Delphi/MaxLingo.pas`) only added the `MAXLINGO_KIND_FUNCTION = 8` enum value — native C and Delphi hosts cannot yet retain or invoke script callbacks.
   - **No cross-platform verification or public distribution:** `maxlingo.dll` has only been built and tested on Windows (`win-x64` and `win-x86`). Linux `.so` and macOS `.dylib` NativeAOT builds have never been built or tested in CI or locally, and `.github/workflows/release.yml` does not package `maxlingo.dll`, `maxlingo.h`, or `MaxLingo.pas`.

------

## 5. Additional Gaps Before a General / 1.0 Public Release

Even after a public beta ships cleanly, the following gaps remain before WebLingo, WASP, or MaxLingo should be declared production-ready / 1.0:

1. **No frozen 1.0 scope or compatibility policy:** `TO-DO.md` explicitly keeps `A 1.0 Scope and a Compatibility Policy` as `[DEFER]`. Language semantics, standard library signatures, `wasp.config`, WLBC bytecode, `WebLingo.Embed` / `maxlingo.dll` ABI, and the native module ABI can all still change incompatibly between releases.
2. **Trademark clearance:** The informal search in `Beta Release, Part 5` found that OpenText Livelink / Content Server already uses the name "WebLingo" for its server-side HTML template language (`HANDOFF.md`). The owner deferred legal clearance and trademark registration until before a wider public launch (`Documents/beta-release.md`, section 3.5; `Documents/marketing-plan.md`, section 4).
3. **Live database and live IIS verification for the native (`ncs`) runtime:** While managed WASP was tested against live SQLite/PostgreSQL/MySQL/SQL Server and live IIS 10, the pure Native C# drivers (`NativePostgreSql`, `NativeMySql`, `NativeSqlServer`) and native IIS `AspNetCoreModuleV2` hosting have only been verified against in-process mock wire servers and mock ANCM harnesses (`HANDOFF.md`). Before recommending native WASP for real deployments, every native driver should pass `ForumTests` against live database servers and native `wasp.exe` should be verified under live IIS 10.
4. **External pilot and public issue triage:** `optimax/WebLingo` currently has `0` open issues, empty GitHub repository topics, no `weblingo.dev` website or live WebLingo Forum demo, and no external tester feedback yet (`Documents/marketing-plan.md`, sections 4–5). `CONTRIBUTING.md` does not yet accept pull requests because contribution governance/licensing is undecided.
5. **Code signing and Apple notarization:** Public general availability on Windows and macOS requires code-signed Windows binaries (for SmartScreen and Smart App Control) and Developer ID signing + Apple notarization for macOS archives.
6. **Deferred platform and runtime features:** Native Linux `ncs` builds (`TO-DO.md`, Part 8), built-in TLS in `wasp serve` (currently requires a reverse proxy for HTTPS), native module ABI versioning/contract (`TO-DO.md`, M0.27 option d), async disposal on request cancellation (open question 5), FFI and layout sections (owner's M0.27 selections `e`, `g`), and real-world testing of VS Code / Visual Studio extensions on clean machines.

------

## 6. Prioritized Path to Release

### Tier 1 — Unblock a Public Beta of WebLingo & WASP (Short-Term)

1. **Restore green CI on `main` across Windows, Linux, and macOS:**
   - Profile and reduce managed cold-start JIT time in `WebLingoVirtualMachine.Execution.Run` (for example by splitting cold/fallback switch arms into `[MethodImpl(MethodImplOptions.NoInlining)]` helpers so RyuJIT compiles the hot dispatch loop quickly) and verify `ARequestsLimitsAreTheConfigurations` passes reliably under both Kestrel and standalone hosts on all three OSes.
   - Fix the loopback mock-server timeouts in `WebLingo.Native.Tests` on Windows CI (raise connect/read timeouts or serialize/reduce thread-pool pressure in the mock listeners) and stabilize `QuantumTests` on loaded Linux runners.
2. **Resolve `Publish Beta Release` (`TO-DO.md` Q1 and Q2) and publish on GitHub:**
   - Cut a fresh `0.27` beta (`v0.27`) from green `main` (retiring the stale unpublished `v0.26` draft from `a4fe7de`).
   - Ship the 18 CI-built managed packages first (or add `WebLingo-0.27-win-x64-native.zip` labeled experimental, holding back the cross-built macOS native archives until executed on a Mac).
   - Refresh `Installers/release-notes.md` and `Documents/beta-release.md` to reflect December improvements, macOS managed support, and accurate managed vs. native benchmark numbers.
   - Verify the published release assets against `SHA256SUMS` and add GitHub repository topics so the public repo landing page matches `README.md`.

### Tier 2 — Ready MaxLingo for a Public Beta (Medium-Term)

1. **Decide MaxLingo's native build strategy:** Confirm whether `maxlingo.dll` ships as NativeAOT (supporting Win32 + Win64 + Linux + macOS immediately) or waits for/targets self-hosted `ncs` (requiring a decision on 32-bit Windows support).
2. **Finish ABI parity and packaging:** Expose retained script callbacks (`MaxLingoFunction` / `Call`) through `MaxLingoExports.cs`, `Bindings/C/maxlingo.h`, and `Bindings/Delphi/MaxLingo.pas`; add CI jobs for `WebLingo.Embed` packing and cross-platform shared library builds; publish `WebLingo.Embed` to NuGet.org (as a pre-release) and attach `maxlingo` C/Delphi binding bundles to GitHub Releases; write a concise MaxLingo Embedding Guide.
3. **Implement standalone MaxLingo (if releasing as a standalone language):** Build the `maxlingo` CLI, `.maxl`/`.maxb` support, `maxlingo.config`, editor grammars, and standalone docs per `Documents/maxlingo.md` before announcing MaxLingo beyond embedding hosts.

### Tier 3 — Path to General / 1.0 Public Release

1. Run a private/public beta cycle with external testers (including live IIS 10 and live PostgreSQL/MySQL/SQL Server runs on native `ncs`, plus real Mac execution of cross-built macOS native archives).
2. Complete trademark clearance for the WebLingo name, acquire Windows code-signing and Apple Developer ID/notarization credentials, and publish a frozen 1.0 compatibility policy (language, stdlib, `wasp.config`, WLBC, `WebLingo.Embed`, and native module ABI).
3. Stand up `weblingo.dev`, a live WebLingo Forum demo, and contribution governance before a broad public 1.0 announcement.

------

## 7. How This Assessment Was Conducted

- **Repository state:** Audited at commit `32e3792` on `main` (2026-12-18).
- **Documents and configuration inspected:** `README.md`, `LICENSE`, `SECURITY.md`, `CONTRIBUTING.md`, `THIRD_PARTY_NOTICES.md`, `implementation.md`, `HANDOFF.md`, `TO-DO.md`, `DONE.md`, `WebLingo/Directory.Build.props`, `.github/workflows/build.yml`, `.github/workflows/release.yml`, `Installers/release-notes.md`, `Documents/production-readiness.md`, `Documents/security-review.md`, `Documents/beta-release.md`, `Documents/maxlingo.md`, `Documents/maxlingo-embedding-abi.md`, `Documents/BENCHMARKS.md`, and `Documents/marketing-plan.md`.
- **Live GitHub inspection:** Queried GitHub API endpoints for `optimax/WebLingo` repository metadata, published releases, recent `build.yml` workflow runs (last 20 runs), and exact check-run failure annotations for runs `47622339192` through `50221170616`.
- **Targeted local verification (Windows x64):** Reproduced `StandaloneWaspServeTests.ARequestsLimitsAreTheConfigurations` locally (`1 passed / 1 failed`), ran `QuantumTests` locally (`4/4 passed`), and probed standalone `wasp.exe serve` directly on `counts.wasp` (measuring 1,255 ms cold first request vs. 15 ms warm second request).
- **Not run for this assessment:** The full 3,900+ test suite, native `ncs` rebuild/packaging, live macOS/Linux execution, and live external database/IIS servers were not re-executed; historical results for those come from `HANDOFF.md` and live GitHub Actions logs.

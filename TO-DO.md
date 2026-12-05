# TO-DO WebLingo

> **IMPORTANT**: Follow the instructions found in [`TO-DO-INSTRUCTIONS.md`](TO-DO-INSTRUCTIONS.md).

## [IDLE] Unify Managed and Native WebLingo with Full Functional Parity

Owner's goal (2026-12-05): deliver both managed (.NET 10) and native (self-hosted `ncs`) WebLingo+WASP from the exact same source in this repository, with full parity across CLI, WASP, HTTP, FastCGI, IIS out-of-process hosting, standard library modules, `windows:com`, and all four database providers (`sqlite`, `postgresql`, `mysql`, `sqlserver`). Architecture, parity matrix, and phased plan: `Documents/unifying-managed-and-native.md`. Parts 1 to 7 below implement it in order; Part 8 (native Linux and macOS) is deferred below `# END-OF-TO-DO` until `ncs` supports those targets.

2026-12-05: waits for Parts 1 to 7 below.

## Unify Managed and Native, Part 1: Dual-Build Core, Runtime, VM, and Standard Library Modules

`Documents/unifying-managed-and-native.md`, section 4, Part 1: add MIT `#if !NATIVE_CSHARP` lifetime shim (`WebLingo.Core/NativeLifetimeShim.cs`), enable `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in `Directory.Build.props`, port explicit lifetime ownership and `Perf 1–10` VM/heap optimizations (`WebLingoHeap.cs`, `WebLingoVirtualMachine.cs`, `WebLingoVirtualMachine.Threaded.cs`), and add `#if NATIVE_CSHARP`-guarded `WebLingoNativeModuleEntry.cs` and 22 `NativeModuleEntry.cs` shims across `WebLingo.StdLib*` and `WebLingo.Windows.Com`. Verify Release build (`0 warnings / 0 errors`), `WebLingo.Architecture.Tests` (`PortabilityTests`, `DependencyTests`, `ThirdPartyNoticesTests`), and core/runtime/VM tests.

## Unify Managed and Native, Part 2: Unified Platform, Hosting, CLI, WASP, Native Build Script, and Native Test Suite

`Documents/unifying-managed-and-native.md`, section 4, Part 2: merge `WebLingo.Platform.Native` into `WebLingo.Platform.DotNet` (preserving `UnixProcessCapture.cs` and `SocketsHttpHandler` under `#if !NATIVE_CSHARP`) and `WebLingo.Hosting.Native` into `WebLingo.Hosting.DotNet`; unify `WebLingo.Hosting*`, `WebLingo.Cli`, and `WebLingo.Wasp.Cli` (keeping `WebLingo.Hosting.AspNetCore` and `--host aspnetcore` under `#if !NATIVE_CSHARP`); add `WebLingo.Data.Native` (`NativeDatabases.cs` + `NativeSqlite.cs`), portable zero-hardcoded-path `WebLingo/build-native.ps1`, `WebLingo/package-native.ps1`, and `WebLingo/tests/WebLingo.Native.Tests`. Build all 27 native binaries with self-hosted `ncs.exe` and pass all CLR + native test suites.

## Unify Managed and Native, Part 3: Native PostgreSQL Wire-Protocol Driver (`postgresql:`)

`Documents/unifying-managed-and-native.md`, section 4, Part 3: implement pure Native C# PostgreSQL wire protocol v3.0 driver (`NativePostgreSql.cs` in `WebLingo.Data.Native`) over `TcpClient`/`SslStream` supporting TLS (`SSLRequest`), cleartext/MD5/SCRAM-SHA-256 auth, extended query protocol with `@name` to `$1` parameter rewriting, all WebLingo types, `RETURNING`, transactions and isolation levels, error formatting matching `PostgreSqlTests`, connection pooling, and `IWebLingoConnectionGate`. Verify both CLR and native `weblingo.exe`/`wasp.exe` against in-process wire-protocol server tests (and real PostgreSQL when present).

## Unify Managed and Native, Part 4: Native MySQL Wire-Protocol Driver (`mysql:`)

`Documents/unifying-managed-and-native.md`, section 4, Part 4: implement pure Native C# MySQL protocol driver (`NativeMySql.cs` in `WebLingo.Data.Native`) over `TcpClient`/`SslStream` supporting `HandshakeV10`, TLS (`SSLRequest`), `mysql_native_password` and `caching_sha2_password` auth, `COM_QUERY` and prepared statements (`COM_STMT_PREPARE`/`COM_STMT_EXECUTE`/`COM_STMT_CLOSE`) with `@name` to `?` parameter rewriting, all WebLingo types, `LAST_INSERT_ID()`, transactions and isolation levels, error formatting matching `MySqlTests`, connection pooling, and `IWebLingoConnectionGate`. Verify both CLR and native `weblingo.exe`/`wasp.exe` against in-process wire-protocol server tests (and real MySQL when present).

## Unify Managed and Native, Part 5: Native SQL Server Wire-Protocol Driver (`sqlserver:`)

`Documents/unifying-managed-and-native.md`, section 4, Part 5: implement pure Native C# TDS 7.4 driver (`NativeSqlServer.cs` in `WebLingo.Data.Native`) over `TcpClient`/`SslStream` supporting `PRELOGIN` + TDS-framed TLS, `LOGIN7` with SQL auth and Windows SSPI Integrated Security via `secur32.dll`, `SQL_BATCH` and `sp_executesql` RPC with typed `@name` parameters, `COLMETADATA`/`ROW`/`NBCROW` decoding for all WebLingo types, `OUTPUT INSERTED.*`, transactions and isolation levels, error formatting matching `SqlServerTests`, connection pooling, and `IWebLingoConnectionGate`. Verify both CLR and native `weblingo.exe`/`wasp.exe` against in-process TDS wire-protocol server tests (and real SQL Server when present).

## Unify Managed and Native, Part 6: Native IIS Out-of-Process Hosting (`wasp serve` under ANCM)

`Documents/unifying-managed-and-native.md`, section 4, Part 6: extend `WebLingoHttpServer`, `WebLingoWaspStandalone`, and `WebLingoWaspCommandLine` to run directly under IIS's `AspNetCoreModuleV2` (`hostingModel="outofprocess"`): listen on `127.0.0.1:<ASPNETCORE_PORT>`, enforce `MS-ASPNETCORE-TOKEN`, strip `ASPNETCORE_APPL_PATH`, handle `/LM/W3SVC/...` physical paths, trust ANCM forwarding headers, handle ANCM graceful shutdown, and print `WASP serving under IIS ({environment}).`. Verify with automated ANCM simulation tests on both CLR and native `wasp.exe`.

## Unify Managed and Native, Part 7: Unified Windows Packaging, Full Parity Verification, and Handoff

`Documents/unifying-managed-and-native.md`, section 4, Part 7: integrate native Windows x64 packaging into `Installers/Windows` (alongside managed zips) and `WebLingo/package-native.ps1`, run the complete CLR + self-hosted native parity test matrix (`dotnet test WebLingo.slnx`, `Examples.wlg`, `Examples.wasp`, `WebLingoForum`, HTTP, FastCGI, IIS ANCM, DAP debugger, all 4 `std:db` providers, `windows:com`, outside-repo package smoke verification), and update `implementation.md`, `HANDOFF.md`, `TO-DO.md`, and `DONE.md`.

# TO-DO WASP Forum

## [IDLE] BETA Release for Testers

The owner's request, 28 November 2026: "I want you to help me finish up so that WebLingo and WASP could be released to beta testers." What a beta is, where it stands, its parts and what its testers are told: `Documents/beta-release.md`. Its parts are the tasks "Beta Release, Part 1" to "Part 5" below. Added by Claude, 2026-11-28.

2026-11-28 (Claude): waits for its parts.

## [QUESTION] [IDLE] Beta Release, Part 5: The Release

`Documents/beta-release.md`, section 3, part 5: the name checked, the tag made, the release drafted with its packages, checksums and notes, and published by you. It waits for parts 1 to 4. Added by Claude, 2026-11-28.

Q1: Whether the name is checked before the release (the specification, section 12.3, "Trademark and naming"):

- (a) Before it: I search the web, and the trademark registers I can reach, for products and marks named WebLingo, and write here what I find for you to judge, not as legal advice; the searches send only the name.
- (b) Not for the beta, which goes to testers you choose: before a wider launch.

I recommend (a): the repository is public already, and a renaming costs more the more people use the name.

A1: (a)

2026-11-28 (Claude): A1 (a) taken: the name checked by web searches for "WebLingo", the USPTO's trademark search, WIPO's Global Brand Database, which holds the EU's and many countries' registers, and the domains' public records. What I found, for you to judge, not legal advice:

- No live trademark WEBLINGO in either register. The only one, a US application of 1996 for document and workflow software, by Odesta Systems, Livelink's maker, was abandoned in 1997 (serial 75069202).
- OpenText's Livelink, now its Content Server, calls its server-side templates "WebLingo" files: HTML with OScript embedded, "similar to ASP, PHP and Perl", as a Livelink developer's site describes them. The same name for the same kind of thing, in another product, unregistered.
- Others using it, none a language: web-design firms in the UK (Weblingo Ltd) and Australia (weblingo.com.au), Weblingo LLC (weblingo.co), whose terms claim its marks without naming a registration, a South African translation firm (Web-lingo), and a few small GitHub projects, website translators.
- Marks of LINGO alone are registered in software's classes, 9 and 42, in several countries.
- Domains: `weblingo.dev` was registered on 12 November 2026, the day WebLingo got its name, which I take to be yours; `weblingo.com` is someone's since 2001, `weblingo.org` since April 2026.

The release waits for part 2's workflow tried, part 4, and your answer here; its tag is then pushed with your go-ahead.

Q2: Whether the beta goes out named WebLingo:

- (a) Yes: no registration stands in the way; a lawyer's clearance, and whether to register the mark yourself, come before a wider launch.
- (b) Not yet: a lawyer's clearance first, the release waiting for it.
- (c) Renamed first: a name you choose, everything renamed before any tester has it, as WebScript was.

I recommend (a): nothing registered conflicts, the testers are ones you choose, and Livelink's templates, the closest use, are the one to weigh before a wider launch.

A2: (a)

2026-11-28 (Claude): your A2 (a) taken: the name kept for the beta, recorded in the specification's section 12.3 and its register, and `Documents/beta-release.md` (`f2af94f`). Waits for part 2's run by hand and part 4; then I ask your go-ahead to push the tag `v0.26`, which makes the draft release you read and publish.

2026-11-29 (Claude): part 2 is done, its run's 2 MB found and fixed ("One Build Number for a Run of the Packages", `3508093`, pushed). Waits for part 4.

2026-11-29 (Claude): installing the release candidate found two faults, both fixed on `main`, not pushed: WASP's `iis-install.wlg` waited for the `weblingo` running it (`a953dd3`), and the VM called a joined module's native members' built-ins by the module's own count, which broke `iis-install.wlg`'s COM objects after its `Module.import("./iis.wlg")` (`cafba79`); and, once that was fixed, the classes such a module tells its native modules were freed by the collector (`0f6dfde`). And, at your request, WASP's zips have `Install WASP.bat`, which installs WASP by a double-click (`0d59f38`). The candidate's zips are made again from `0d59f38`, and their `Install WASP.bat` was run here, its elevation left out, on `iis-install.wlg`'s IIS path with its administrator-only calls replaced, before you install them.

2026-11-29 (Claude): part 4 is done; `main` pushed at your word (`a4fe7de`), CI passing on Windows and Linux, the Linux installer's job among them. Waits for your go-ahead to push the tag `v0.26`, at `a4fe7de`, which makes the draft release you read and publish.

2026-11-30 (Claude): the tag `v0.26` pushed at your word, at `a4fe7de`. The release's run (Release, run 46377216035) passed every job: the version checked against the tag, every package made on GitHub's Windows and Linux machines from the tagged commit alone, the Linux ones installed, run and removed, and the draft pre-release made, "WebLingo 0.26, a beta", with its 16 packages, `SHA256SUMS` and its notes, `Installers/release-notes.md`. The build's run on the tag passed too. A draft is seen only by the repository's owner, so I have not seen it myself.

Q3: Whether the draft release is published as it is:

- (a) Published by you as it is: on the repository's Releases page, open the draft "WebLingo 0.26, a beta", read its notes, its 16 packages and `SHA256SUMS`, and press "Publish release"; it stays marked a pre-release. Then answer "done", and I record it in `HANDOFF.md` and close the beta's tasks.
- (b) Changed first: write in A3 what to change, in its notes or its packages; I change it in the repository, and the release is made again from a new commit, the draft deleted by you and the tag moved, which needs your go-ahead to push.
- (c) Not now: the draft kept unpublished, the testers waiting for it.

I recommend (a): every job passed, and the packages are made from `a4fe7de`, the commit part 4's candidate was tried at but for the handoff it adds.

A3: (a)

2026-11-30 (Claude): your A3 (a) taken. At 18:12 UTC the release was not published yet: GitHub's API lists no release
of the repository, and the tag's page shows only the tag, `v0.26`, with its message. So the task waits for you to
publish it.

**Q4: Whether you publish the draft now:**

- (a) Now: on the repository's Releases page, https://github.com/optimax/WebLingo/releases, open the draft "WebLingo
  0.26, a beta", press "Edit", leave "Set as a pre-release" ticked, and press "Publish release". Then answer "done": I
  check that it is public, that its 16 packages and `SHA256SUMS` download and match, record it in `HANDOFF.md`, and
  close the beta's tasks.
- (b) Later: the draft kept as it is, unpublished, the testers waiting for it.

I recommend (a): nothing in the draft waits on me, and the testers wait for it.

A4: (a)

# END-OF-TO-DO

## [DEFER] Unify Managed and Native, Part 8: Native Linux and macOS Targets

`Documents/unifying-managed-and-native.md`, section 4, Part 8: once `ncs` supports Linux (`x64`/`arm64`) and macOS (`arm64`/`x64`), enable `UnixProcessCapture.cs` in native Unix builds and add native archive outputs to `Installers/Linux/package.sh` and `Installers/macOS/package.sh`. Deferred until `ncs` targets Linux and macOS.

## [DEFER] A 1.0 Scope and a Compatibility Policy

Production needs a WebLingo whose sites keep working from one version to the next (`Documents/production-readiness.md`, section 3.1). Write what a 1.0 freezes, the language, the standard modules, `wasp.config`, WLBC and the native modules' contract, and how later versions keep it: deprecations, versions, and what may break only at a 2.0. Added by Claude, 2026-11-24, at the owner's request ("Turn all of its recommendations into actionable TO-DO items"), `Documents/production-readiness.md`'s recommendation 12.

Deferred: nothing is frozen until the owner says the work is done (the owner's word, 16 November 2026). Taken up when they do.

## [DEFER] IIS Running WebLingo's Own Server

What "M0.23: A Standalone HTTP Host" left, A2's last words, "IIS's running the standalone server out of process a question for later": under IIS, `wasp serve` runs on ASP.NET Core's server, which IIS's ASP.NET Core Module talks to. Whether IIS should run WebLingo's own server instead, the module passing requests to it out of process as it passes them to Kestrel, is to be asked when the owner takes it up. Added by Claude, 2026-11-26.

## [QUESTION] After M0.26: The Next Milestone

Every milestone of the specification's roadmap is implemented, M0.26 the last (section 9), and what comes after is yours to choose, as M0.21 to M0.26 were ("The Next Milestone", A1). Each candidate below is something the specification leaves for later; each would be designed with you before it is built, in parts, as the milestones before it were. Added by Claude, 2026-11-27.

**Q1: The next milestone, M0.27, or several in the order you want them, as you gave M0.21 to M0.26:**

- (a) TLS in WebLingo's own server: `wasp serve` serving HTTPS itself, on .NET's `SslStream`, its certificate renewed without a restart, so that a site needs no proxy in front of it for TLS; HTTP/2 still not planned (M0.23's "a task of its own, later, if asked for").
- (b) IIS running WebLingo's own server, the deferred task "IIS Running WebLingo's Own Server": IIS's ASP.NET Core Module passing requests to `wasp serve`'s standalone server out of process, as it passes them to Kestrel, so that IIS runs the server `wasp serve` runs by default, without ASP.NET Core.
- (c) A site's own workers: `std:workers` under `wasp`, a page's work split across workers with heaps of their own, each limited by `wasp.config` as a request is (M0.26's "a site's pages' workers a task of its own, later").
- (d) The native modules' contract: its version, so that a module built for another WebLingo is refused with a clear error, its calling convention, the threads its callbacks run on, who owns what it gives and takes, and its errors (open question 10). Native C# compiles native modules against this contract, and a 1.0 would freeze it.
- (e) A foreign-function interface: a script calling a C library's functions directly, without a native module written for it (section 3.9, "still to be designed"), allowed by the site's configuration as COM's objects are.
- (f) Cancellation and disposal: what an `async` `dispose()`, and a native resource's work still out on the host, do when a request is cancelled, by its time limit or a reload's drain (open question 5).
- (g) Layout sections: a page giving its layout named parts, its scripts, its styles and its metadata, beside its body (section 13, "Named sections", a proposed extension).
- (h) Mail's later parts: DKIM signatures, SMTPUTF8, and reading mail by IMAP and POP3 (section 7.17).
- (i) Another, which you write in A1.

I recommend (d) first: every native module, a foreign function interface among them, and Native C# depend on that contract. It is mostly design and a version check when a module loads, and it settles a contract before third-party modules depend on it as it is.

A1: (e), (g), 

## Rewrite the Links App

Rewrite the classic ASP application Links into WASP. Run locally, against the local SQL Server.

## [DEFER] Serialization: Text That Rebuilds a Value

What `write` writes is for people to read, and does not reliably rebuild a value. Writing  a classed value as if it were a call (`Celsius(21.5)`, `Stack([1, 2])`, "Classes of Values, Extensions") reads back as the same value only when the class's constructor takes the held value as it is; a class with a constructor of its own (`constructor(fahrenheit) { super((fahrenheit - 32) * 5 / 9); }`) would make something else from it. Discussed with the owner, 2026-11-13; added by Claude the same day.

If text that rebuilds a value (round-trip text) is wanted, it is a serialization feature: a way to write a value, and to read it back into an equal one, that does not depend on its class's constructor (a rebuilt instance gets its fields set directly, as a runtime error's `Error` already does, specification, section 15.2, "Exceptions"). It deserves a design of its own, rather than borrowing call syntax for `write`'s text. Such a design would decide, among other things: its format (JSON, a WebLingo literal form, or both); how a class is named in it, and found again when it is read (a class in another module, or one renamed since); whether a class may shape its own serialized form, as `toString()` shapes its text; what cannot be serialized (functions, closures, tasks, native resources) and what reading one then does; cycles and shared references; and the security of reading text from outside (no code runs, and no class is made, that the reader did not allow).

It is deferred: nothing needs it yet, and it can be added later, if it proves necessary, without changing `write`'s text or any program.

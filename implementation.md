# WebLingo — Implementation

This document covers the WebLingo repository as a whole: the product, its documents, the layout and projects, the development environment, how the specification's decisions are handled, the architectural rules for code, source text and positions, building and testing (a finished task's checks included), licensing, known traps, the choices not to change without asking, where the next tasks come from, and what to do after each task. The general rules for agents, and how to work through the tasks, are in `AGENTS.md`. The design itself is in the specification (section 2), and the state of the work is in `HANDOFF.md`.

Paths in this document start at the repository root.

------

# 1. Product

WebLingo is a JavaScript-inspired, native-oriented, cross-platform **server-side scripting language**, meant to combine the easy deployment of PHP and classic ASP with modern language semantics, secure defaults and efficient execution (specification, section 1).

- Scripts and modules are `.wlg` files; HTML pages with server-side WebLingo templates are `.wasp` files.
- Source is compiled to WLBC, a verified portable bytecode, and executed by the WebLingo VM.
- The language is JavaScript-inspired but does **not** promise ECMAScript compatibility.
- The compiler, VM, runtime and hosting are written first in C# on .NET 10. The long-term goal is to compile that same C# code with a Native C# compiler being developed separately, so that WebLingo runs without .NET and without a rewrite in C/C++. Native C# and WebLingo are separate languages and runtime systems.
- The engine and the platform services are independent of IIS, ASP.NET Core, FastCGI, Kestrel, Windows and Linux. IIS, through an ASP.NET Core adapter, is the first deployment target; a FastCGI host, for nginx and Apache, is built too (M0.19), and a standalone HTTP host is an architectural target.

The current state (specification, sections 9 and 15): a compiler and a VM, a register VM, for M0.6's subset and the language of the specification's sections 3.5 to 3.8 (statements, collections, classes and exceptions, and asynchrony), with source compiled and run, and the VM running its WLBC file; the stack VM it was compared with is gone, the owner having chosen the register VM (23 November 2026, WL-BC002), its last commit tagged `stack-vm-end`. `weblingo compile` writes bytecode as `.wlb` (specification, section 5.3); and pages (`.wasp`, section 13, M0.12.1), their includes (M0.12.2), components (M0.12.3) and layouts (M0.12.4), which `wasp`, WASP's command line, runs; hosting is being built (M0.14, the specification's section 9): WLHI's HTTP contracts (`WebLingo.Hosting.Abstractions`) and the host's core (`WebLingo.Hosting`), which serves an application's pages, and the platform layer is in part. `samples/HelloWorld`, `samples/Arithmetic` and `samples/Modules` run through `weblingo`, and `samples/SimpleWebsite` through `wasp`.

**Names** (specification, section 1): the project is **WebLingo** (formerly WebScript), its intended domain `weblingo.dev`, the solution `WebLingo.slnx`, the project and namespace roots `WebLingo`, the CLI executable `weblingo`, and that of WASP, Web Application Server Pages, the technology of templates for web servers (specification, section 13), `wasp`, `weblingo` being strictly the scripts' runner and `wasp` the web handler, which serves applications, locally and under IIS (the owner's decision, 16 November 2026); compiled bytecode is WLBC, WebLingo ByteCode, in `.wlb` files (the owner's request, 23 November 2026, in place of `.wlbr` for the register VM and `.wlbs` for the stack VM, which an earlier build's `.wlbr` still runs as, and a `.wlbs` is refused). Scripts and modules are `.wlg` files, templates `.wasp` files; specification IDs (`WL-L011`, `WL-BC002`) and diagnostic codes (`WL1001`) have the prefix `WL`, and type names in source the prefix `WebLingo` (`WebLingoLexer`, `WebLingoToken`), each type in a file of its name. WebScript's `.ws`, `.wsp`, `WS` and `Ws` were renamed so on 14 November 2026, WebLingo Pages, `.wlp` and `welp` WASP, `.wasp` and `wasp` on 15 November 2026, and WBC WLBC, `.wlbc`, on 16 November 2026, each the owner's decision, with nothing kept for backward compatibility. On 19 November 2026, the owner chose `.wlg` for source files because Wolfram Language uses `.wl`.

------

# 2. Documents

- `Documents/weblingo-architecture.md` is the architecture specification, and its only copy (user decision, 2026-11-12; specification, section 8.2): the language, the runtime values and the GC, the bytecode and the VM, hosting, the platform abstraction layer, templates, the solution's structure, the milestone roadmap, the open questions, and the register of decisions with their status. In this document, "the specification" means that document. It is the design document that `AGENTS.md` refers to.
- `WebLingo/README.md` says how to build, test and run the solution.
- `Documents/weblingo-language-reference.md` is the WebLingo Language Reference, for those who write WebLingo: the language as built, each example in it run with `weblingo`, its output as shown, what is not built yet in its last section. As the manual, it describes what is built, so that a change to the language updates it in the same change.
- `Documents/weblingo-standard-library-reference.md` is the WebLingo Standard Library Reference: the built-in functions, every built-in class's members, the standard modules, and the request and the response of WASP's pages, each example in it run with `weblingo`, its output as shown. It describes what is built, so that a change to a built-in class, a standard module or the host's objects updates it in the same change.
- `Documents/wasp-user-manual.md` is the WASP User Manual, for those who build sites with WASP: how to write, serve and deploy one, each example in it run, its output as shown. It describes what is built, not what is planned, so that a change to what a site's author sees or writes updates it in the same change.
- `Documents/setting-up-email.md` is a guide, for whoever runs a WASP site, to setting up its mail step by step, WebLingo Forum's as the example: choosing a relay, Gmail's app password among them, keeping its password outside the site, `wasp.config`'s `"mail"`, a test, and what to do when mail does not arrive. As the manuals do, it describes what is built, so that a change to how a site sends mail updates it in the same change.
- `Documents/M0.6.1-status.md` records what the current milestone delivered and what it does not implement.
- `Documents/production-readiness.md` assesses whether WebLingo and WASP are ready for production use, as of 24 November 2026, and recommends what it would take, each recommendation a task of `TO-DO.md`. It is an assessment at one date, not kept current.
- `Documents/release-readiness-2026-12-18.md` assesses whether WebLingo, WASP, and MaxLingo are ready for public beta and general (1.0) release, as of 18 December 2026, at commit `32e3792`, covering CI status, packaging, native parity, MaxLingo gaps, and prioritized steps. It is an assessment at one date, not kept current.
- `Documents/security-review.md` reviews WASP's request path for security, as of 25 November 2026, against the OWASP Top 10 and OWASP's ASVS: its findings, each fixed with a test, what holds, and its recommendations, each a task of `TO-DO.md`. A review at one date, not kept current.
- `Documents/weblingo-forum.md` is the design of WebLingo Forum, the forum written in WASP, `Examples.wasp/WebLingoForum`: what the owner asked for, how it is built, what it needs of WASP, how it is tested, and its parts, each a task of `TO-DO.md`. As the forum is built, it is kept to what is built, its guesses replaced by the owner's answers.
- `Documents/macos-support.md` is the work to run WebLingo and WASP on macOS, begun 30 November 2026 at the owner's request: what is decided, what may differ there, and its parts, each a task of `TO-DO.md`.
- `Documents/maxlingo.md` is the plan for MaxLingo (`maxlingo.exe`, `.maxl`, `.maxb`), the general-purpose scripting and embedding counterpart to WebLingo, written 3 December 2026 at the owner's request: what is decided, how MaxLingo and WebLingo relate, the proposed shared-core architecture, and the open questions for the owner.
- `Documents/maxlingo-embedding-abi.md` specifies the v2 C ABI (`maxlingo.dll` / `libmaxlingo.so` / `libmaxlingo.dylib`, `Bindings/C/maxlingo.h`, including retained script functions and return values) and Delphi 13 wrapper (`Bindings/Delphi/MaxLingo.pas`) for embedding the single C# WebLingo/MaxLingo engine in native hosts via `ncs --target dll` across all 7 concrete targets, alongside the managed `WebLingo.Embed` NuGet package.
- `Documents/unifying-managed-and-native.md` is the architecture and phased plan for unifying managed (.NET 10) and native (`ncs`) WebLingo into one shared source tree in this repository with full functional parity across CLI, WASP, HTTP, FastCGI, IIS out-of-process hosting, standard modules, Windows COM, and all four database providers (`sqlite`, `postgresql`, `mysql`, `sqlserver`).
- `Documents/weblingo-gui-proposal.md` is the design proposal (written 28 December 2026) for optional desktop GUI applications via `ui:native` backed by the sibling `Native.UI.Multiplatform` library; section 6 records the owner's approved decisions (28 December 2026: `ui:native` scheme, `Native.UI.Multiplatform`, native-only `ncs` builds, Full Tier 1–3 scope including `.nuiform` runtime hydration, `DataGrid`, `CodeEditor`, menus, toolbars, `TrayIcon`, and MVVM bindings, `.wlg` only, bare `weblingow` stays silent, shared with MaxLingo).
- `Documents/BENCHMARKS.md` records the comparative native WebLingo VM benchmarks (`Perf 1`–`Perf 10` progression against Lua 5.4.2, Node.js `--jitless`, and CPython 3.14.7), moved from `WebLingo.Native`.
- `Documents/marketing-plan.md` is the plan to announce and promote WebLingo and WASP, written 30 November 2026 at the owner's request: whom they are for, what to tell them, the steps from the private beta to a public launch and after, how to measure it, and what the owner decides. A plan, not a record of what was done.
- `Documents/native-compatibility.md` is the inventory of .NET facilities and how the portable core may use each (section 6).
- `implementation.md` at the root is this document: what is specific to this repository, which `AGENTS.md`, the same in every repository of the owner's, leaves to it.
- `HANDOFF.md` at the root, when present, records the current state of the work and its next steps.
- `TO-DO.md` and `DONE.md` at the root hold the tasks and the tasks that are done; how to work them is in `AGENTS.md`, section 19.

## Reading the Specification

**Nothing loads the specification into a session: read what a task needs of it yourself.** `CLAUDE.md` imports `AGENTS.md` and this document, and no longer the specification, which is far too large to load into every session (the owner's decision, 2 December 2026).

Before changing source, read the specification's decision register (section 1.1) and open questions (section 10), and the sections that bear on the task. Each stage of the pipeline (lexer, parser, binder, lowered IR, bytecode generator, verifier, VM) is built on by every later one, so when a task works on one stage, read the specification's sections for the later stages too, and the tasks for them in `TO-DO.md`, before settling a data structure or a contract.

------

# 3. Repository Layout and Projects

The repository root holds the files for agents and for planning (`AGENTS.md`, `CLAUDE.md`, `implementation.md`, `TO-DO.md`, `DONE.md`, `HANDOFF.md`), the `.gitignore` for the whole repository, `.github/workflows/` for CI, `Documents/`, the project's documents, `Examples.wlg/`, scripts that show the language, its choices and its limits, each ending with what it writes, in a block comment, `/* Output: … */`, and `/* Errors: … */` where it fails on purpose, its `does-not-compile/` scripts the compiler refuses, which its `README.md` describes and `ExamplesTests` runs, each script's output checked against its block, so that a change to what one writes updates its block in the same change, and `Examples.wasp/`, example applications, which its `README.md` describes, each a site's own files, its pages beside its `web.config`, which a server runs with WebLingo installed once for all its sites (section 6; `Examples.wasp/example1`, a website built with WASP, which `WaspServeTests` serves; `Examples/` until 18 November 2026), and `Editors/`, syntax colouring for `.wlg` and `.wasp` files in editors, a folder for each editor, which its `README.md` describes: `Editors/NotepadPlusPlus`, Notepad++'s user-defined languages, and `Editors/VSCode`, an extension of VS Code, in source, with a TextMate grammar for each language, a page's being VS Code's grammar for HTML with WebLingo in its blocks. A change to the language's keywords, built-in classes and functions, or templates' syntax updates them in the same change. `Installers/` holds what makes WebLingo's installers, a folder for each platform: `Installers/Windows`, `package.ps1`, which `package.bat`, beside it, runs from any folder or by a double-click, and which publishes `weblingo` and the standard modules for Windows on x64, on x86 and on arm64, each self-contained, with .NET's runtime, and framework-dependent, without it, each into a zip, `Installers/WebLingo-<version>-win-<architecture>-<kind>.zip`, which git ignores, with `Scripts/install.wlg`, the scripts it shares and `readme.md`, a human's steps; and `wasp` for each kind, what its publish has that `weblingo`'s has not, or has otherwise, into `WASP-<version>-win-<architecture>-<kind>.zip`, with `wasp-needs.json`, the SHA-256 of each file of `weblingo`'s it shares, which `Scripts/iis-install.wlg` checks the installation against, since the two zips are one build's, `Install WASP.bat`, which runs `iis-install.wlg` as administrator with WebLingo's installed `weblingo`, through PowerShell's `Start-Process -Verb RunAs`, as `Scripts/setup.wlg` runs `install.wlg`, by a double-click, and `wasp-readme.md`, as its `readme.md`; and `Installers/Linux`, `package.sh`, run on Linux, which publishes `wasp`'s project, `weblingo` and the standard modules with it, for Linux on x64 and on arm64, self-contained, without what only Windows runs, `weblingow`'s program and `windows/com.dll`, into an archive, `Installers/weblingo-<version>-linux-<architecture>.tar.gz`, with `install.sh`, `uninstall.sh` and `readme.md`, and a Debian package, `Installers/weblingo_<version>_<amd64 or arm64>.deb`, which git ignores, `tests/test.sh` installing, running and removing the x64 ones. And `Installers/macOS`, `package.sh`, run on macOS, which publishes the same for macOS on arm64 and x64, self-contained, each signed ad hoc by the SDK as Apple silicon needs, unsigned otherwise for the beta, into `Installers/weblingo-<version>-osx-<architecture>.tar.gz`, with Linux's `install.sh` and `uninstall.sh` and its own `readme.md`, which says how to lift the quarantine macOS puts on a download, `tests/test.sh` installing, running and removing the one for the Mac's own processor (`Documents/macos-support.md`, part 2). `Scripts/` holds scripts written in WebLingo that install WebLingo and add WASP's sites, and other ASP.NET Core sites, on a Windows machine with IIS, as administrator, which its `README.md` describes: they reach Windows through `windows:com`, and a change to what they use, a standard module's imports among it, updates them in the same change, checked with `weblingo check`. The solution is in the `WebLingo/` folder:

```text
WebLingo/                      the repository
├── AGENTS.md, CLAUDE.md, implementation.md, TO-DO.md, ...
├── .github/workflows/
├── Documents/
└── WebLingo/                  the solution
    ├── WebLingo.slnx
    ├── Directory.Build.props
    ├── Directory.Build.targets    the built-ins written in WebLingo made constants
    ├── Directory.Packages.props
    ├── global.json
    ├── publish.ps1
    ├── benchmarks/WebLingo.Benchmarks/
    ├── samples/
    ├── src/WebLingo.*/
    └── tests/WebLingo.*.Tests/
```

Commands in this document are run from the solution folder, `WebLingo/`, unless they say otherwise.

**Shallow folders** (user decision, 2026-11-12; specification, section 8.2): keep the folder structure shallow. Documents go into `Documents/` itself, not into subfolders of it or into a `docs/` tree in the solution. This document is the one exception: it is `implementation.md` at the repository root, as in every repository of the user's (user decision, 2026-12-02).

A ZIP of changes (`AGENTS.md`, section 10) includes the repository's root folder, with the solution one level below it:

```text
WebLingo.202611121500.zip
└── WebLingo/
    └── WebLingo/
        └── src/
            └── WebLingo.Language/
                ├── WebLingoLexer.cs
                └── WebLingoTokens.cs
```

## Projects

- **The portable core:** `WebLingo.Core`, `WebLingo.Language`, `WebLingo.Bytecode`, `WebLingo.Compiler`, `WebLingo.Runtime`, `WebLingo.VM`, `WebLingo.Templates`, `WebLingo.StdLib`, `WebLingo.StdLib.Tasks` (`std:tasks`, a native module, section 3.9), `WebLingo.StdLib.Fs` (`std:fs`), `WebLingo.StdLib.Http` (`std:http`), `WebLingo.StdLib.Net` (`std:net`), `WebLingo.StdLib.Db` (`std:db`), `WebLingo.StdLib.Crypto` (`std:crypto`, through the platform's `IWebLingoCrypto`, `DotNetCrypto` on .NET, the heap's `Crypto`), `WebLingo.StdLib.Env` (`std:env`, the machine's environment, through the platform's `IWebLingoEnvironment`, `DotNetEnvironment` on .NET, the heap's `Environment`, given all of it under `weblingo` and what `wasp.config`'s `"env"` allows under `wasp`; specification, section 7.15), `WebLingo.StdLib.Math` (`std:math`, mathematics, its functions and its constants, `math.PI`, through .NET's `System.Math`; specification, section 3.9), `WebLingo.StdLib.Mail` (`std:mail`, mail sent by SMTP, through the platform's `IWebLingoMail`, `DotNetMail` on .NET, with its own SMTP client, `WebLingoSmtpClient`, and MIME writer, `WebLingoMimeWriter`, the heap's `Mail`; specification, section 7.17), `WebLingo.StdLib.Log` (`std:log`, a script's log, through the execution's `IWebLingoLogWriter`, the heap's `Log`, which a host makes from the platform's `IWebLingoLog`, `DotNetLog` on .NET, a writer's or a file a day, for each request a `WebLingoRequestLog`, `GET /cart #12`; specification, section 6.12, "Logging"), `WebLingo.Platform.Abstractions`, `WebLingo.Hosting.Abstractions`, and `WebLingo.Hosting` (the host's core, an application's routes, pages and requests, which every adapter uses; specification, section 6.12), plus `WebLingo.StdLib.Console` (`std:console`, the console's writing and reading, which registers `WebLingo.StdLib`'s functions; the specification, section 3.9, "The console: `std:console`"), `WebLingo.StdLib.Csv` (`std:csv`), `WebLingo.StdLib.Random` (`std:random`, seeded numbers), `WebLingo.StdLib.Process` (`std:process`, using the CLI's `IWebLingoProcessRunner`), `WebLingo.StdLib.Test` (the native support for `std:test`), and `WebLingo.StdLib.Workers` (`std:workers`, `weblingo`'s, which `wasp`'s loaders refuse, a module run on a worker of its own, values exchanged with it copied by the runtime's `WebLingoMessage`, through the host's workers, the runtime's contract `IWebLingoWorkers`, the heap's `Workers`, which `weblingo` implements, `WebLingoCommandLine`'s `Workers`, each worker a thread of its own with the compiler's stack and an execution, a heap and a scheduler host of its own, its messages in queues the CLI locks, given to an execution through its scheduler host's `Post`; specification, section 9, "M0.26 parts", part 2; and a module's pool, `workers.run`, the runtime's `IWebLingoWorkerPool`, the CLI's `Pool`, each of its workers running a driver the CLI writes for the module, part 3), and `WebLingo.StdLib.Shared` (`std:shared`, the memory a site's requests share, or a program and its workers under `weblingo`, through the platform's `IWebLingoSharedStore`, `DotNetSharedStore` on .NET, one for a site, made where its host starts and kept across its reloads, the heap's `Shared`, each value copied in and out by the runtime's `WebLingoMessage`, without errors, `TryCopyData`; specification, section 6.12, "Memory a site's requests share"): twenty-eight.
- **Portable interfaces with .NET implementations:** `WebLingo.StdLib.Path` uses the host path separator for lexical path operations. `WebLingo.StdLib.Url` uses .NET URL parsing and encoding. `WebLingo.StdLib.Compression` uses .NET's in-memory gzip and ZIP streams. They load as standard native modules through the same loader as `std:csv`.
- **The adapters to .NET:** `WebLingo.Windows.Com` (`windows:com`, COM's objects on Windows, a native module installed as `windows/com.dll`, which calls `IDispatch` through function pointers and Windows's functions by platform invoke; specification, section 3.10), `WebLingo.Platform.DotNet` (the .NET and Native C# implementation of the platform abstraction layer, the PAL, among it a request's uploads' temporary files, `DotNetTemporaryFiles`, mail, `DotNetMail`, a host's log, `DotNetLog`, and under `#if NATIVE_CSHARP` a built-in HTTP/1.1 client over `TcpClient`/`SslStream` in `DotNetNetwork`), `WebLingo.Data.DotNet` (the platform's databases on .NET, through ADO.NET's providers, Microsoft.Data.Sqlite for SQLite, Microsoft.Data.SqlClient without its native network layer for SQL Server, MySqlConnector for MySQL, and Npgsql for PostgreSQL), `WebLingo.Data.Native` (the MIT native database providers compiled into Native C# builds and also exercised directly by `WebLingo.Native.Tests` on .NET: `NativeSqlite` over `e_sqlite3.dll`, plus pure Native C# wire-protocol clients `NativePostgreSql` v3.0, `NativeMySql` v10/prepared, and `NativeSqlServer` TDS 7.4 with `secur32.dll` Negotiate SSPI, sharing `NativeConnectionGate` for `IWebLingoConnectionGate`), `WebLingo.Hosting.AspNetCore` (the CLR-only host for IIS and Kestrel: ASP.NET Core's requests translated to WLHI's, `WebLingoAspNetCore`, their responses sent through `WebLingoAspNetCoreSink`), and `WebLingo.Hosting.DotNet` (the hosts' own code, which ASP.NET Core's adapter, FastCGI's and the standalone host share, referencing nothing of ASP.NET Core's, which `DependencyTests` checks (specification, section 9, "M0.23 parts", part 1): a host's requests run on a pool of its own threads, `WebLingoWorkerPool`, an application's other files, and a file a page sends, sent as they are, with their tags, 304s and ranges, by a plan every host shares (`WebLingoFileSending`), their content types by a table of WebLingo's own, `WebLingoContentTypes`, and a status line's reason phrase by another, `WebLingoReasonPhrases`, each made from ASP.NET Core's, which `HostsOwnCodeTests` compares them with, a request's client and scheme behind a proxy the site trusts, `WebLingoProxies`, and the application reloaded when its files change, `WebLingoReloader`; a request's time limit kept, the portable core having no timers, `WebLingoRequestTimer`, which the FastCGI host uses too (specification, section 6.12, "A request's limits"), and a reload's drain, `WebLingoDrain`, one for each application, which stops a request still running on an older generation once the site's drain has passed since the reload, each host beginning a request's part of it and giving it to `WebLingoApplication.Handle` as the hosting core's `IWebLingoRequestWatch`, which tells it the request's generation and its debugger's thread, and the reloader telling it of each reload (section 6.12, "Reloading"); a page's response sent as it writes it, `WebLingoStreamingResponse`, to ASP.NET Core's, or to another host's `IWebLingoResponseSink`; and a site's sessions in the process's memory, `WebLingoMemorySessions`, or in a table of its database, through the platform's `IWebLingoDatabases`, `WebLingoDatabaseSessions`, whose statements that make the table `wasp sessions create` runs or prints (`WebLingoWaspSessions`, `WebLingo.Wasp.Cli`), each a store the hosting core's `IWebLingoSessionStore` names, which `WebLingoApplicationOptions.Sessions` takes, an adapter's since it synchronizes the workers' threads, which the portable core does not), `WebLingo.Hosting.Standalone` (the standalone HTTP host, a site served without ASP.NET Core, `WebLingoHttpServer` and `WebLingoIisAncmOptions`: HTTP/1.1 read and written by its own code, its heads by `WebLingoHttpParser`, strictly, with no package, on sockets, its requests run on the hosts' own workers, which `wasp serve` runs, `WebLingoWaspStandalone`, its default since the standalone server passed the load and soak tests, and also supporting IIS `AspNetCoreModuleV2` out-of-process hosting via `ASPNETCORE_PORT`, `MS-ASPNETCORE-TOKEN`, `ASPNETCORE_APPL_PATH`, and `POST /iisintegration` graceful shutdown automatically on native builds and via `--host standalone` on CLR), and `WebLingo.Hosting.FastCgi` (the FastCGI host, for nginx and Apache, `WebLingoFastCgiServer`: FastCGI's records read and written by its own code, `WebLingoFastCgiRecords`, with no package, its requests translated to WLHI's and run on the hosts' own worker pool, their responses sent through their streaming response, with nothing of ASP.NET Core's; specification, section 6.13).
- **The command lines:** `WebLingo.Cli`, which builds `weblingo`, its manifest saying `detached` (`app.manifest`), so that a script that does not import `std:console`, started without a console, opens no window, and a console session that makes one for a script that does, or shows a failure in a message box (`WebLingoConsoleSession`; specification, section 3.9, "The console: `std:console`"); `WebLingo.Windowed.Cli`, which builds `weblingow`, `weblingo` as a Windows application, its program the same (`WebLingoMain`); and `WebLingo.Wasp.Cli`, which builds `wasp`, WASP's command line, sharing `weblingo`'s code (`WebLingoCommandLine`, given a `WebLingoCommandLineProgram`), and so referencing `WebLingo.Cli`, and the two hosts, `wasp serve`'s and `wasp fastcgi`'s; `wasp --debug-adapter` is
`weblingo`'s debug adapter too (`WebLingoDebugSession`, through `WebLingoDebugAdapter.Run`, given the command line's
program), which locates a page's points in its includes, layouts, components and modules through the compilation's
`Locate`, as diagnostics are (specification, section 5.7); its tests, `WaspDebugTests` (`WebLingo.Templates.Tests`),
drive it through the conformance tests' client, `DebugAdapterSession`, which that project links rather than references.
A launch without a page serves the site for the debugger (`WebLingoWaspServer.ServeForDebugger`, given to the session as
a `WebLingoSiteServer`), each request a thread of the session's (`IWebLingoDebuggerThreads`, `WebLingo.VM`, which
`WebLingoApplicationOptions.Debugger` takes), whose stop leaves the VM waiting as at an `await`
(`IWebLingoRegisterDebugger.Stopped` giving false, the VM's `_stopDepth` and `GoesOn`), resumed through the request's
scheduler host. An `attach` request attaches the session to a site that runs already, in the adapter's own process
(`WebLingoRunningSite`, given to `WebLingoDebugAdapter.Run`), at `configurationDone`, and detaches it when the session
ends: the application publishes a new generation compiled for the debugger, and another without it, as a reload
publishes one (`WebLingoApplication.Attach`, made among the reloads by `WebLingoReloader.Attach`), each page knowing the
debugger it was compiled for (`CompiledPage.Debugger`), so that a request already running finishes undebugged; and a
request's watch, told of its debugger's thread, stops keeping its time limit (`WebLingoDrain.Request.Debugged`). From
outside its process, a site lets one in where its `wasp.config`'s `"debug"` says, in development alone: the watch every
host of `wasp`'s starts beside its reloader (`WebLingoWaspServer.Reloader`) listens on 127.0.0.1 at its port
(`WebLingoWaspDebugListener`), each connection a session of the site's own given the site's token
(`WebLingoRunningSite.Token`), which answers nothing until an `attach` gives it; and `wasp --debug-adapter`, given an
`attach` with a `port`, passes its client's messages on to that session and back as they are (`WebLingoDebugRelay`),
so that any client attaches through it (specification, section 5.7, "Debugging a site where it runs, parts", part 2).
`WaspServeTests` attaches so to a site it serves in its own process, on each of `wasp serve`'s servers.
The adapter's standard output is the protocol's: whatever runs in its process writes nothing to the
console, ASP.NET Core's logging among it, which the debugger's server clears. A breakpoint's condition is read by the
session (`WebLingoDebugCondition`) into the VM's own form (`WebLingoDebugExpression`), since the VM references no
parser, and evaluated by the VM in the stopped frame's scope (`IWebLingoDebugScope`), outside its dispatch method,
through the runtime's members and operators, never running the program's code. Both write their text through `WebLingoConsoleText`, which their `Main`s open first: UTF-8 on Windows too, without a byte-order mark to a file or a pipe, and to a console through .NET's Unicode console output, `WriteConsoleW`, the console's code page left as it is, every writer of the process, `Console.Out` and `Console.Error`, set to them; `ConsoleTextTests` runs `weblingo` as a program of its own to check the bytes.
- **The benchmark:** `WebLingo.Benchmarks`, in `benchmarks/`, a console program that times the VMs on fixed workloads with `Stopwatch` (the specification's section 5.6, WL-BC002). It is a tool, not part of the product, and uses two packages of Microsoft's, MIT's, for the soak alone, Microsoft.Diagnostics.NETCore.Client 0.2.750501 and Microsoft.Diagnostics.Tracing.TraceEvent 4.0.2, which read a server's .NET heap from outside its process (`WebLingoServerCounters`), and which no installer ships, so that `THIRD_PARTY_NOTICES.md` does not list them (section 10); TraceEvent's own dependency, System.Reflection.TypeExtensions 4.7.0, MIT's, restored with it, gives .NET 10 nothing, its folder for .NET Core 2.0 and later a placeholder. Its workloads are `.wlg` files in its `Workloads/` folder, and a `.wasp` page, `templates.wasp`, which the template compiler compiles, embedded in it, each with the output the VM must give (`WebLingoWorkloads`), their line breaks read as LF; a VM is added to it as an `IWebLingoBenchmarkEngine`. With `--compare` first, it compares WebLingo with JavaScript, Python and Lua (`WebLingoComparison`; the specification's section 5.6, "Against other languages"): the programs of its `Comparative/` folder, each written in every language and copied beside it, each run as a process of its runtime's, timed whole; see section 8, "Comparing with other languages".
- **Dual-build Native C# support (`Documents/unifying-managed-and-native.md`):** the exact same C# source tree builds both managed (.NET 10) and pure native (`ncs`, zero CLR/GC/JIT) binaries across all 7 concrete targets (`win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `macos-arm64`, `macos-x64`). `WebLingo.Core/NativeLifetimeShim.cs` supplies a zero-overhead MIT `#if !NATIVE_CSHARP` shim for `.Free()` / `FreeAndNil` so CLR builds and Linux/macOS CI have zero external dependency on `DevTools`. `WebLingo/build-native.ps1` (and `WebLingo/build-native.sh`) compiles `NativeCore`, `WebLingo.Engine`, all 21 `std/*` modules, `windows/com.dll` (Windows targets), optional `ui/native.{dll,so,dylib}` (`WebLingo.Ui.Native` + read-only sibling `../Native.UI` `Native.UI.Multiplatform` sources when `../Native.UI` is present), `weblingo`, `weblingow` (Windows targets), and `wasp` into `WebLingo/publish/native` (`win-x64`) or `WebLingo/publish/native-<platform>` (discovering `ncs` with target-capability matching via `-NcsPath`, `$env:NCS_EXE`, `PATH`, or a sibling `../DevTools` checkout). `Installers/Windows/package-native.ps1` (and `package-native.bat`, delegating Linux targets to `Installers/Linux/package-native.ps1` and macOS targets to `Installers/macOS/package-native.ps1`) packages native WebLingo+WASP and native MaxLingo distributions for all 7 concrete targets into `Installers/` and verifies each archive. `Installers/Windows/Msi/WebLingo.Setup.wixproj` (`WixToolset.Sdk/5.0.2` and `WixToolset.UI.wixext` `5.0.2`, pinned to WiX 5.0.2 without the WiX 6+ maintenance fee) and `Installers/Windows/package-msi.ps1` / `package-msi.bat` build and verify per-machine native Windows MSIs (`WebLingo-<version>-win-x64-native.msi` and `WebLingo-<version>-win-x86-native.msi`) with system `PATH`, `.wlg` file association, and MIT license acceptance. `WebLingo.Native.Tests` runs wire-protocol and ANCM CLR tests everywhere and runs its `[NativeBinariesFact]`/`[NativeBinariesTheory]` native end-to-end tests whenever `WebLingo/publish/native/` has been built on Windows.
- **Embedding C ABI, managed NuGet package, and Delphi 13 bindings (`Documents/maxlingo-embedding-abi.md`):** `WebLingo.Embed` exposes the single C# WebLingo/MaxLingo compiler, WLBC bytecode serializer, register VM, and 10 statically registered sandboxed standard modules (`std:system`, `std:console`, `std:math`, `std:path`, `std:csv`, `std:random`, `std:url`, `std:compression`, `std:crypto`, `std:tasks`) in two ways: (1) as a managed AnyCPU `net10.0` NuGet package (`WebLingo.Embed.<PackageVersion>.nupkg`, MIT, zero third-party NuGet dependencies, bundling all 19 internal `WebLingo.*` assemblies) built and distributed to client `LocalPackages` folders by `WebLingo/pack-embed.ps1`, and (2) as a self-contained `cdecl` UTF-8 C ABI shared library (`maxlingo.dll` on Windows `x64`/`x86`/`arm64`, `libmaxlingo.so` on Linux `x64`/`arm64`, `libmaxlingo.dylib` on macOS `arm64`/`x64`) compiled directly with `ncs --target dll` (`WebLingo/build-embed.ps1` / `build-embed.bat`) with zero `.NET` runtime dependency. Native host bindings live under `Bindings/C/maxlingo.h` and `Bindings/Delphi/MaxLingo.pas`, verified by `WebLingo.Embed.Tests`, the Win32/Win64 Delphi 13 console test harness `Bindings/Delphi/Tests/MaxLingoTest.dpr`, and live Linux `ctypes` tests.
- **The tests:** `WebLingo.Language.Tests` (lexer, parser, source text), `WebLingo.Compiler.Tests` (binder, lowering, and the code generator), `WebLingo.Bytecode.Tests` (the verifier, and WLBC files, with fuzz tests), `WebLingo.Runtime.Tests` (values, arithmetic, formatting, `write` and `writeLn`), `WebLingo.VM.Tests` (execution, runtime errors, budgets, the VM's arithmetic against the runtime's, and the benchmark's workloads), `WebLingo.Templates.Tests` (pages: the template parser and compiler, each page run, and `wasp` end to end; random pages, with includes, a component and a layout, `PageFuzzTests`, each giving diagnostics or running, every diagnostic within the file it names; the FastCGI host, `FastCgiTests`, speaking FastCGI to it as a web server does; the standalone host, `StandaloneHttpTests`, speaking HTTP to it byte by byte, its parser fuzzed, and every test of `wasp serve`'s run on it too, `StandaloneWaspServeTests`; and WebLingo Forum, `ForumTests`, its own tests run by `weblingo test` and the forum served on each database), `WebLingo.Conformance.Tests` (the specification's section 8.6, end to end through the CLI; the scripts of `Examples.wlg`, `ExamplesTests`; every conformance program read back from its WLBC file and run; and fuzz tests of malformed source and bytecode), `WebLingo.Hosting.Tests` (WLHI's HTTP contracts, through the buffered request and response, and the host's core, on an application whose files are in memory; and a site reloaded many times while clients ask for its pages, every old generation and every request's heap then let go, `GenerationsLetGoTests`, by weak references, which a test that keeps one on purpose fails), `WebLingo.Embed.Tests` (the embedding facade and `UnmanagedCallersOnly` C ABI exports), and `WebLingo.Architecture.Tests` (contracts, and the dependency rules checked on the built assemblies).

## The Pipeline

The compiler's stages are separate classes (specification, section 8.8): `WebLingoLexer` and `WebLingoParser` in `WebLingo.Language` give a `WebLingoSyntaxTree`; in `WebLingo.Compiler`, `WebLingoBinder` resolves names into a bound tree (`WebLingoBoundTree.cs`, `WebLingoSymbols.cs`), and `WebLingoLowerer` reduces it to the lowered IR (`WebLingoIr.cs`), a tree neither register- nor stack-shaped (WL-BC002). `WebLingoCompilation` runs them in order and stops at the first stage that reports an error; a program that imports others (specification, section 3.9) is parsed file by file first, each file found by the host's `IWebLingoSourceResolver` (`WebLingoCompilerOptions.Resolver`), and bound as one program, each imported file's top level an `async` function of its own. The host's built-ins reach the compiler as `WebLingoCompilerOptions`. `WebLingoCodeGenerator` turns the IR into a module of the in-memory bytecode (`WebLingo.Bytecode`, `WebLingoBytecodeContracts.cs`), `this.x` in a class's own constructor and methods `GetField` and `SetField`, the field's place among those the lowerer gave its class (`WebLingoIrLayout`, `WebLingoClassInfo.Fields`), which the VM reads and writes directly where the instance has assigned the field there, and as `GetMember` and `SetMember` otherwise (the specification, section 9, "M0.21 parts", part 2); and `GetMember`, `SetMember` and `CallMethod` on an instance first look in their function's `WebLingoFunction.MemberSites`, beside its code, what each found last, by its class's definition, which every execution of the module shares, the VM's `FieldSite` and `MethodSite`, immutable, replaced whole (part 3), an operation with a constant right operand in its constant form (`AddConstant`, `LessConstant` and the others), a comparison an `if`'s or a loop's test branches on just before its `JumpIfFalse` or `JumpIfTrue`, whose branch the VM then takes in the comparison's own dispatch (`WebLingoVirtualMachine`'s `compared:`), and a `while` or a `for` tested at its bottom (the specification, section 5.6, "Where the time goes"), and `WebLingoCompiler` runs the whole compiler, checking its own output with `WebLingoBytecodeVerifier`. `WebLingoDisassembler` shows a module as text.

A page (`.wasp`, specification, section 13) is read by `WebLingoTemplateParser` (`WebLingo.Templates`) into the parser's tokens: each run of its text, and each `<%= … %>` and `<%- … %>`, a call of a built-in that writes it (`WebLingoTemplateWriters`, `WebLingo.Core`, names them so that no program can), and each `<% … %>` its code, which `WebLingoLexer` reads up to its `%>`. The parser reads the page's HTML as it reads its text (`WebLingoHtmlContext`, a port of Go's `html/template`'s transitions), and follows the code's braces between blocks, so that each `<%= … %>` calls the writer that escapes for where it stands (`WebLingoTemplateWriters.EscapedAs`, one built-in for each escaping, so that each is a one-argument text built-in, whose instance's `toString()` the VMs run), its text made by the runtime's `WebLingoHtmlEscaping`, a value in a script written as the built-in class `Html`'s `js` gives it, which the binder calls; what it cannot follow is WL5008 (specification, section 13, "Context-aware escaping"). `include "path";` in a block is replaced by the template it names, found by the host's resolver (`IWebLingoSourceResolver`), each file at positions of its own among the program's (`WebLingoTemplateFiles`, whose `Locate` gives a diagnostic's file, at compile time and at run time). `WebLingoTemplateCompiler` compiles the tree with `WebLingoCompiler`, declaring those built-ins, and a host that runs pages registers them (`WebLingoTemplateBuiltins`, `WebLingo.StdLib`), as `wasp` does, which finds templates from the application's root it is given (`--root`, the page's folder by default) with `WebLingoTemplateFileResolver`. `renderComponent(path, values)`, which the template compiler declares as a component's render (`WebLingoBuiltinDeclaration.RendersComponent`), is a dynamic import that runs its file anew each time (`ImportDynamic`'s flag 2): the VM finds and compiles a component with the loader `WebLingoTemplateCompiler.Components` gives it (`Components`), and `WebLingoTemplateSources` says which file a diagnostic of the page, or of a component or a layout, is in. A page's `layout "path", values;` makes the rest of the page its body: the page imports the layout (its path marked `layout:`), giving it the values and the body, an `async` function, which the layout's `renderBody()` awaits; the template compiler finds layouts with the templates' resolver, and reads them as layouts (`WebLingoCompilerOptions.Parse`). Nothing in the language's own stages knows of templates: they take tokens, or a parsed tree, from another reader.

A native module (specification, section 3.9) is an assembly a host loads from a scheme's folder: the compiler asks the host's `IWebLingoNativeResolver` (`WebLingoCompilerOptions.Native`) whether an import's path names one, and for its exports, each one of the host's built-ins, which the resolver registers as it loads the module; a native module is then a file without a function, as `std:system` is. Its classes are `WebLingoNativeClass`es (`WebLingo.Runtime`), which the module declares its members on, and whose instances' host objects it reaches through them; the compiler makes each a class written in WebLingo, made with the built-in classes, whose members call the module's built-ins (`WebLingoBinder.BindNativeClass`), so that the VMs run it as any class, and report an error in one of its members where that member was called (`WebLingoFunction.IsNative`). The command lines' resolver is `WebLingoNativeModuleLoader` (`WebLingo.Cli`), which loads assemblies with reflection, adapter-only code, never the portable core's; their schemes come from the configuration in the program's folder, `weblingo.config` for `weblingo` and `wasp.config` for `wasp` (`WebLingoCommandLineProgram.Configuration`), and `--scheme` (`WebLingoSchemes`). `tests/WebLingo.Native.TestModule` is a native module the tests load, copied beside them, not referenced. `std:system` is a native module too, `WebLingoSystemModule` in `WebLingo.StdLib`, which `WebLingo.Cli`'s project installs as `std/system.dll` beside its output, and so beside `wasp`'s and the tests'; a command line loads it before it compiles, its functions the host's built-ins. Another standard module is a native module of the `std` scheme, each in a project of its own, since an assembly holds one module, which `WebLingo.Cli`'s project builds without referencing it and installs beside `system.dll`: `WebLingo.StdLib.Tasks`, `std/tasks.dll`, `WebLingo.StdLib.Fs`, `std/fs.dll`, `WebLingo.StdLib.Http`, `std/http.dll`, `WebLingo.StdLib.Net`, `std/net.dll`, `WebLingo.StdLib.Db`, `std/db.dll`, `WebLingo.StdLib.Crypto`, `std/crypto.dll`, `WebLingo.StdLib.Env`, `std/env.dll`, and `WebLingo.StdLib.Math`, `std/math.dll`, `WebLingo.StdLib.Mail`, `std/mail.dll`, `WebLingo.StdLib.Log`, `std/log.dll`, and `WebLingo.StdLib.Console`, `std/console.dll`, which `wasp`'s loaders refuse, a site having no console (`WebLingoNativeModuleLoader.Refused`); its `Console` controls the console through the platform's `IWebLingoConsole` (`DotNetConsole`), the heap's `Console`, which `weblingo` gives a script, its members written in WebLingo static methods reaching their class as `this`, `static write(value) { this.__write(…); }`, as any static method does. `std:http` and `std:net` reach other servers through the platform's `IWebLingoNetwork` (`DotNetNetwork`), which the heap gives native functions (`WebLingoHeap.Network`, from `WebLingoExecutionContext.Network`), and which checks a host against those the application may reach where the connection is made: any for `weblingo`, those `wasp.config`'s `"network"` allows for `wasp` (`WebLingoCommandLineProgram.ReachesAnyHost`). `std:db` reaches databases through the platform's `IWebLingoDatabases` (`DotNetDatabases`, in `WebLingo.Data.DotNet`), the heap's `Databases`, a configured name's connection string read from `weblingo.config` or `wasp.config` (`WebLingoSchemes`). A native class may declare a fallback for the members it does not declare (`WebLingoNativeClass.DeclareFallback`), which the runtime runs where an instance has none of the name (`WebLingoMembers.TryGet`, `TrySet`, and `TryCall`, which the VM's method call reaches when `TryFindCallee` fails with `WebLingoMembers.Fallback`), as COM's `ComObject` does; and be made by its module's own functions (`DeclareMadeByModule`, `TryMakeOwn`), the program telling it its class where it begins. A built-in of the runtime's own may call the program's functions without awaiting them, as `sort` calls its comparison: it is an `IWebLingoCallingBuiltin`, whose work, a `WebLingoCalls`, the VM runs at the instruction that called it, making each call the work asks for as any call, in a frame of its own, marked as one the work waits for (`Frame.Waiter`), and giving the work what it returned (`WebLingoVirtualMachine`'s `calls:`, `GoOn`; the specification, section 15.2, "Array methods"), so that the VM's stack never becomes .NET's; no native module registers one yet. A native class may have methods written in WebLingo (`WebLingoNativeClass.DeclareWebLingoMethods`), for what a native function cannot do, calling a script's function and awaiting it, as `std:db`'s `transaction` does: the loader parses them (`WebLingoNativeClassInfo.TryParseMethods`), and the binder binds them with the class's native members (`BindNativeClass`). `std:fs` reaches files through the platform's `IWebLingoFileSystem` (`WebLingo.Platform.Abstractions`; `DotNetFileSystem` in `WebLingo.Platform.DotNet`), which the heap gives native functions (`WebLingoHeap.FileSystem`, from `WebLingoExecutionContext.FileSystem`): under `wasp`, one given the site's file capabilities (`IWebLingoFileCapabilities`, `DotNetFileCapabilities`, from `wasp.config`'s `"files"`, `WebLingoSchemes`), which resolve each path to its real path and refuse what the site may not reach, a `FilePermissionError`, the host's own files read through another (`WebLingoApplicationOptions.ScriptFileSystem`), and its databases given them too, for a SQLite file a script names (specification, section 7.13, "File capabilities"); an asynchronous function runs its work off the worker (`WebLingoScheduler.TryRunOffWorker`) on the host's side of the scheduler (`IWebLingoSchedulerHost`, `DotNetSchedulerHost`), which posts the outcome back for the worker, and the scheduler waits for it when nothing else can run (`TryAdvanceTime`), so that neither VM changed. A native function's optional parameters, and its rest parameter (`IWebLingoNativeRegistry.RestFunction`, given the array as its last argument), are a function written in WebLingo that calls it (`WebLingoBinder.BindNativeFunction`), and a native module's constant (`IWebLingoNativeRegistry.Constant`, `null`, a Boolean, an integer or a number) a cell of the program's top level given its literal where the program begins (`BindNativeConstant`), or the value a built-in of the module's gives there (`IWebLingoNativeRegistry.Value`, its built-in named `module.value:name`, a name no program can write, `WebLingoNativeConstant.Maker`), after the module's classes its functions make instances of are told their classes, so that it may give one, as `std:workers`' `parent` does, and a native module whose exports make errors in the program's heap declaring so (`IWebLingoNativeRegistry.MakesErrors`), so that a program importing it makes `Error` and the runtime errors' classes, the heap's `ErrorClass`, as a `try` does (`FinishNativeUnit`), and a native class's factory, shorthand for making an instance and opening it, `new this()` and its instance's method (`DeclareFactory`), a static method written in WebLingo whose `this` is the class it is called on, as any static method's is that names `this`, which the parser marks (`WebLingoMethodSyntax.UsesThis`, counting an interpolation's own parser's too) and the binder gives a receiver, `HasThis`, so that one that does not costs nothing more, and which a static method's lookup binds to that class, or to an instance's class through the instance (`WebLingoHeap.TryGetStatic`'s `takesClass`, `WebLingoMembers.TryGet` and `TryFindCallee`, and `TryFindCollectionCallee`'s `self`; section 3.7, "Static members"), and an instance opened once (`TryCheckUnopened`), the work off the worker keeping it (`WebLingoScheduler.TryRunOffWorker`'s `keep`). A native class's properties and indexer are methods of its class, `get:name` and `set:name`, and `[]` and `[]=` (`WebLingoIndexers`), names no program can write, which `WebLingoMembers` finds and the VMs call as a pending call, `x?[k]` calling the indexer's optional getter, `?[]`, a native function that gives `null` where the getter raises a missing key or an index out of range, so that the VM's dispatch method knows nothing of `?[` on an indexer; a member written in WebLingo that only calls its built-in with its parameters is marked so by the lowerer (`WebLingoFunction.NativeBuiltin`, `NativeResult`), and the VMs call the built-in in its place, without its frame (`TryCallNative`, `CallNative`). Every built-in takes its arguments as a `ReadOnlySpan<WebLingoValue>` over the VM's registers or slots, read where they are, never copied, its result written once it has returned; a built-in must not keep the span.

`foreach` of one item compiles to the VMs' own loop, `ForEachNext`, as before, between the two halves of the protocol for any other value (specification, section 3.6): `ForEachStart`, before the loop, which calls the value's `iterate()`, its iterator kept where the position is, and `ForEachVisits`, after the body, which `ForEachNext` leaves at once for such a value, asking the iterator's `hasNext()`, then its `next()`, and going back to the body (`WebLingoMembers.TryVisit`; the lowerer gives the calls, `WebLingoIrForEach.Iterate`, `HasNext` and `Next`). `Iterator`, the class of a built-in collection's iterator, is a built-in class written in WebLingo (`WebLingoPrelude`), listed after the classes of values (`WebLingoValueClass.Iterator`), which a program that calls `iterate` gets, and whose instances the runtime makes without its constructor (`WebLingoHeap.IteratorClass`, `WebLingoMembers.TryIterate`).

A module is written as a WLBC file, and read back, by `WebLingoBytecodeFile` (`WebLingo.Bytecode`; specification, section 5.3, "As built"): the same module always as the same bytes, the reader checking each section's CRC-32 and every count and value, then verifying the module, and never throwing on a damaged file, its errors WL4001 (`WebLingoBytecodeReader` keeps the first and reads nothing more). A field added to a module or a function is added to the writer and the reader in the same change; `BytecodeFileTests` (`WebLingo.Conformance.Tests`) writes every conformance program, reads it back, and runs it, and writes it compiled for a debugger too, its debugger's metadata read back as compiled. That metadata, `WebLingoFunctionDebugInfo`, is a file's only where `weblingo compile --debug` wrote it, in an eighth section after the source positions; its offsets are source offsets, which the writer adds to the line and column tables, and its files are not written, so that, as every section, it holds none of the host's paths.

The verifier must reject a malformed module, never throw or run out of memory on one: its dataflow check keeps state only at block starts, as bit sets, within fixed bounds (`MaxStateWords`, `MaxSteps`). Keep it so when operations are added, and add each one to the fuzz test's range.

At run time, `WebLingoVirtualMachine` (`WebLingo.VM`) verifies a module, links its imports to the host's built-ins, and runs it, a call pushing a frame onto the VM's own stack (never .NET's), in a `WebLingoExecutionContext` (`WebLingo.Runtime`: owner worker, cancellation signal, instruction and resource budgets, runtime services). Given a loader (`IWebLingoModuleLoader`, which the compiler's `WebLingoModuleLoader` implements), it compiles a module the program imports while it runs (`Module.import`, specification, section 3.9) and joins it to the program, appending its tables and moving its instructions' indices to match: a running program's tables only grow, each kept as a field of the execution, never as a local of its dispatch method, which would then miss what is added. The semantics of values live in `WebLingo.Runtime`, not in the VM, so that another VM shares them: `WebLingoValue`, `WebLingoOperators` (arithmetic, comparisons and concatenation), `WebLingoValueFormatter` (a value as text), `WebLingoMembers` (members and indexing, `x.name`, `x.name(…)`, `x[i]`), `WebLingoExceptions` (which runtime errors a handler catches, the `Error` one becomes, and how one nothing catches is reported), `WebLingoMessage` (a value copied out of one heap whole and into another, for workers, specification, section 9, "M0.26 parts", part 1), `WebLingoTextBuilder` (a value's text, which stops where an instance's `toString()` must run, for the VM to run it as a call), `WebLingoTasks.cs` (tasks, heap objects, and `WebLingoScheduler`, the execution's queue of tasks ready to resume and its timers, which a VM runs its waiting frames by; and `IWebLingoExecutionClock`, the host's clock, given as `WebLingoExecutionContext.Clock`, without which the execution runs in virtual time), and `WebLingoHeap`, the execution's worker-local heap, where strings live and values refer to them by handle; its roots are the VM's frames, their registers and closures, which the VM gives the collector when it collects (`WebLingoHeap.Frames`, an `IWebLingoRootSource`), those from the first to the depth that runs, which `Run` keeps in a field where its own changes (`_depth`, as `frame = frames[_depth = --depth];`), rather than adding each call's as roots and removing them on its return, and its constants; so anything else that holds a value of the heap must be registered as a root too (`AddRoots`), or a collection frees what it refers to, and whatever changes the VM's depth, or replaces its frames' array (`Deeper`), keeps those fields current. A command that runs nothing loads no VM (the owner's request, 16 November 2026): `weblingo` names the VM only in a method of its own, which .NET does not inline (`OnVm`), and `VmLoadingTests` (`WebLingo.Conformance.Tests`) runs it in a load context of its own to check that only `run` loads it. A compiled file's header names its VM, a file of the stack VM's refused (WL4001). `write` and `writeLn` are `WebLingoWriteFunction` and `WebLingoWriteLnFunction` in `WebLingo.StdLib`, `std:console`'s, a native module (`std/console.dll`), which a program imports, beside `writeError`, `writeErrorLn` and the console's reading; `delay`, `WebLingoDelayFunction`, is `std:system`'s, which every program has without an import, a standard module the compiler makes and every program imports implicitly (`WebLingoStandardModules.IsImplicit`), an import of it allowed and meaning the same, and which exports any other built-in a host gives, a test's host giving the console's functions so (`WebLingoStandardBuiltins`); a page's own `write` and `writeLn` (`WebLingoPageWriteFunction`), which the template compiler declares for templates alone (`WebLingoBuiltinDeclaration.InTemplates`, `WebLingoCompilerOptions.IsTemplate`), write its response, and a handler writes it with `response.write`; the compiler makes `std:system` as it makes `std:json`, `std:html`, `std:bytes`, `std:datetime` and `std:regex`, whose classes it hides from a program that does not import them (`WebLingoStandardModules`; specification, section 3.9), `std:system` exporting whatever built-ins its implementation gives; the CLI, `WebLingoCommandLine`, is the host that gives them, loading them as `std:system`, a native module (see below), gives an execution the platform's monotonic clock (`DotNetClock`), finds the files a program imports (its `FileResolver`), and runs `run` and `check`, and, for `weblingo` only (`WebLingoCommandLineProgram.Bytecode`), `compile`, which writes a `.wlb` beside the source, its files named from the program's folder, never by the host's paths, `disasm`, and `run` and `check` of bytecode, which name its files again from its folder and load the native modules it names.

## Dependency Direction

Project references follow the specification, section 8.3:

- Core has no WebLingo project dependencies.
- Language depends on Core, not on Compiler or Runtime.
- Bytecode depends on Core, not on Compiler or VM.
- Compiler consumes Language and Bytecode.
- Runtime does not depend on Compiler.
- VM consumes Bytecode and Runtime.
- Hosting and the CLI compose the engine; framework-specific types do not leak into the core.
- All references form a directed acyclic graph.

![Dependency graph of WebLingo's product projects](Documents/dependency-dag.svg)

Arrows point from a project to a dependency. The diagram omits direct references already implied by another path.
The dashed arrow shows the native modules that the CLI builds and ships without referencing their assemblies at compile time.

Add projects (FastCGI, database providers, native adapters, `WebLingo.Hosting.Standalone`, the further test projects the specification lists) when their milestone begins, not before (specification, sections 8.2 and 13, WL-T008).

------

# 4. Development Environment

- Windows and Linux: both are development and target platforms; macOS a target platform too, on arm64 and x64, tried by CI alone, there being no Mac here (`Documents/macos-support.md`)
- .NET 10 SDK; `global.json` asks for 10.0.100 and rolls forward to the latest feature band
- C#, with `LangVersion` latest
- Target framework: `net10.0`, not `net10.0-windows`: nothing may depend on Windows
- `Directory.Build.props` gives every project nullable reference types, implicit usings, deterministic builds, and warnings treated as errors
- `Directory.Build.targets` makes the built-ins written in WebLingo constants: a project's `WebLingoSource` items, `.wlg` files beside the code that uses them (`WebLingo.Compiler/Builtins/`, `WebLingo.StdLib.Console/Console.wlg`, `WebLingo.StdLib.Db/Database.wlg`, `WebLingo.Hosting/Response.wlg`), become the constants of a class the build generates in `obj`, `WebLingoSources`, in the project's root namespace, each named by its file, its text with LF line breaks and its last one left out, by a task of MSBuild's own C# task factory, with no package (the owner's answer, 22 November 2026, A1 (a) of "Built-ins Written in WebLingo, in .wlg Files", for now). Edit a built-in in its `.wlg` file; the class is written only when its text changes. A toolchain other than MSBuild, Native C#'s, makes the same constants from the same files
- Central package management: versions are in `Directory.Packages.props`, never in a project's `PackageReference`
- Tests: xUnit v2 (2.9.3) through `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio`, run with `dotnet test` (section 8)
- Solution format: `.slnx`
- No IDE is required: the `dotnet` command line builds, tests and runs everything. Visual Studio 2026 or another IDE may be used, but nothing may depend on one.
- Releases: `.github/workflows/release.yml`, run when a tag `v<version>` is pushed, which makes every package on GitHub's Windows and Linux machines from the tagged commit, `SHA256SUMS` beside them, and drafts the release, a pre-release, its notes `Installers/release-notes.md`, which the owner reads and publishes; run by hand from the Actions tab, it makes the same as the run's artifacts, and no release (`Documents/beta-release.md`, section 5)
- CI: GitHub Actions, `.github/workflows/build.yml` at the repository root, which restores, builds in Release and tests the solution from its folder on `ubuntu-latest`, `windows-latest` and `macos-latest`, macOS since the owner's answer of 30 November 2026 (A1 (a) of "macOS Support"), on every push and pull request, and reports both platforms even when one fails (but see section 11)
- Repository: GitHub, `optimax/WebLingo`, branch `main`

The version-sensitive technologies here are .NET 10, C# at `LangVersion` latest, xUnit v2, ASP.NET Core 10, and the GitHub Actions in the workflow.

Do not replace the `.slnx` solution with a legacy `.sln` unless explicitly requested.

------

# 5. The Specification and Its Decisions

The specification marks each decision **Approved** (explicitly accepted by the project owner), **Proposed** (a recommendation that still needs confirmation or validation), or **Provisional** (deliberately undecided). Its decision register (section 1.1) and its open questions (section 10) list them.

- Implement what is Approved. Do not change an Approved decision, or work around it, without the owner's explicit approval.
- Do not treat a Proposed or Provisional item as Approved: not in code, in tests, in comments, or in documents. Where a task needs one of them settled, ask. Until it is answered, build so that the choice stays easy to change, and say which choice you made.
- Where the specification is silent and the work needs a decision, do not invent language semantics. Check the specification's stated intent and its open questions, then ask. A choice made only to unblock work is recorded in the specification as Proposed.
- Do not borrow JavaScript's behavior merely because JavaScript has it. WebLingo's semantics are its own, and where the specification has decided otherwise (mandatory semicolons, `var` and `const` without `let`, int64 overflow as an error), it wins.
- When the owner approves a decision, update the specification in the same change: the section concerned and the decision register, with the date.
- When a milestone's state changes, update the documents that report it: the specification's roadmap and status (sections 9 and 14), the solution's `README.md`, and the milestone's status document. The solution's version is the release's, `Version` in `Directory.Build.props`, `0.26` for the first beta, then `0.27` and so on, each release its own, which every assembly carries and `weblingo --version` and `wasp --version` print, the build's number after it, and its commit, `WebLingo 0.26 (2026.11.28.1530-841150b)` (the owner's decisions, 18 and 21 November 2026, and their answer of 28 November 2026; the specification's register, "Versions"): it is raised in a commit of its own as a release is made, before its tag, `v0.26`, which `.github/workflows/release.yml` refuses where it differs (`Documents/beta-release.md`, section 5), so that between two releases the version is the last one's and the build number tells builds apart; a milestone no longer raises it, as it raised it to `0.N.0` for M0.N until `0.26.0`. The build number is the build's UTC time, its year, month, day, and hour and minute, each part a number without a leading zero, `2027.1.5.7` for 00:07 UTC on 5 January 2027 (the owner's request, 25 November 2026; switched from local time to UTC on 26 December 2026), made in `Directory.Build.props` and every assembly's file version, so that a build more than a minute after the last compiles every project again, about 18 s here against 6 s for a build with nothing to do; `-p:BuildStamp=2026.11.21.0` gives a build a number of its own, which every assembly then carries, and leaves a build after it with nothing to do. So a run of the packages gives every publish of it one number, the run's start, `package.ps1`'s `-BuildStamp` and `package.sh`'s `--build-stamp` naming another, and the release workflow's first job one for both its machines, so that a release's every package names one build: a WASP zip holds what `wasp`'s publish has otherwise than `weblingo`'s, and with a number for each publish, one begun a minute after the other had every assembly of WebLingo's built again, differing, which GitHub's machine put into WASP's zips for x86 and arm64 (29 November 2026, "One Build Number for a Run of the Packages"). After the build number, the command lines print the commit the build was made of, its first seven characters, as git abbreviates it, `2026.11.28.846-841150b` (the owner's request, 28 November 2026): `Directory.Build.targets`' `WebLingoBuildCommit` gives every assembly the SDK's `SourceRevisionId`, which its own git task reads from the repository's files with no git program, as metadata, `Commit`, which `WebLingoCommandLine.Commit` reads, the file version staying four numbers, as Windows's version resource needs, and the product version the release's, which the uninstaller compares; a build outside a repository, from a source archive, has none, and prints the build number alone; a build of a working tree with changes not committed names the commit they were made on, and says nothing of them.

The specification defines the milestones (M0.1 to M0.8, section 9), the increments of M0.6 (M0.6.1 to M0.6.7, section 8.7), and the specification IDs (`WL-…`), so these may be named in tasks, handoffs and commit messages, with that section (`AGENTS.md`, section 14, "Referring to Work").

------

# 6. Architectural Rules for Code

The specification's guiding invariants (section 11) bind every change. In code they mean:

- **One semantics.** WebLingo behaves the same on every host (IIS, FastCGI, standalone, the CLI) and every toolchain (.NET now, Native C# later). A difference between hosts or toolchains is never visible to a script.
- **The portable core stays portable.** Code in the portable core uses only what `Documents/native-compatibility.md` allows: no ASP.NET Core, no ADO.NET, no `Reflection.Emit` or other generation of CLR code at run time, no .NET `Task` or `ValueTask` as WebLingo's asynchronous contract, and no direct `System.IO.File` in the runtime, which goes through the PAL. When portable code needs a .NET facility the inventory does not list, add it there, with its classification, in the same change, and ask if it is not obviously portable. `PortabilityTests` (`WebLingo.Architecture.Tests`) checks the built assemblies against the inventory's adapter-only, prohibited and unused rows, so a rule added there for the core is added to that test too.
- **Dependencies point one way** (section 3), and framework types (ASP.NET Core's, ADO.NET's) never leak into the portable core.
- **Minimal third-party dependencies.** Ask before adding any package to the portable core.
- **WebLingo is its own engine.** Do not execute WebLingo by delegating to an existing JavaScript engine (V8, Node.js, Jint, ClearScript), by translating it to C#, or by generating CLR code at run time. The released product must not need .NET, Node.js, V8 or PHP (specification, section 12.1).
- **The IR stays VM-neutral.** The bound tree and the lowered IR do not depend on the register VM, the owner's choice of 23 November 2026 (WL-BC002), so that the code generator alone knows its instructions.
- **One VM** (the owner's decision, 23 November 2026, WL-BC002; specification, section 5.2). The register VM is WebLingo's VM, and a feature that reaches the bytecode is built in `WebLingoCodeGenerator`, `WebLingoBytecodeVerifier` and `WebLingoVirtualMachine`, each with its tests. The stack VM, which every feature was built on too from 13 November 2026, and its tests, were removed then; the commit before, tagged `stack-vm-end`, has them. Property access, async suspension, template output and I/O-bound work each have a benchmark workload (`WebLingoWorkloads`).
- **One implementation of classes** (the owner's request, 14 November 2026; specification, section 3.7). A class's declaration, an `extend` block, and a program building a class while it runs (`new Class`, `setMethod`, `setProperty`, assigning a static member) go through the same methods of `WebLingoHeap`: `TryMakeClass`, `GiveConstructor`, `TrySetMethod`, `TrySetStaticMethod`, `TryDeclareStatic` and `TrySetConstant`; the VM's `TryGiveMembers` only makes the closures it gives them. A new kind of class member gets one such method, which both use; a change to a class's methods gathers anew only that class's, unless another extends it.
- **WASP writes no bytecode to disk** (user decision, 2026-11-16; specification, section 5.1). Wherever WASP runs pages, in `wasp` and in the web hosts, it compiles and caches them in memory only, and never writes a bytecode file; `WaspTests` checks that `wasp` leaves an application's folder as it found it.
- **WebLingo is installed once per server** (user decision, 2026-11-16, WebLingo replacing PHP; specification, section 6.9). A server installs WebLingo once, `wasp`, `weblingo` and the standard modules in one folder, which `WebLingo/publish.ps1` publishes, `C:\Program Files\WebLingo` on Windows, and every site shares it, as PHP's sites share PHP: a site is its own files and its `web.config`, never a copy of the runtime, and an example's deployment says so. A site's pages, modules and other files sit beside its `web.config`, its folder being `wasp`'s root, as a PHP site's do (user decision, 2026-11-16), so that nothing IIS writes may go in it: its `web.config` sends `wasp`'s output, when enabled, to `C:\inetpub\logs\WebLingo`, since a log in the site would be served, and each write to it would reload the application, whose reload is written to the log in turn.
- **Bytecode is verified before it runs.** Malformed bytecode fails verification; it never crashes the VM.
- **Bad input gives diagnostics, not crashes.** Malformed source produces diagnostics with stable codes and source spans, and the parser recovers far enough to report more than one error. A diagnostic code, once assigned, keeps its meaning; use the codes the specification suggests (section 8.4), and ask before starting a new range.
- **Secure by default.** Template output is escaped for where it stands in the page's HTML unless it is explicitly raw (specification, section 13, "Context-aware escaping"); filesystem, network, database and native access goes through capabilities; resource use is bounded.
- **Templates ship whole.** Includes, layouts and parameterized components are all required in the first `.wasp`-capable release (WL-T001 to WL-T008); none of them is deferred to a later one.
- **Ownership is explicit.** Mutable heaps are worker-local, data crosses workers only by explicit transfer, `dispose()` releases resources deterministically, and the tracing GC reclaims script-object memory. Disposal and GC are separate.
- **Hot reload is atomic.** A reload swaps whole, fully initialized application generations; no request sees a partly initialized one.
- **Vertical slices first.** Get the pipeline working end to end on a small subset (source, lexer, parser, binder, lowered IR, bytecode generator, verifier, VM) before widening the language or the hosting.

------

# 7. Source Text and Positions

WebLingo source is read on Windows and Linux, from files that may end their lines with CRLF or LF. The compiler and the runtime must not depend on the platform's line ending (`Environment.NewLine`), path separator, current culture, or file-name case rules.

Be careful when translating between:

- .NET string indices (UTF-16 code units), which the scaffold's `WebLingoSourceSpan` and lexer use today,
- UTF-8 byte offsets, which serialized offsets and source maps use (specification, sections 8.4 and 14),
- Unicode scalar values, which string indexing and `length` count (M0.1),
- the one-based line and column numbers that diagnostics report.

`WebLingoSourceText` (`WebLingo.Core`) is the one place that turns a position into a line and a column. Which characters end a line (CRLF, LF, CR) and how a column is counted (in Unicode scalar values) are proposed in the specification, section 15.2, and not yet decided: change them only there and in `WebLingoSourceText`, with the owner's decision.

## Implementation Choices

Where the specification is silent, the choices M0.6 made are listed, as Proposed, in its section 15.2 (section 5 above). Each is made in one place in the code, named in that table where it is not obvious, so that the owner's decision changes one place. The diagnostic codes are constants in `WebLingoDiagnosticCodes` (`WebLingo.Core`); a new one is added there and to the specification's section 8.4.

------

# 8. Building and Testing

For a Windows release, run `Installers/Windows/package.bat`. Each WebLingo ZIP contains `Install WebLingo.bat`
and `setup.wlg` at its root. The launcher starts the bundled runtime from the extracted
directory. PowerShell elevates only `install.wlg`. The original process handles file registration and calls the
current user's VS Code CLI to install the offline `VSCode/WebLingo.vsix` from the runtime installation.
The packager builds this VSIX once from `Editors/VSCode/package.json` and the assets it names. Where Visual Studio
2022 or 2026 is installed, the packager also builds `Editors/VisualStudio` with its `build.ps1`, which compiles against
that Visual Studio, into each runtime as `VisualStudio/WebLingo.VisualStudio.vsix`; elsewhere the zips leave it out.
Setup then finds each Visual Studio with `vswhere.exe` and offers the extension to those without it, by the Identity in
its manifest, in this account's `%LOCALAPPDATA%\Microsoft\VisualStudio\<major>.0_<instance>\Extensions`, and installs
it with that installation's own `VSIXInstaller.exe /quiet /instanceIds:<instance>` once Visual Studio is closed, an
extension of the user's, without elevation. Each WASP ZIP contains `Install WASP.bat` at its root, since it carries no
runtime: it finds WebLingo's installed `weblingo`, in Program Files, Program Files (x86) or on the PATH, and has
PowerShell run `iis-install.wlg` with it as administrator, in a window of its own, giving back its exit code; run from
a console, `weblingo run iis-install.wlg` takes the script's options, `iis=no` and `target=`. Its tests ran it here
with `-Verb RunAs` left out (29 November 2026), a test may not approve the administrator's prompt.

`Installers/Windows/Uninstall WebLingo.bat` and `uninstall.ps1` ship in the runtime so uninstall works after the
download is deleted. PowerShell runs independently of the executable it removes. The package inventory names the
runtime files with SHA-256 hashes and identifies files WASP also uses. Installation retains the original raw machine
PATH and records the user's association values, whether VS Code already had the extension, and which Visual Studio
installations setup adds its extension to. Uninstall uses those records under the original user and elevates only the
machine cleanup, removing Visual Studio's extension, `VSIXInstaller.exe /quiet /uninstall:<id>`, from those alone, once
Visual Studio is closed. Its tests, `Installers/Windows/tests/uninstall.ps1`, replace `Find-Code`, `Find-VisualStudio`,
`Test-VisualStudioRuns` and `Invoke-VsixInstaller` with their own, and keep Visual Studio's data in their scratch
folder, so that no test reaches this account's VS Code or Visual Studio.

For Linux, run `Installers/Linux/package.sh` on Linux, with the .NET 10 SDK, GNU tar and `dpkg-deb`
(`Installers/Linux/readme.md` is a user's steps): `install.sh` copies its archive's `WebLingo` folder to
`/opt/weblingo`, replacing an installation there, never a folder holding anything else, and links
`/usr/local/bin/weblingo` and `/usr/local/bin/wasp` to it, `--prefix` and `--bin` naming other folders, its links
recorded in the installation's `links` for its `uninstall.sh`; the Debian package installs the same files in
`/opt/weblingo`, linked from `/usr/bin`, depending on the libraries a self-contained .NET program needs. CI's job
`linux-installer` (`.github/workflows/build.yml`) makes the x64 packages on `ubuntu-latest` and runs
`Installers/Linux/tests/test.sh` on them on every push, then `Installers/Linux/tests/serve.sh`, which serves
`Examples.wasp/example1` from WebLingo installed by the archive, through `wasp fastcgi` behind nginx and Apache httpd's
`mod_proxy_fcgi`, and through `mod_fcgid`, the distribution's packages, as the WASP User Manual's section 18 configures
them. The development machine has WSL 2 with Ubuntu 26.04, where the same three scripts run as CI runs them (27 November
2026): Microsoft's .NET 10 SDK in `~/.dotnet` there, installed by `dotnet-install.sh`, and nginx, Apache httpd,
`libapache2-mod-fcgid` and ICU by apt, their services disabled, so that only the scripts start them; the repository cloned
into WSL's own disk, `git clone /mnt/c/…/WebLingo ~/WebLingo`, so that a build there never writes the Windows checkout's
`bin` and `obj`; `package.sh` run as the account, with `PATH` and `DOTNET_ROOT` naming `~/.dotnet`, and `test.sh` and
`serve.sh`, which use `sudo`, as root, `wsl -u root`. Publishing for Linux on Windows would restore .NET's Linux runtime
packs from NuGet, which the Windows side does not have.

On Windows, double-click `build.bat` in the repository root to publish and install the current checkout, including
the CLI's VS Code debug adapter. It runs `publish.ps1` from the solution folder, then requests administrator rights
for the installer. With IIS it uses `Scripts/install-weblingo.wlg` to update the shared WebLingo and WASP files
and restart affected application pools. Without IIS it passes the same published folder to `Scripts/install.wlg`.

`WebLingo/publish.ps1` and `Installers/Windows/package.ps1` share `WebLingo/Runtime.pubxml`, which excludes debug
symbols and satellite resource assemblies from the published files, and `Installers/Linux/package.sh` shares it too.
`WebLingo.Cli.csproj` sets the installed name of each native module on its project reference. The copy uses the assembly path MSBuild returns for that reference, so it follows the build's output directory, including runtime-specific and custom artifact paths.
The profile compiles a publish ReadyToRun wherever it names a runtime, `-r win-x64` or `--use-current-runtime`, as each
of the three does: every assembly, the native modules in `std/` and `windows/` among them, which the publish copies as
files and the profile marks for compiling (`PostprocessAssembly`), but the VM's, which it leaves to the JIT ("ReadyToRun
Leaves the VM to the JIT", section 11); `-p:PublishReadyToRun=false` publishes without it. The SDK compiles with
crossgen2, `microsoft.netcore.app.crossgen2.win-x64` on Windows, of the runtime's version, which a publish restores from
nuget.org into the NuGet cache, once, as it restores the runtime packs, and which compiles for x86 and arm64 too. A local publish also removes earlier copies
of those files from its publish folder and drops the language directories when empty. The Windows installer
continues to preserve files already installed that are absent from its source.

Tests use xUnit v2 (2.9.3) with `Microsoft.NET.Test.Sdk`, run by `dotnet test` through VSTest. Do not use xUnit v3 or Microsoft.Testing.Platform APIs and command-line conventions here; changing the test framework needs approval (section 12).

These commands are known to work (2026-11-12, Windows, .NET SDK 10.0.404), from the solution folder; the third runs one test class:

```bash
dotnet build WebLingo.slnx -c Release
dotnet test WebLingo.slnx -c Release --no-build
dotnet test tests/WebLingo.Language.Tests -c Release --no-build --filter "FullyQualifiedName~LexerTests"
dotnet run --project src/WebLingo.Cli -c Release --no-build -- --version
dotnet run --project src/WebLingo.Cli -c Release --no-build -- run samples/Arithmetic/arithmetic.wlg
dotnet run --project src/WebLingo.Cli -c Release --no-build -- compile samples/Arithmetic/arithmetic.wlg
dotnet run --project src/WebLingo.Wasp.Cli -c Release --no-build -- run page.wasp
dotnet run --project benchmarks/WebLingo.Benchmarks -c Release --no-build
dotnet run --project benchmarks/WebLingo.Benchmarks -c Release --no-build -- --compare
```

The benchmark (section 3) writes a Markdown table: each workload's median and fastest time, the instructions a run executes, what it allocates, and its code's size. Its times are only comparable when they come from one run of it, in Release, on an otherwise idle machine; `--runs`, `--warm-ups` and `--workload` change what it runs. It turns .NET's tiered compilation off (`TieredCompilation` in its project), so that every method is fully optimized from its first call and no VM is timed while .NET still compiles it.

- For a solution build, build all projects. Select tests by the change's possible effects as described in `AGENTS.md`, section 7. For example, changes to a script under `Examples.wlg` can affect `ExamplesTests`. Adding a batch file that invokes the existing CLI build calls for exercising that file directly.
- Each behavior in the specification's conformance table (section 8.6) has a test in `WebLingo.Conformance.Tests`, which runs programs through the CLI as files; a new conformance case goes there too. Template tests go into `WebLingo.Templates.Tests` (specification, section 13), which runs each page, and `wasp` end to end.
- A new portable project gets its row of allowed references in `DependencyTests` (`WebLingo.Architecture.Tests`), from the specification's section 8.3.
- A test of malformed input checks the diagnostic's code and span, not only that compilation failed.
- Tests must pass on Windows and on Linux: no hard-coded `\` or `\r\n`, drive letters, absolute paths, or culture-dependent formatting and parsing.
- A test of language semantics is changed only after the new behavior was approved (section 5).

### Comparing with other languages

`WebLingo.Benchmarks --compare` runs each program of `benchmarks/WebLingo.Benchmarks/Comparative/` as a process of its runtime's: `weblingo`, the one built beside the benchmark, from source and compiled, in a copy of the programs, in the system's temporary folder, removed after; and `node`, `node --jitless`, `python` and `lua`, found on the PATH, or where `--node`, `--python` and `--lua` name them, and `--weblingo` another `weblingo`. A runtime that is not found is left out, and said so; `--program` and `--runtime` choose what it runs, `empty` always, since its second table takes each runtime's start-up away. A program in each language writes the same one line, which the comparison checks; a new program is added in all four, with its line in `WebLingoComparison.Programs`, and its numbers in the specification's section 5.6. `ComparisonTests` (`WebLingo.VM.Tests`) checks that each program is written in every language, runs WebLingo's, and runs the command on WebLingo alone, so that no test reaches another language's runtime installed on the machine. Those measured (23 November 2026), installed by the owner for the whole machine, found on the PATH: Node.js 26.13.1, its current LTS, from nodejs.org's installer, `node-v26.13.1-x64.msi`, 36,564,992 bytes, SHA-256 `0398ced8446e119478c724d1aa37c5afd6aa1a76fceab12787eb9714c5ed8b45`; Python 3.14.10; and Lua 5.4.6, PUC-Rio's, as `lua -v` names it.

### Measuring WASP under load

`WebLingo.Benchmarks --load` (`WebLingoLoad`, `WebLingoLoadSite`) serves the load site, `benchmarks/WebLingo.Benchmarks/LoadSite`,
copied with a SQLite database of its own into the system's temporary folder, by the `wasp` built beside the benchmark, which
it references for that: `wasp serve`, WebLingo's own server, which `--host standalone` names too; with `--host aspnetcore`,
`wasp serve --host aspnetcore`, ASP.NET Core's; or, with `--host fastcgi`, `wasp fastcgi` behind nginx, on Windows unpacked from the repository's
`WebServers` folder, on Linux the system's, `/usr/sbin/nginx`, run in the foreground from a folder of the run's own, its
first error log (`-e`) and its temporary files there, so that an account that is not root runs it, each stopped and the
copy removed after; or the site at `--url`, as IIS serves it. Clients, each with a
connection and cookies of its own, ask for each page at once, 1, 4, 16, 64 and 256 of them unless `--clients` says, for 10 s
after 3 s of warming up (`--seconds`, `--warm-up`), every answer checked; it writes a Markdown table of each page's throughput
and latency and the server's working set and handles, and exits 1 where an answer was wrong. `--reload SECONDS` replaces
`hello.wasp` every quarter of a second while clients ask for it, every answer one version's whole; `--soak HOURS` asks for the
pages in turn, a row every `--sample` minutes, 10 by default, and with `--reload-every SECONDS` replaces `hello.wasp` that
often, which reloads the site, its report giving, after the warm-up, each measure's growth for each reload, one that keeps
rising a failure, exit 1 (`WebLingoSoakTrend`); its measures the server's private bytes, its .NET heap, its handles and
its threads, the heap its `System.Runtime` counters' `gc-heap-size`, read as `dotnet-counters` reads it, every 10
seconds at most (`WebLingoServerCounters`), under `wasp serve` and `wasp fastcgi`, which the benchmark starts, not a site
at `--url`. `sqlserver.wasp` reads the machine's SQL Server, `localhost`,
`master`, a page it cannot answer left out. The clients run on the same machine as the server, so that its numbers are
the machine's, shared; run it on an otherwise idle machine. Its numbers are in the specification's section 5.6, "Under load".
With `--site forum` and `--url`, it asks for WebLingo Forum's pages instead, served there, its database made by its
`setup.wlg`: its front page, its first board, its first topic and a search (`WebLingoLoad.ForumPages`), their numbers
in `Documents/weblingo-forum.md`, section 6, part 10. `--prepare FOLDER` measures nothing: it makes the load site in
`FOLDER` for IIS to serve, its pages and a `web.config` that runs `C:\Program Files\WebLingo\wasp.exe` in `site`, its
SQLite database in `load-data`, unpooled so that the file is let go once made, and writes the `Scripts` commands that add
it to IIS, `wasp.load` at `https://load.wasp.localhost/`, and give its pool a SQL Server login; made again, its pages are
replaced and its database kept. With `--url`, `--folder FOLDER` names the folder `--prepare` made the site in, so that
`--reload` replaces its page there, and leaves the folder as it is after. `LoadTests` (`WebLingo.VM.Tests`) checks its
pages, its options, `--prepare` and its `web.config`, read as XML, as IIS reads it, not the load.

### Measuring workers

`benchmarks/WebLingo.Benchmarks/Workers` holds scripts that `weblingo run` measures `std:workers` with, which no build
compiles: `split.wlg below=2000000 parts=8 rounds=5`, a count of primes split across a pool against the same on one
worker, and `copies.wlg`, a message's copy by its size, each beside `primes.wlg`, whose functions the pool runs. Their
numbers are in the specification's section 5.6, "Workers"; run them on an otherwise idle machine.

### Trying FastCGI with nginx and Apache

`WebServerTests` (`WebLingo.Templates.Tests`) runs `wasp fastcgi` behind nginx, and behind Apache httpd through `mod_proxy_fcgi` and through `mod_fcgid`, as the WASP User Manual's section 18 configures them, on Windows, each unpacked from its download into a folder of its own, listening on 127.0.0.1 only, and stopped. The downloads are kept in the repository's `WebServers` folder, which git ignores, the one zip file of each in a folder of its own; a test whose download is not there is skipped, and so is each on another platform. Those tried (the owner's go-ahead, 17 November 2026), to download again, the same files, for the same results:

| Folder | File | From | Bytes | SHA-256 |
|---|---|---|---:|---|
| `WebServers/nginx` | `nginx-1.30.6.zip` | `https://nginx.org/download/nginx-1.30.6.zip` | 2,773,293 | `c6ee35edb0a861063323f709192ae50d1eefaf2ea7d00678bd2b22d8542dc61e` |
| `WebServers/httpd` | `httpd-2.4.71-261112-Win64-VS18.zip` | `https://www.apachelounge.com/download/VS18/binaries/httpd-2.4.71-261112-Win64-VS18.zip` | 14,518,924 | `44961a929dff16b767b3adbcea55760a942a00239b2891dc55806be34029e1fc` |
| `WebServers/mod_fcgid` | `mod_fcgid-2.3.10-win64-VS18.zip` | `https://www.apachelounge.com/download/VS18/modules/mod_fcgid-2.3.10-win64-VS18.zip` | 44,638 | `a92808ef3069366c8fcc939f5449f119ed4f0e37eda5575d1fe265e6937ab88a` |

Apache Lounge's build needs Microsoft's Visual C++ Redistributable for Visual Studio 2017–2026, 14.52 or later. A console's httpd stops on Ctrl+C alone, Ctrl+Break restarting it, and no other process can send it Ctrl+C: the tests stop it by force, with what it started, `mod_fcgid`'s `wasp` among them; nginx stops by `nginx -s stop`.

### Trying MySQL and PostgreSQL

`MySqlTests` and `PostgreSqlTests` (`WebLingo.Conformance.Tests`) run `std:db`'s tests that SQL Server has, and `WaspServeTests.SessionsAreKeptInMySql` and `SessionsAreKeptInPostgreSql` (`WebLingo.Templates.Tests`) a site's sessions in each, their table made by `wasp sessions create`, a session kept and locked, as in SQL Server, on servers the tests run themselves (`DatabaseServer`, which both projects share), on Windows: a test process unpacks a server's own files from its download into a folder of its own, under `weblingo-database-servers` in the system's temporary folder, makes a cluster there, its administrator without a password, MySQL's `root` and PostgreSQL's `postgres`, and starts the server once, when a test first needs it, on a port of the system's choosing, listening on 127.0.0.1 only, in a few seconds; each test makes a database of its own on it and drops it after. The server is in a job object of the test process's, which ends its processes when it closes, so that it ends with the process, however the process ends; and the process holds a lock file in the server's folder while it runs. The test host is ended before its cleanup at its end has removed the folder, so that the next test process to start a server removes the folders earlier ones left, each once no process holds its lock file: a run's, some 320 MB for each test project that started both servers, 650 MB for the whole suite's, stays until then. The downloads are kept in the repository's `Databases` folder, which git ignores, the one zip file of each in a folder of its own; a test whose download is not there is skipped, and so is each on another platform, CI's among them. Those tried (the owner's go-ahead, 25 November 2026), to download again, the same files, for the same results:

| Folder | File | From | Bytes | SHA-256 |
|---|---|---|---:|---|
| `Databases/mysql` | `mysql-8.4.13.1-winx64.zip` | `https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.13.1-winx64.zip` | 281,355,352 | `b96b13299bd0e74deaf543ae77d7aea5dac57bfae24ae30902d8899912a43382` |
| `Databases/postgresql` | `postgresql-19.0-2-windows-x64-binaries.zip` | `https://get.enterprisedb.com/postgresql/postgresql-19.0-2-windows-x64-binaries.zip` | 68,546,952 | `a8f9cf38f72c403f31bf3ef9db0c441924fae0cada0d61850afa590d5eca55a1` |

MySQL Community Server 8.4.13.1, its LTS release, from dev.mysql.com's page for 8.4, which gives its MD5, `d05e97a33b1bb0f49d88f09447bc3f9c`, which it has; PostgreSQL 19.0's binaries for Windows, from EnterpriseDB's page of them, which gives no checksum. Of MySQL's, the tests unpack `mysqld.exe`, the libraries beside it but the debug builds', and `share`, some 90 MB of its 1.3 GB; of PostgreSQL's, `bin`, `lib` and `share`. PostgreSQL's server refuses to run with an administrator's rights, its documentation says, so that its tests run from a terminal that is not elevated, as a developer's is not.

## A Finished Task's Checks

These checks apply at task completion and on `main` after landing. Test selection and reuse follow `AGENTS.md`, sections 7 and 11.

- the Release build of the whole solution, with no warnings (warnings are errors here);
- any tests whose results the change could affect, including tests in dependent projects.
- when the task changes what the `weblingo` CLI or `wasp` does, the CLI run on the samples and the programs the task affects, and `wasp` on the pages it affects.

Only Windows is tried locally. Linux is tried by CI, on a push, which needs the user's go-ahead (and see section 11), so a task's notes say that Linux was not tried.

------

# 9. Regression Areas

A small change in one stage of the pipeline can change the behavior of every later stage. Beyond what `AGENTS.md`, section 8, asks, consider the effects on:

- source spans and the line and column numbers of diagnostics,
- diagnostic codes, messages, and the order diagnostics are reported in,
- token kinds and keywords (`let` is reserved and never a declaration keyword),
- the approved semantics: block-scoped `var` and `const`, each in scope from its declaration on and always initialized, mandatory semicolons, the numeric categories, int64 overflow as a runtime error, string length in Unicode scalar values,
- bytecode verification, and the VM's behavior on bad input,
- the CLI's commands, output, and exit codes,
- the project dependency graph and the portability inventory.
- the documentation that describes it all.

------

# 10. Licensing, Dependencies and Publication

**The whole repository may become public** (user decision, 2026-11-12; specification, section 8.2), not only the solution folder. Put nothing into it that should stay private: no personal data or contact details, credentials, keys or tokens, paths or names of private machines and drives, or private notes. This holds for every file, `TO-DO.md`, `DONE.md` and `HANDOFF.md` included, and for commit messages.

WebLingo is free and open source under the MIT License (the owner's answer, 24 November 2026, A1 (b) of "A License and a Security Policy"; specification, section 12): `LICENSE`, at the repository's root, covers the whole repository, its documentation included, and every package an installer makes carries it, beside WebLingo's programs (`Installers/Windows/package.ps1`, `Installers/Linux/package.sh`). `SECURITY.md`, beside it, says how to report a vulnerability. Source files carry no license headers, and the assemblies no license metadata, none being published as a package; a file copied from another product keeps that product's terms, and is named in the task's notes and the commit message.

`THIRD_PARTY_NOTICES.md`, at the root, is the inventory of what WebLingo ships (the owner's answer, 25 November 2026, A4 (a) of "A License and a Security Policy"; specification, section 12.3): each package `weblingo`, `weblingow` and `wasp` are built with, its own dependencies included, with its version, its license, its copyright and which program uses it; the runtimes the self-contained packages carry; each license's text; and the notices Microsoft gives for .NET's libraries and runtimes, each package's `THIRD-PARTY-NOTICES.TXT`, as it is. Every package an installer makes carries it beside `LICENSE`. A package added, upgraded or removed, its own dependencies included, updates it in the same change: its row, a license's text it brings, and the notices of a .NET version it brings, copied from the package's own `THIRD-PARTY-NOTICES.TXT` in the NuGet cache, as well as naming it, its version and its license in the task's notes and the commit message; `ThirdPartyNoticesTests` (`WebLingo.Architecture.Tests`) fails while the table "Packages" differs from the packages the programs' `.deps.json` files name. A test's or a tool's package, which no installer ships, is not listed.

## Publishing Final Artefacts

Final distribution packages are published to `%OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo` (`AGENTS.md`, section 11, "Publishing") by `Installers/publish.ps1` (invoked by `Installers/publish.bat`), run on demand after building packages rather than automatically after every task. The script reads the drive letter exclusively from `OPTIMAX_PUBLISH_DRIVE` and exits with an error if the variable is unset or the drive is unavailable, publishing nowhere else; no tracked file names a drive letter, server, or private path.

By default, `Installers/publish.ps1` copies all packages in `Installers/` matching the current `<Version>` (`WebLingo/Directory.Build.props`) and `<PackageVersion>` (`WebLingo/src/WebLingo.Embed/WebLingo.Embed.csproj`) — managed Windows WebLingo and WASP ZIPs, native Windows WebLingo+WASP MSIs and ZIPs, Linux and macOS WebLingo tarballs and `.deb` packages, and native MaxLingo ZIPs and tarballs — plus `WebLingo/packages/WebLingo.Embed.<PackageVersion>.nupkg` when present, verifies every copied file's SHA-256 against its source, and refreshes `SHA256SUMS` in `%OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo` (switches: `-AllVersions`, `-SkipNuGet`, `-Clean`, `-WhatIf`). `build.bat` installs into `C:\Program Files\WebLingo` for local IIS sites' `web.config` (the owner's decision, 16 November 2026) and is not a publish destination.

**GitHub releases (owner decision, 31 December 2026):** `.github/workflows/release.yml` stays responsible for building and testing the 18 managed packages across Windows, Linux, and macOS on `v*` tags and creating the draft GitHub pre-release. Any locally built native (`ncs`) packages included in a GitHub release are uploaded to that draft release from `%OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo`, refreshing the draft's `SHA256SUMS`.

------

# 11. Known Traps

### CI Runs Only on a Push

CI is the only place Linux is tried, and it runs on a push or a pull request, which needs the user's go-ahead: work not yet pushed has been tried on Windows only. Until 2026-11-12 the workflow was in the solution folder, where GitHub Actions does not look (it reads `.github/workflows` at the repository root only), so it never ran; its first run, from the root, passed on both platforms (CI run 1, 12 November 2026, commit `5229806`). Keep the workflow at the root and its `working-directory` pointing at the solution folder.

The run logs need a signed-in GitHub account with rights to the repository; the run's page and its result do not. So a test that fails is written as an error annotation of the run, its name and the first lines of its message and stack (`.github/scripts/test-failures.py`, reading the test step's TRX files), which anyone reads through GitHub's API, `/repos/optimax/WebLingo/check-runs/<job id>/annotations`, the job's id from the run's `/jobs`; a test host that crashed leaves none failed, and says so.

### Subprocesses Can Keep Capture Pipes Open After Their Launcher Exits

The .NET subprocess runner establishes containment before the launched program starts. Windows attaches it to a job object at creation. Linux starts it as a process-group leader and waits to reap it until both output pipes close, keeping the group ID reserved until capture finishes. A timeout or output overflow terminates the job or process group even if the launcher already exited. On Linux, processes that explicitly leave the group are outside its reach. Windows ends a process `TerminateJobObject` terminates after that call returns, the process's files open until it has: so `WindowsProcessCapture.Stop` opens the job's processes before it terminates the job, and waits for each, 5 s in all, `process.run` failing only once they have ended; until 24 November 2026 it waited for the launcher alone, so that a test reading a file its dying descendant still held failed on `windows-latest` with a sharing violation. Linux's `Stop` signals the group and reaps the launcher without waiting for the rest, an open file not keeping a script from removing it there.

`ConsoleTextTests.CaptureFailureStopsADescendantAfterTheLauncherExits` tests this with a launcher whose descendant must start before the capture's timeout ends. On Windows, the launcher is a PowerShell, which starts the descendant, a cmd, with .NET's `Process.Start`, unredirected, so that the descendant shares its console and inherits its standard handles, the capture's pipes, and writes the descendant's id for the test; the cmd waits two seconds for the launcher to have exited, then, for an overflow, types 8,192 bytes from a file the test wrote, and holds the pipes with a `ping` that writes nowhere. Until 24 November 2026 the descendant was a PowerShell too, and the launcher once compiled C# with `Add-Type` to start it, more than 6 s on GitHub's `windows-latest` runner, where a timeout of 6,000 ms failed the test twice (2026-11-20 and 2026-11-21), and one of 20,000 ms once (2026-11-24), the other test projects running beside it; and two PowerShells without it took more than 20 s on this machine under load ("Flaky Tests Found Under Load"). Its timeout is 20,000 ms, which the case without an overflow lasts. Give a subprocess test's timeout seconds of room above what its processes' start takes on a development machine. On Linux, a process that has ended is a zombie, `Z` in `/proc/<pid>/stat`, until it is reaped, and `X` while it is: the test counts both as ended, and its cleanup allows for the descendant's ending between its check and its kill, which failed it once on `ubuntu-latest` (2026-11-21).

### The Thread Pool Runs Out Under Load

A test host runs its tests' classes at once, and their scripts' work off the worker runs on .NET's thread pool, blocking a
thread for a database, a file, a subprocess or a mail server (the scheduler host's `RunBlocking`). On a loaded machine the
pool may then give nothing else a thread for tens of seconds, the thread-pool's own starvation detection being slow while
the processors are busy: so work a test waits for, its own server's or client's, does not run on the pool, but on threads
of its own (`SmtpTestServer`, `DebugAdapterSession`, whose pipes `ReadAsync` and `WriteAsync` reached through the pool),
and code already running on a pool thread does not wait there for asynchronous work, which needs another of the pool's
threads to complete: `WebLingoSmtpClient` connects and makes its TLS handshake synchronously. The product's own blocking
work off the worker runs on threads of WebLingo's own, `DotNetBlockingPool`, four for each processor at most, the rest
queued, work that waits for a pooled connection on three of every four at most, so that a request holding a connection
never waits for a thread behind the requests waiting for one, which deadlocked SQL Server's page at 256 clients
(`RunBlocking`'s `opensConnection`; specification, section 6.10), and an open of a database whose pool is full waiting
in the queue, holding no thread, until its gate has a place (`IWebLingoConnectionGate`, `RunBlocking(work, gate)`), never
.NET's pool, which a site on SQL Server
starved under 64 clients and more (specification, section 6.10). Until 24 November 2026
both did, and the suite, run under load ("Flaky Tests Found Under Load", two runs at once beside a process spinning on
every processor), failed in five of its first six runs, on a mail test whose server waited 10 s for a TLS handshake, or a
client a minute for its greeting, and on the debugger's tests; a session test whose request was left before its delay spun
for ever. A test that waits for something by a time of its own gives it seconds of room on a loaded machine, and a server's
own time, SQL Server's to make a database, 0.35 s idle and 35 s loaded, as much as it takes; and a process a test starts is
one that starts fast where it can, a cmd rather than a PowerShell, two of which once took more than the capture test's 20 s
to start.

### ReadyToRun Leaves the VM to the JIT

A publish compiled ReadyToRun (`WebLingo/Runtime.pubxml`) runs each method's precompiled code first, which .NET compiles
again, optimized, once the method has been called 30 times, and never while a call of it runs: precompiled code has no
place where .NET can move a running loop into an optimized copy (on-stack replacement), as the JIT's first tier has. And
it inlines nothing from an assembly other than its own, the runtime's `WebLingoValue` and its operators, and .NET's own
collections, among it. The VM's dispatch method, `Run`, is called once for a program and loops for all of it, so it
would stay in its precompiled code: precompiled with the rest, `loops` took 2.5 times as long as without ReadyToRun, and
`calls`, `closures`, `arrays` and `objects`, compiled, 12 to 31 percent longer (26 November 2026). Left to the JIT
(`PublishReadyToRunExclude`), it starts in the first tier and goes on in its optimized code once its loop has run long
enough, as without ReadyToRun, and every program is faster (the specification, section 5.6, "Where the time goes", cause
7). The runtime's assembly is precompiled, since leaving it to the JIT too made every program 2 to 56 percent slower.
A precompiled method called often reaches its optimized code later than a method the JIT compiled first: .NET compiles
it again with instrumentation first, then optimized with what that measured (dynamic PGO). So the benchmark published
with ReadyToRun, run in one process with 8 warm-ups, ran `bytes`, whose hot code is the runtime's, 1.37 times as long
as without, 1.09 after 30 warm-ups, and the same after 100, about a second of its work ("ReadyToRun's `bytes` Slower in
a Long-Running Process", 27 November 2026): a process that runs for long, as `wasp` does, loses nothing. Which methods
.NET compiled, and at which tier, `DOTNET_JitDisasmSummary=1` lists, `DOTNET_JitStdOutFile` naming the file. So an
assembly whose hot code loops for long in a method called once is left to the JIT; a comparison of publishes in one
process warms up for a second or more; and a change that moves the dispatch
loop, or what it inlines, into another assembly, or a loop that runs long into the runtime, is measured on the published
programs, the comparison's `--weblingo` naming the publish's `weblingo`, and on the benchmark published with
`-p:TieredCompilation=true`, as well as on the benchmark as built, which publishes nothing.

### A Token's Callbacks Run Last First

.NET's `CancellationTokenSource` runs the callbacks registered on its token in the reverse order of their registration,
a linked source's among them, which is one. So a host that must cancel a request, then wake it where it waits to see
the cancellation, does both in one callback, in that order: the standalone host's `Gone` (`WebLingoHttpServer`),
FastCGI's `HandleAsync` (`WebLingoFastCgiServer`) and ASP.NET Core's adapter's `Cancel` (`WebLingoAspNetCore`). Until
26 November 2026 the standalone and FastCGI hosts registered the cancellation first and linked the wake to the token
after it, so that a request whose client went was woken first, saw no cancellation, and waited again, for what its wait
had left, a minute in `StandaloneHttpTests.AClientThatGoesEndsItsRequest`, which failed in about half the runs of the
whole project and never alone. `AClientThatGoesWhileItsRequestBeginsEndsItEachTime` and FastCGI's
`ARequestTheWebServerGivesUpWhileItBeginsEndsEachTime` (`WebLingo.Templates.Tests`) give a request's going at once and
a moment after, 80 times, and found it within 15 tries before the fix. A test of such a race has its page wait once,
for long: a page that waits in short steps sees the cancellation at its next step, and hides the fault.

### The VM Repeats Part of the Runtime's Arithmetic

For speed, the VM does the arithmetic and comparisons of two int64s, or of two binary64s, in its dispatch loop, and leaves everything else, and every error, to `WebLingoOperators` (`WebLingo.Runtime`). A change to the semantics of those operators changes both; `OperatorTests` (`WebLingo.VM.Tests`) runs every operator on pairs of edge values through the VM and checks that it gives what `WebLingoOperators` gives.

### A VM's Dispatch Method Is Sensitive to Its Locals

The VM's `Run` is one large method, which keeps the running frame's state in locals. Adding locals to it, even in a label that rarely runs, has twice slowed calls by 15 to 20 percent (disposal, M0.10.3; asynchrony, M0.11.1), probably because .NET's JIT then keeps fewer of them in registers. Keep a rare path in a helper method, passing what it needs through the execution's fields, and leave only the switch of frames inline; and before landing a change to `Run`, compare it with `main`'s on the benchmark, running the two alternately, since one run on this machine varies by as much. Even a rarely run line can do it: for native classes, the failure path's return of an error that cannot be caught, `return Failure(error.Code, error.Message, frame.Function, pc) with { … };`, given a helper that took `frames` and `depth` instead, made the stack VM's `objects` and `closures` workloads 5 to 15 percent slower, though no error was raised, and so did computing the origin before it; changing only the next line, the caught error's origin (`_origin = RaisedAt(frames, depth, pc);`), did not. So measure each change to `Run`, and narrow a slowdown down by restoring its lines one at a time. A test on every call costs too: looking for a rest parameter in the call's arity test (`|| function.HasRest`) made the stack VM's `objects` 2.5 percent slower, where an instruction at the start of a function with one, `TakeRest`, cost nothing measurable (rest parameters, 16 November 2026); and an instruction that ends as another's case, as a spread call does as its call (`CallSpread`), rewrites the instruction into a field and runs that case by `goto case`, rather than copying the case's code or adding locals. What `Run` calls counts too: a runtime method small enough for .NET to inline into it, such as an index's wrapper that looks for a class's indexer before the runtime's own indexing, made the stack VM's `loops` 7 percent slower, though it indexes nothing, until it was marked `[MethodImpl(MethodImplOptions.NoInlining)]`; and a check in the call path costs less reached by a jump to a label whose helper does the work (the built-in classes as native classes, 15 November 2026). But a helper costs a call: the stack VM's indexing moved whole into helpers made `collections` 8 percent slower, so an operation keeps its common path in its case and calls a helper only where it fails, an indexer's pending call among its failures; and the runtime's indexing looked for a class's indexer on every array and map, 8 to 11 percent of `collections` on both VMs, until it looked only on an instance, the one kind of value an indexer can have. And a helper .NET inlines is copied into every case that calls it: `Arithmetic` and `Compare`, inlined whole into 21 cases once each operation had a constant form, made `calls` 12 percent slower though it ran fewer instructions, until each kept only its fast paths inline and gave the rest to a helper .NET does not inline (`ArithmeticOtherwise`, `CompareOtherwise`; 23 November 2026), so that an inlined helper keeps to its fast path. A path taken once per run belongs before the loop: a debugger's
stop resumed in the loop's resuming branch, six lines assigning the running frame's locals, made `closures` 9 percent
slower, and nothing measurable once it moved to `Run`'s prologue (24 November 2026).

What .NET made of `Run` says where its time goes: the JIT prints a method's code with `DOTNET_JitDisasm=Run`, its
shipping build too, `WebLingo.Benchmarks --workload calls --runs 1 --warm-ups 0` running it once (25 November 2026,
M0.21's part 1, the specification's section 9, "M0.21 parts"). .NET inlines into a method until a budget of its own is
spent, then inlines nothing more, a property's getter included: `Run` spends it within its switch, so that past it, at
`call:` and the labels after it, every getter is a call, `function.ParameterCount` five times on a call's way, until the
call read what it checks from fields, the VM's own `Callable`, made for each function when its module is loaded or
joined, in place of `WebLingoFunction`'s properties; so code there reads a field where the listing shows a getter
called. A library call on every return, `Array.Clear` of the frame's registers, cost more than a loop, which the JIT
checks once. And a local that `Run`'s `catch` reads, its frame, its pc and its count of instructions, which its one
handler, for bytecode the verifier cannot judge, reads for its message, is kept in memory and read from there on every
instruction: the handler reading the execution's fields instead (`_frames[_depth]`, `_executed`) put them in registers,
which made `calls` and `closures` 3 percent faster still, and `imports` 8 percent slower, since every case that calls a
helper then reloads them after it, as `imports`' calls of built-ins do, so that the handler reads them as before.

Since the budget is spent in the order of the method's code, a new case spends what the code after it needed:
`GetField` and `SetField` (M0.21's part 2), placed after `SetMember` with their fast paths inline, the heap's
`TryGetPlace` inlined into them and an instruction copied by `with` on their way to `GetMember`, made the return's and
`compared:`'s reads of the instruction calls again, and `calls` 14 percent slower; placed last, their own reads were
calls and their fast path gained nothing. So each calls helpers .NET does not inline (`TryGetField`, `TrySetField`,
`ByName`), and reads no property itself, which spends none of the budget; and gives them the code and the pc, from
which they read the instruction, rather than `ins` by reference: passed so, and used again after the call, `ins` was
written to memory on every instruction, at the loop's head, which made `loops`, `calls`, `imports` and `collections`
1.4 to 2.6 percent slower. `Run` is then compiled as before, its loop's head, its getters' calls and its frame the
same, and a field read through its place costs the one call, about 3.5 ns against 11 by its name. A new case is written
so: what it does in a helper not inlined, given what it reads, its case only the call and the jump; and the listing
compared with `main`'s, for getters called where `main`'s inlined them and for the loop's head. And what the loop reads
once may still keep a register for the whole loop: `Run`'s parameter `resuming`, read at the first look at the budget,
did, which made `calls` 4.5 percent slower once the member's cache's cases (M0.21's part 3) were in, until it was a
field of the execution's (`_resuming`).

Reading a property in `Run`'s prologue spends that budget too, though it runs once: the quantum (M0.24's part 2, the
specification's section 9, "M0.24 parts"), its `context.Suspends` and `context.Quantum` read before the loop, made
`calls` 7.8 percent slower, `imports` 6.1, `closures` 6.2 and `objects` 5.0, though no benchmark yields, and its check
in the loop's look at the budget, a field and a call, cost as much; read instead by a helper not inlined
(`WithQuantum`), which gives `Run` its budget, it cost nothing. And code `Run` holds for a path it rarely takes costs
the paths it always takes: the budget's failure, its interpolated message built in `Run`, moved into a helper not
inlined (`BudgetPassed`, `Run` keeping only its call, given the pc and the count), made `loops` 21 percent faster,
`calls` 9, `strings` 8, `async` 5 and `closures` 4, nothing slower (26 November 2026, 12 rounds alternating ABBA against
`main`). So a rare path's message is built in its helper, never in `Run`, and other such paths may give as much.

### .NET Loads an Assembly When It Compiles a Method Naming One of Its Types

Referencing a project does not load its assembly: .NET loads it when it first compiles a method that names one of its types, whether or not that line runs. So a method naming the VM loads it, even where that line does not run: a host that should load it only to run names it in a method of its own, marked `[MethodImpl(MethodImplOptions.NoInlining)]`, so that inlining does not bring the name back into the caller (`WebLingoCommandLine.OnVm`). A type a command uses without running anything belongs to an assembly the VM references, the runtime's (`WebLingoExecutionResult`).

### The Portable Core Uses Nothing the Inventory Keeps Out

`WebLingo.Hosting` is part of the portable core, as the compiler and the runtime are, and `Documents/native-compatibility.md` keeps .NET's encodings, timers, locks and atomics out of all of it, though .NET offers them everywhere and the build takes them without a word. Decode and encode text with the runtime's own codec, `WebLingoTextCodec`; leave time to the host (a WLHI response's `WhenReady(timeout, ready)` takes its timeout, which the adapter keeps), and read the date, and the server's time zone, through the platform's wall clock and `IWebLingoTimeZone` (`WebLingoExecutionContext.WallClock` and `TimeZone`), never `DateTime.Now` or `TimeZoneInfo`; and hand work done off the worker back to it through the scheduler host's `Post`, never by a lock, so that an execution's state is its worker's alone. `PortabilityTests` checks the inventory's rules on the core's built assemblies; a rule added to the inventory gets its entry there in the same change, or nothing enforces it (2026-11-16: `System.Text.Encoding`, `Timer`, `lock`, `Interlocked` and `Uri` reached the hosting core unnoticed, since the test lacked their entries). What C# writes for the code counts too: an iterator, a method with `yield return`, gets a state machine that reads `Environment.CurrentManagedThreadId`, which the test refuses, so the core builds a list instead (2026-11-18, `WebLingoBinder.EveryProgramsNames`).

### A Value Just Made Is No Root

A value the runtime, the VM or a native module makes is a root only once something rooted holds it: until then the next allocation, which may collect, frees it, and gives its handle to the object made next, so that a value silently becomes another, never an error where it happens. Until 23 November 2026, a runtime error a program caught had its code as its `message`, a script's parameter was `null`, `std:tasks`' `all` and a response of `std:http` used a freed object, and an instance `new` made was freed before its constructor ran, each only where a collection fell just there. So code that makes two values before storing them keeps the first where the collector sees it, as `TryStrings` does, a list of what it made added as roots and removed in a `finally`; the heap's methods that add a value to an object keep it, and a map's key, while they reserve its unit (`WebLingoHeap.TryReserve(units, kept, alsoKept)`), and keep what an object being made holds while its allocation collects (`Collect(making, …)`); and the VM keeps what it makes before a frame holds it, the instance `new` made (`_made`) and a pending call's arguments (`_operands`), roots of the execution's. A heap made to collect every 16 units (`_nextCollectionAt`, changed for a trial only, never committed) finds such places: with it, every conformance case passes but one that counts collections, and the runtime tests fail only where a test keeps its own values unrooted.

### A Program's Imports Run Before Its Top Level

A program's static imports run, each awaited, before its top level's statements (specification, section 3.9), and a page's layout is one of them, which runs the page's body (`renderBody()`) while it is imported: so whatever the compiler makes for a program must be made before its imports, or an imported file's top level and a page's body under a layout run without it. The built-in classes are made first, and so are the built-ins the compiler writes in WebLingo for a program, a native function's optional parameters and the methods of arrays that take a function (`WebLingoBoundProgram.MadeFirst`, which `WebLingoLowerer.LowerBlock` makes after the built-in classes and before the imports); until 17 November 2026 they were made after them, so that `find` in a page's body under a layout was WL3006, and `fs.readText(path)` WL2004.

### A Module Joined While the Program Runs Moves Every Index It Holds

A module a program imports while it runs (`Module.import`) is compiled on its own, its indices into its tables its own, and joined to the program's after theirs (`WebLingoVirtualMachine`'s `TryLink`): its instructions' indices are moved to match, and so is whatever else of it names a place in those tables, a class's functions and a unit's. A native member's built-in, which the VM calls in the member's place (`WebLingoFunction.NativeBuiltin`), was not moved until 29 November 2026: a method of a native class the joined module declared, on an instance the module made, or its native module made after the join, called by the module's own count whichever of the program's built-ins was there, `writeLn` writing the instance, where WASP's `iis-install.wlg`, which imports `iis.wlg` so, began a `foreach` over a COM collection, `ComObject {}` written and `null` given `hasNext`. A field of a function, a class or a unit that indexes the program's tables is moved with its instructions'; `NativeModuleTests.ANativeMemberOfAModuleImportedWhileTheProgramRunsCallsItsOwnBuiltIn` makes the two counts differ, as a program importing a whole native module does, which one importing a class by name may not. And what such a module gives the runtime outlives its top level: the class it tells a native class whose module makes its instances (`WebLingoHeap.RememberNativeClass`), `windows:com`'s `ComObject` and `ComEnumerator`, `std:db`'s `DatabaseCursor`, was held by nothing the collector saw once that top level had ended, and was freed, the module's next instance failing, "The object was collected while in use", until the heap marked them as roots (29 November 2026, `NativeModuleTests.AClassAModuleImportedWhileTheProgramRunsGaveItsNativeModuleIsKept`). A heap made to collect every 16 units ("A Value Just Made Is No Root") found it at once, where a heap collecting as usual found it only after IIS's configuration had been read.

### Out of Process, IIS's Physical Path Is the Application's Id

IIS's ASP.NET Core Module gives the process it starts `ASPNETCORE_IIS_PHYSICAL_PATH`, which in process is the site's folder, but out of process, as a site's `web.config` runs `wasp`, the application's id in IIS's configuration, `/LM/W3SVC/2/ROOT`; it starts the process in the site's folder. So `wasp serve` takes the site's folder from the variable only where it names a folder, and from the folder it was started in otherwise (`WebLingoWaspServer.SiteFolder`); until 18 November 2026 it took the variable as it was, so that under IIS every request was a 502, the application's root `C:\LM\W3SVC\2\ROOT` not being a folder (IIS 10, .NET 10's Hosting Bundle). The module's error, 0x8027025b at its `PostStartCheck`, says only that the process stopped: `wasp`'s own output, with the site's `web.config`'s `stdoutLogEnabled` true, says why.

### A Server's TCP Connections Need `NoDelay`, for Linux

A server that writes a response in pieces over TCP, with Nagle's algorithm left on, sends its last small piece only once the peer has acknowledged the one before, and Linux delays that acknowledgement about 40 ms: `wasp fastcgi` behind nginx on Linux took 44 ms a request, about 90 a second, where Windows answered in 0.7 ms (27 November 2026, the task "FastCGI Behind nginx on Linux: 40 ms a Request"). Each TCP connection a server of WebLingo's accepts is given `NoDelay`, the standalone HTTP server's (`WebLingoHttpServer`) and FastCGI's (`WebLingoFastCgiServer.Accepted`), a Unix socket, which has no such option, left as it is. Only Linux shows it: measure a server's change there too, in WSL (section 8).

### SQLite Keeps a Database's File Open

Microsoft.Data.Sqlite pools connections, so that a database's file stays open after its connection is closed, and Windows will not delete it: a test that removes a database's folder calls `SqliteConnection.ClearAllPools()` first (`DatabaseTests`, `WaspServeTests`).

### The Uninstaller's Tests and This Account's VS Code

`Installers/Windows/uninstall.ps1`, removing an installation an earlier version made (`$legacy`), or one whose
debugger record says setup added WebLingo's extension, finds this account's VS Code (`Find-Code`) and uninstalls
`weblingo.weblingo` from it. Its tests, `Installers/Windows/tests/uninstall.ps1`, dot-source it, so a case that reached
that path uninstalled the extension from the developer's own VS Code (20 November 2026, restored by rebuilding the VSIX
as `package.ps1` does and `code --install-extension`): the tests define their own `Find-Code`, which finds none. A test
that reaches a program of this account's, VS Code's CLI among them, stubs it so.

### `IsInRole` Given a String Looks for an Account

.NET's `WindowsPrincipal.IsInRole` takes a role's name or a built-in role, and PowerShell, given a string, calls the
first: `IsInRole('Administrator')` looks for an account named Administrator, which no token's groups hold, so that it
is false in an elevated process too. Until 28 November 2026, `Installers/Windows/uninstall.ps1` checked its machine part
so, and every uninstall stopped before removing anything, its tests never running that part. It asks by the built-in
role, `IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)` (`Test-Administrator`), which its tests check
with a principal that answers only that; a PowerShell script that checks for an administrator asks so too.

### A Console Program Started Without a Console Gets One of Its Own

A process without a console, `weblingow`, or `weblingo` started so, its manifest saying `detached`, that starts a console
program through `WScript.Shell`'s `Exec`, `cmd.exe` among them, has Windows make a console of its own for each, a
window that flashes; and about one in five ended with 0xC000013A, `STATUS_CONTROL_C_EXIT`, before writing anything: of
60 `cmd.exe /c echo`s, 14 under `weblingow` and 8 under Windows's own `wscript.exe`, none under `weblingo` in a console,
which the program shares (30 November 2026, Windows 11). It is Windows's doing, not WebLingo's. So `Scripts/windows.wlg`'s
`run` starts `cmd.exe` through `std:process`, which makes it with no window (`CREATE_NO_WINDOW`): 60 of 60 under
`weblingow`, in a quarter of the time. The command reaches `cmd.exe` in a variable of the process's environment,
`%WebLingoRun1%` and so on, which `cmd.exe` expands in its command line, then reads as written, its quotes,
redirections and `&` included, since `std:process` quotes each argument as a program reads it, a backslash before each
quote, which `cmd.exe` does not; the command's own `%names%` are expanded first, by `ExpandEnvironmentStrings`, as
`cmd.exe` expands its line once. `runningFrom` finds the script's own process as the parent of a PowerShell that
`std:process` starts. A script starts a console program through `std:process`, not `Exec`.

### SqlClient's Native Network Layer Is Left Out

Microsoft.Data.SqlClient brings, on Windows, a native network layer, Microsoft.Data.SqlClient.SNI.runtime, under Microsoft's own terms, which WebLingo does not ship (the owner's decision, 17 November 2026; specification, section 7.11). `WebLingo.Data.DotNet` references that package only to exclude it (`ExcludeAssets="all"`, `PrivateAssets="all"`), which takes it out of every project's graph, the command lines' and the tests' included, and `DotNetDatabases` sets SqlClient's switch for its managed network layer (`Switch.Microsoft.Data.SqlClient.UseManagedNetworkingOnWindows`) in its static constructor, before SqlClient first connects: code that makes a `SqlConnection` before `DotNetDatabases` is used, a test's own among it, would ask for the missing library. `DatabaseTests.SqlClientsNativeNetworkLayerIsNotShipped` checks that no such file is beside the tests; an upgrade of SqlClient that renames the package or the switch breaks that test, or SQL Server, rather than the licence. The managed network layer reaches a server by TCP/IP, never by its shared memory, the one protocol SQL Server's Developer and Express editions enable when installed: a server whose TCP/IP is off cannot be reached (error 35). The tests that need a SQL Server (`SqlServerTests`, `WaspServeTests.TheToDoListServesItsSqlServerDatabase`) run on the machine's default instance, `localhost`, by Windows authentication, and are skipped where nothing answers on its port, 1433 (`SqlServerFactAttribute`), on Linux among them.

### An Aborted Test Run Still Says "Passed!"

When a test host crashes, by a stack overflow among others, `dotnet test` still prints `Passed!` for that project, with the count of the tests that finished before the crash, then `Test Run Aborted.`, and exits with a failure: a check that reads only the summary lines misses it. Look for `Test Run Aborted` too, and compare each project's total with the last run's (17 November 2026: the language tests' host had been crashing unnoticed, their count varying from run to run).

### The Compiler Needs a Stack of Its Own

The parser recurses up to 256 levels, and every later stage as deep, and before .NET has optimized those methods their frames are large: a thread's 1 MB, Windows's default, held about 200 levels, and a deeper program crashed the process with a stack overflow, which nothing can catch. So whatever compiles runs on a thread whose stack is `WebLingoParser.CompilerStackSize`, 16 MB (the owner's answer, 17 November 2026): `weblingo`'s and `wasp`'s commands (`WebLingoCommandThread`, which their `Main`s call), and the web hosts' workers (`WebLingoWorkerPool`). A new host, or a new place that compiles, does the same; and a test that compiles source near the limits does it on such a thread (`ParserTests.ParseOnCompilerStack`, `CompilerStackTests`), xUnit's own threads having the platform's default.

### An Include's Tokens Hold Positions Inside Them

A page's includes are read by the lexer from their own text, then moved to their positions in the program
(`WebLingoTemplateParser.Shift`), and a token is more than its span: an interpolated string's parts have spans of their
own, a format's among them, and tokens of their own, all moved with it. And nothing after the lexer reads text by a
token's span: the parser is given one source, the page's, where an include's span points into another file, so that what
it needs of the text the lexer puts in the token (`WebLingoInterpolationPart.FormatText`). Until 17 November 2026 the
parser read a format from the page's text by the include's span, so that `$"{d:yyyy-MM-dd}"` in an include was formatted
by whatever the page held there, or, past the page's end, crashed the compiler, and an error in an include's
interpolation was reported in the page (`PageTests`). `PageFuzzTests` makes positions cross files, as a fuzz test of one file cannot, and found it within seconds.

### A Built-in Written in WebLingo Has No File

The built-in classes written in WebLingo (`WebLingoPrelude`'s, `Object`, `Error`, `Iterator`, `Json`, `Html` and the rest), the array methods, the spread and a native module's methods are compiled from sources of their own, which are no file of the program's, `.wlg` files of the repository's that the build makes constants (`Directory.Build.targets`), none installed: a position in one, located in the caller's file, names some other line there, or its end. So each is bound native (`WebLingoBinder.BindBuiltinClass`, `BindNativeClass`), and the VMs report an error raised in one where the program called it (`RaisedAt`); one that has awaited, which the scheduler resumes with no caller below it, is reported where its frame says it was called (`Frame.CalledFrom`, set by `Gave` when its first run ends). A new built-in written in WebLingo is bound through `BindBuiltinClass`, and so native. Until 17 November 2026, `Iterator`'s `next()`, `BytesBuilder`'s `add`, the constructors a class extending a value's class reaches, and an error after an await in `std:db`'s `transaction` or an array method, were not: a test in a short file often had its error on the right line by chance, so a test of one names a line its source's positions would not (`ConformanceTests.AnErrorInABuiltinWrittenInWebLingoIsReportedWhereItWasCalled`).

### What a `toString()` Gives Is the Program's

A class's `toString()` is the program's own method, and may give anything. Whatever writes a value's text by calling one checks what it gave, a string or WL3001, with one message, as the text builder does (`WebLingoTextBuilder.Supply`), for `write`, `writeLn`, a page's `<%= %>`, a collection's `toString()` and an interpolation, whose class builds its text as `write` does (`writtenText`, `ToText` as written). Until 17 November 2026 the interpolation's gave what `value.toString()` gave, unchecked, so that `$"{x}"` gave the value itself, an integer where `toString()` gave one (`ConformanceTests.AToStringThatGivesNoStringIsAnErrorWhereItIsWritten`), and it called a `toString()` an `extend` block gives a kind of value, which `write` does not (`AnInterpolationWritesAValueAsWriteDoes`).

A program may give a class its `toString()` at any time, by `setMethod` as by a declaration or an `extend`, so nothing that writes may decide from the source alone that no `toString()` will run. The VMs build a value's text with the text builder once the heap says a class has been given one (`WebLingoHeap.ToStringGiven`, set by `TrySetMethod`, never unset, `Object`'s own aside), and leave it to the formatter until then. Until 18 November 2026 each VM decided it when it began, from the classes declared in the source, so that `write`, `writeLn` and `<%= %>` ignored a `toString()` given by `setMethod`, or to a class `new Class` made, unless a class declared in the source had one, while an interpolation, which always builds its text, called it (`ConformanceTests.AToStringGivenWhileTheProgramRunsIsCalledByWrite`).

### Inspecting named imports in the debugger

A named import reads the export from its module each time the script uses the name (specification, section 3.9),
but a native module's, which is its export itself, the built-in or the local the program makes it in, and whose module
is made only for an importer that uses it as a value; compiled for a debugger, a program still imports and makes it, so
that the view below has a module to read (specification, section 15.2, "Native modules"). Its own local slot is unused. Debug metadata records the module's register and the export name so the VM can inspect
the current binding, including when a closure captures the module register in a cell.

### Warnings Are Errors

`TreatWarningsAsErrors` is on for every project, so a nullable or analyzer warning fails the build, locally and in CI.

### Spans Are UTF-16 Indices

The scaffold's `WebLingoSourceSpan` and lexer positions are .NET string indices, not the UTF-8 byte offsets serialized forms need (specification, section 14). Convert explicitly; do not assume they are the same.

------

# 12. Choices Not to Change Without Asking

In addition to the list in `AGENTS.md`, section 13, do not change these without explicit approval:

- any Approved decision in the specification's decision register, or the status of a Proposed or Provisional one
- the names: WebLingo, `weblingo`, WASP, `wasp`, the `.wlg`, `.wasp` and `.wlb` extensions, the configurations' names, `weblingo.config` for a script's folder and `wasp.config` for a site's root, the `WebLingo` namespace roots, the `WL` prefixes of specification IDs and diagnostic codes, and the `WebLingo` prefix of type names
- the implementation strategy: C# on .NET 10 first, Native C# later, no rewrite in another language
- the target framework, `net10.0`, and `global.json`
- the WLBC binary format: do not freeze it
- the project structure and dependency direction, beyond adding the projects a milestone calls for
- central package management, and the shared settings in `Directory.Build.props`
- the test framework, xUnit v2
- the CI's platforms, Windows, Linux and macOS
- any dependency in the portable core, an existing JavaScript engine, or generation of CLR code at run time
- diagnostic codes already assigned
- licensing, the repository's visibility, and public releases

------

# 13. Where the Next Tasks Come From

When `AGENTS.md`, section 19, has the agent generate tasks of its own ("Proceed Autonomously"), it takes them from the specification, in this order:

1. the remaining increments of M0.6 (section 8.7), each with its contracts in section 8.4;
2. M0.6's acceptance criteria (section 8.8);
3. the later milestones of the roadmap (section 9).

The open questions (section 10), and anything the specification marks Proposed or Provisional that a task depends on, become questions for the user when the work reaches them (section 5).

------

# 14. After Each Task

`AGENTS.md`, section 19, sends the agent here after each task ("After Each Task"), and counts a task as done once its work has landed in `main` and passed what this section asks.

- Run the checks of section 8, "A Finished Task's Checks", those that apply to the task. Publishing final packages to `%OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo` (`Installers/publish.bat`, section 10) is run on demand when installers are built, not automatically after every task.
- Only Windows is tried locally, so the task's notes say which platforms the work was not tried on (section 8, the same place, and section 11, "CI Runs Only on a Push").

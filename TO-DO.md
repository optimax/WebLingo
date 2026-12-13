# TO-DO WebLingo

> **IMPORTANT**: Follow the instructions found in [`TO-DO-INSTRUCTIONS.md`](TO-DO-INSTRUCTIONS.md).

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

## [WORKING] Port MaxLingo/WebLingo to Native Pascal

MarkPad (a markdown editor written in Delphi Pascal) will need to incorporate MaxLingo as its scripting language. 

Port {Web,Max}Lingo to native Pascal as another reference implementation, in addition to the existing CLR and native C#, to facilitate the adoption of the language as the script.

2026-12-13 (Gemini 4 Neon High): before writing the design document and splitting this into phased tasks, five decisions need your confirmation — including whether a full Pascal rewrite makes sense given the current core size (~32,800 lines of C# plus ~4,600 lines for the 20 `std:*` modules) while the `0.26` language is still evolving, and the Win32/Win64 platform constraints of MarkPad (`Delphi 13` `dcc32` + `dcc64`), `npas`, and `ncs`.

Q1: Full Pascal port vs. calling the existing C# engine from Delphi through a C-ABI DLL — which approach should we take? WebLingo's core (`Core`, `Language`, `Bytecode`, `Compiler`, `Runtime`, `VM`, `Platform.Abstractions`, `StdLib`) is ~32,800 lines of C# (+ ~4,600 lines for the 20 `std:*` modules), and the language is still in beta (`0.26`, nothing frozen), so a hand-ported Pascal implementation carries ongoing dual-maintenance cost. At the same time, MarkPad ships both 32-bit (`dcc32`) and 64-bit (`dcc64`) Delphi 13 binaries, whereas `ncs --target dll` only targets Win64 and macOS (not Win32), so a `ncs`-built DLL could not run in 32-bit MarkPad. What is being decided: whether to port the engine to Pascal or expose the single C# engine via a C-ABI DLL.

- (a) Full Pascal port of the embeddable MaxLingo core (designed first in a permanent document and split into phased parts, cross-checked against the C# reference via an oracle just like `MarkdownParser` in `Delphi.Markdown`): compiles straight into both 32-bit and 64-bit MarkPad with zero external DLLs and acts as a true second reference implementation.
- (b) Thin Delphi wrapper unit over a C-ABI `maxlingo.dll` built from the single C# source (using .NET NativeAOT so both Win32 and Win64 work, shipping a ~5 MB DLL per architecture; or `ncs --target dll` only if MarkPad drops Win32 or enables scripting on Win64 only): one language implementation to maintain, no Pascal reference implementation.
- (c) Full Pascal port of the entire WebLingo + WASP stack (including web templates, HTTP/FastCGI hosting, and all `std:*` modules).

I recommend (a) if you want both zero-DLL Win32/Win64 MarkPad embedding and a standalone Pascal reference implementation (or (b) with .NET NativeAOT if avoiding a second 33K-line codebase while `0.26` is still evolving matters more). Assumed until answered: waiting before starting code.

A1: (b) for now

Q2: (If Q1 is (a) or (c)) Which Pascal compiler(s) should the port target? MarkPad builds with Delphi 13 (`dcc32` for Win32 and `dcc64` for Win64), whereas `DevTools`'s `npas` targets Win64 and macOS only (no Win32). What is being decided: whether the Pascal source must compile under both Delphi 13 and `npas` from day one.

- (a) Both Delphi 13 (`dcc32` Win32 + `dcc64` Win64) and `npas` (Win64/macOS) from the same `.pas` source, using the common Delphi 13 RTL subset both support.
- (b) Delphi 13 (`dcc32` + `dcc64`) first so MarkPad is never blocked by an `npas` RTL gap, adding `npas` compatibility right after the core passes its oracle checks.
- (c) `npas` only (cannot be compiled into MarkPad today since MarkPad compiles with Delphi 13 `dcc32`/`dcc64`).

I recommend (a) (falling back to small `#ifdef`/RTL helpers if an `npas` gap appears), because it serves both MarkPad and the Native Pascal reference-implementation goal from the start. Assumed until answered: (a).

A2: N/A

Q3: (If Q1 is (a)) Which standard library modules should the Pascal port include? MarkPad embeds MaxLingo as an application scripting language rather than a web server. What is being decided: how much of `std:*` belongs in the Pascal port.

- (a) Minimal embeddable core first (lexer, parser, compiler, bytecode, runtime, register VM, built-in classes, host-embedding API, and CLI — no `std:*` modules yet, host provides its own APIs), followed by non-web `std:*` modules (`console`, `math`, `path`, `csv`, `random`, `env`, `fs`, `crypto`, `compression`, `url`, `log`, `tasks`, `test`) as a second phase.
- (b) Embeddable core + non-web `std:*` modules in one roadmap, leaving out web/server modules (`http`, `net`, `mail`, `db`, `shared`, `workers`, `windows:com`) and WASP.
- (c) All 21 `std:*` modules (still without WASP web hosting).

I recommend (a): MarkPad gets a working, oracle-verified scripting engine much sooner, and non-web `std:*` modules follow cleanly on top of the verified core. Assumed until answered: (a).

A3: N/A

Q4: (If Q1 is (a) or (c)) Where should the Pascal source live, and how should its units be named? `Documents/maxlingo.md` leaves the repository and namespace layout open (section 4, question 3). What is being decided: the folder and unit prefix for the Pascal implementation.

- (a) Inside this `WebLingo` repository under a top-level `Pascal/` folder (MIT-licensed, sharing `Examples.wlg/` and the C# conformance oracle directly), with `MaxLingo.*` unit names (`MaxLingo.Lexer`, `MaxLingo.Parser`, `MaxLingo.VM`, `MaxLingo.Embed`, etc.).
- (b) Inside this `WebLingo` repository under `Pascal/`, with `WebLingo.*` unit names matching the C# namespaces.
- (c) In a separate repository beside `WebLingo` (for example `Delphi\MaxLingo`).

I recommend (a): living alongside the C# reference in `WebLingo` keeps one shared conformance/oracle harness and prevents drift, while `MaxLingo.*` matches the approved embeddable-scripting name in `Documents/maxlingo.md`. Assumed until answered: (a).

A4: N/A

Q5: (If Q1 is (a) or (c)) Should the Pascal implementation keep binary WLBC (`.wlb`/`.maxb`) interoperability and full `0.26` language semantics (including `async`/`await` and modules) from the start? What is being decided: whether the Pascal compiler and VM must read/write the exact same WLBC bytecode as C# and cover the whole `0.26` language.

- (a) Yes: implement the full `0.26` language (in ordered phases: lexer/parser, compiler/WLBC, VM/runtime, classes/closures/exceptions, async/modules, embedding API) with exact WLBC binary read/write interoperability so C#-compiled bytecode runs in Pascal and vice versa.
- (b) Source-only in-memory bytecode first (same `0.26` language), adding WLBC binary `.wlb`/`.maxb` read/write in a later phase.

I recommend (a): matching WLBC from the start makes stage-by-stage oracle testing against the C# compiler and VM exact (bytecode produced by C# can test the Pascal VM immediately, and bytecode produced by Pascal can be verified and run by the C# VM). Assumed until answered: (a).

A5: N/A

2026-12-13 (Gemini 4 Neon High): A1 (b) taken — implementing the C-ABI shared library (`WebLingo.Embed` -> NativeAOT `maxlingo.dll` for Win32 and Win64, zero external `.NET` runtime dependency), C header (`Bindings/C/maxlingo.h`), thin Delphi 13 wrapper (`Bindings/Delphi/MaxLingo.pas`), build script (`WebLingo/build-embed.ps1`), xUnit test suite (`WebLingo.Embed.Tests`), and real Delphi 13 Win32 + Win64 end-to-end test harness (`Bindings/Delphi/Tests/MaxLingoTest.dpr`), with the ABI documented in `Documents/maxlingo-embedding-abi.md` and recorded in `Documents/maxlingo.md`.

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

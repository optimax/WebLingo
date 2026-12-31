# TO-DO WebLingo

## Publish to the Publishing Drive

The user, 2026-12-29, for every project: a project publishes its final artefacts (installers, executables, websites) to one place, its folder on the publishing drive (`AGENTS.md`, section 11, "Publishing"). The folder is `%OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo`, and a script takes the drive from that environment variable only and stops with a message where it is not set.

Here: the package scripts under `Installers\` write into the repository's own `Installers\` folder, or where `-Destination` says, and the installers are then copied by hand to a folder on a private drive, which `HANDOFF.md` and `DONE.md` name. A tag `v*` makes a draft GitHub pre-release. `build.bat` installs into `C:\Program Files\WebLingo` on the machine: that is the installation that the sites' `web.config` name (the user's decision of 2026-11-16), not a publish destination, and it stays.

To do: a script copies the packages to the folder on the publishing drive, in place of the copy by hand. Section 10 of `implementation.md` holds: no tracked file names the drive's letter, the server or another private path, so the script has only the variable, and `HANDOFF.md` loses the private path it names. Ask the user whether the GitHub release is then made from the published folder.

Record the folder and what goes into it in `implementation.md`. Leave what is in the old place as it is, and say in the task's notes that it is no longer refreshed. Where `OPTIMAX_PUBLISH_DRIVE` is not set on the machine, say so and publish nowhere else. Added by the session that coordinates the projects, from its survey of 2026-12-29: read the sources again before changing them.

## [DONE] Optional Native GUI Module (`ui:native`)

The owner's approved direction (28 December 2026): build an optional native-only (`ncs`) `ui:native` module (`ui/native.dll` / `.so` / `.dylib`) backed by sibling `Native.UI.Multiplatform` covering Full Tier 1–3 (common dialogs, `Form`, core controls, runtime `.nuiform` loading via `NuiformHydrator` + `PropertyInspection`, `DataGrid`, `CodeEditor`, menus, toolbars, `TrayIcon`, themes, and MVVM bindings), keeping `.wlg` only, keeping bare `weblingow.exe` silent, and sharing the module with MaxLingo. Specification and parts: `Documents/weblingo-gui-proposal.md`, sections 6–9. All six parts below are complete on `main`.

2026-12-28 (Gemini 4 Neon Medium): Parts 1–6 complete and verified on Windows x64 (`NativeUiTests` 10/10, `Architecture.Tests` 96/96, `Runtime.Tests` 97/97, `ExamplesTests` 40/40, and live `weblingow.exe` `OnDesk` verification).

## [DONE] Optional Native GUI Module (`ui:native`), Part 1: Scheme Wiring, Refusals, and Build Pipeline

`Documents/weblingo-gui-proposal.md`, section 8, Part 1: registered default `"ui"` scheme in `WebLingoSchemes`, refused `"ui:native"` under `wasp` (`WebLingoNativeModuleLoader.RefusedBySites`), added `WL2015` diagnostic on managed `.NET 10` builds, created `WebLingo/src/WebLingo.Ui.Native`, and wired `WebLingo/build-native.ps1` (with `-Incremental`) and `WebLingo/build-native.sh` to compile `ui/native.{dll,so,dylib}` against `--shared-core`, `WebLingo.Engine.nlib`, and read-only sibling `../Native.UI` sources (skipping cleanly when `../Native.UI` is absent).

## [DONE] Optional Native GUI Module (`ui:native`), Part 2: Core Event Loop, Tier 1 Essentials, and Tier 2 `.nuiform` Hydration

`Documents/weblingo-gui-proposal.md`, section 8, Part 2: implemented `UiRuntime` (`UiHostHandle` with attached-child ownership tracking, `UiSubscription` MPSC channel backed by `WebLingoScheduler.TryWaitForHost<T>`, `UiSession` dedicated UI thread + `NativeUiMarshal`), `Control.wlg` / `Timer.wlg` async event dispatchers via `DeclareWebLingoMethods`, optional constructor parameters on `WebLingoNativeClass`, `UiPropertyBridge` (typed Tier 1–2 properties + `ControlPropertyInspector` fallback), `WebLingoUiModule` (`Form`, `Control`, `Timer`, 20 Tier 1 convenience controls, `ui.create`, `ui.loadForm` / `ui.parseForm` via `NuiformHydrator`, `form.find`, `form.renderToBitmap`, common dialogs, `Clipboard`, `Screen`, `themeMode`/`platform`), and `NativeUiTests` (5/5 passing) plus live `weblingow.exe` `OnDesk` verification on Windows x64. Not yet exercised on Linux, macOS, or `win-x86`/`win-arm64`.

## [DONE] Optional Native GUI Module (`ui:native`), Part 3: Menus, Toolbars, StatusBar, and TrayIcon

`Documents/weblingo-gui-proposal.md`, section 8, Part 3: implemented `ClickItem.wlg` and `WebLingoUiModule.Menus.cs` exposing `MenuItem`, `MainMenu`, `ContextMenu`, `ToolButton`, `ToolBar`, `StatusBar`, `TrayIcon`, `Form.setMenu`/`clearMenu`, `Control.setContextMenu`, and `KeyGesture` shortcut parsing/formatting; verified headlessly in `NativeUiTests.NativeUiPart3MenusToolBarStatusBarAndTrayIcon` on Windows x64. Not yet exercised on Linux, macOS, or interactive system tray.

## [DONE] Optional Native GUI Module (`ui:native`), Part 4: Rich Data, Editing, and Graphics Controls

`Documents/weblingo-gui-proposal.md`, section 8, Part 4: implemented `WebLingoUiModule.RichControls.cs` exposing `DataGrid` (`DataTableSource`, sorting, cell get/set), `CodeEditor` (language highlighting, line numbers, folding, caret navigation), `TreeView`, `ListView`, `PaintBox` (retained Direct2D/Cairo/CoreGraphics command list), `SvgImage`, `NumericUpDown`, `TrackBar`, `DateTimePicker`, `RichTextBox`, plus first-class `TabControl`, `SplitContainer`, and `GridPanel` methods and rich-control events; verified headlessly in `NativeUiTests.NativeUiPart4RichControls` on Windows x64. Not yet exercised on Linux or macOS.

## [DONE] Optional Native GUI Module (`ui:native`), Part 5: Themes, MVVM Data Binding, and `NuiformGen --lang wlg`

`Documents/weblingo-gui-proposal.md`, section 8, Part 5: implemented `Observable.wlg`, `Form.wlg`, and `WebLingoUiModule.ThemesAndMvvm.cs` exposing built-in and custom `ThemePalette` overrides (`ui.themes`, `ui.setTheme`, `ui.resetTheme`, `form.setTheme`), `ui.Observable` (`ObservableString`/`Int`/`Bool`/`Float` with async `onChange`), `ui.bind` (OneWay/TwoWay/OneTime/OneWayToSource), `form.bindModel` for `.nuiform` `{Bind ...}` expressions, and `form.bindHandlers` for `.nuiform` `On*` attributes; verified headlessly in `NativeUiTests.NativeUiPart5ThemesMvvmAndNuiformBindings` on Windows x64. Optional `NuiformGen --lang wlg` code generation belongs to sibling repository `../Native.UI` (never modified from here per `AGENTS.md`, section 2.2) and can be added there if desired.

## [DONE] Optional Native GUI Module (`ui:native`), Part 6: Cross-Platform Polish, macOS Thread-0 Hook, Installers, and Documentation

`Documents/weblingo-gui-proposal.md`, section 8, Part 6: added lock-free `WebLingoMainThreadLoop` in `WebLingo.Runtime` paired with thread-0 pumping in `WebLingoCommandThread` (`WebLingo.Cli`) and macOS thread-0 dispatch in `UiRuntime.TryStartRun`; fixed post-`Application.Run` teardown order in `UiRuntime` and engine-rebuild invalidation in `build-native.ps1 -Incremental`; wired optional `ui/native.{dll,so,dylib}` bundling into `Installers/Windows/{package-native,package-msi}.ps1`, `Installers/Linux/package-native.ps1`, and `Installers/macOS/package-native.ps1`; added GUI samples under `Examples.wlg/gui/` (`hello-ui.wlg`, `settings.nuiform`, `settings-app.wlg`, `README.md`); and documented `ui:native` in section 35 of `Documents/weblingo-standard-library-reference.md`. Verified on Windows x64 (`NativeUiTests` 10/10, `WebLingo.Architecture.Tests` 96/96, `WebLingo.Runtime.Tests` 97/97, `ExamplesTests` 40/40, and live `weblingow.exe` `OnDesk` verification); not yet exercised on Linux, macOS, `win-x86`, or `win-arm64`.

# END-OF-TO-DO

## Rewrite the Links App

Rewrite the classic ASP application Links into WASP. Run locally, against the local SQL Server. Then run it locally, but try it against the production database.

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

## [IDLE] BETA Release for Testers

The owner's request, 28 November 2026: "I want you to help me finish up so that WebLingo and WASP could be released to beta testers." What a beta is, where it stands, its parts and what its testers are told: `Documents/beta-release.md`. Its parts are the tasks "Beta Release, Part 1" to "Part 5" below. Added by Claude, 2026-11-28.

2026-11-28 (Claude): waits for its parts.

2026-12-16 (Gemini 4 Neon High): Parts 1–4 and Part 5's name check and initial CI draft are done; waits on "Publish Beta Release" below.

## [QUESTION] Publish Beta Release

Replaces "Beta Release, Part 5: The Release" (closed 2026-12-16). As of 2026-12-16, no public GitHub release exists yet: the unpublished `v0.26` draft from 30 November 2026 (`a4fe7de`, 16 Windows+Linux managed packages) predates macOS managed support (now 18 packages in `.github/workflows/release.yml`), native `ncs` builds and packages (`win-x64`, `osx-arm64`, `osx-x64`), and MaxLingo embedding (`maxlingo.dll` + `WebLingo.Embed` NuGet).

What actually remains to get a beta release published:

1. Decide the release version/commit (Q1) and whether to attach the 3 locally built native `ncs` packages alongside the 18 CI-built managed packages (Q2).
2. Update `WebLingo/Directory.Build.props` (`<Version>`, if bumping to `0.27`), refresh `Installers/release-notes.md` (current speed/native status, platform table, and changes since `a4fe7de`), and update `Documents/beta-release.md`.
3. Push `main` and push the release tag so `.github/workflows/release.yml` builds and tests all 18 managed packages across GitHub's Windows, Linux, and macOS runners and creates the draft pre-release with `SHA256SUMS`.
4. If Q2 includes native packages: build them locally with `Installers\Windows\package-native.bat`, attach the 3 native archives to the GitHub draft release, and update `SHA256SUMS` to cover all 21 assets.
5. Owner reviews the draft on https://github.com/optimax/WebLingo/releases, clicks **Publish release** (keeping **Set as a pre-release** checked), and deletes the superseded unpublished `v0.26` draft if replaced by `v0.27`.
6. Agent verifies the published release is public, downloads every asset and checks it against `SHA256SUMS`, records the release in `HANDOFF.md`, and closes both this task and `BETA Release for Testers`.

**Q1: Which commit and version should be published as the beta release?** The unpublished `v0.26` draft from `a4fe7de` (30 November 2026) has 16 managed packages (Windows and Linux only) and lacks macOS support, December bug fixes, and native `ncs` / MaxLingo work. What is being decided: whether to publish that old draft as-is or cut a fresh release from current `main`.

- (a) Cut a fresh `0.27` beta (`v0.27`) from current `main`, leaving the historical `v0.26` tag untouched and deleting the unpublished `v0.26` draft on GitHub once `v0.27` is drafted.
- (b) Re-tag `v0.26` at current `main` (delete the old unpublished `v0.26` draft and move the `v0.26` tag to `main`) so the first public beta is `0.26` with all current fixes and macOS packages.
- (c) Publish the existing `a4fe7de` `v0.26` draft as-is on GitHub (16 Windows+Linux managed packages only, no macOS or December changes) and leave current `main` for a later `0.27`.

I recommend (a): it ships current `main` (including macOS packages and December fixes) without rewriting an already-pushed git tag. Assumed until answered: waiting before updating versions, notes, or tags.

A1:

**Q2: (If Q1 is (a) or (b)) Should this beta release include the 3 locally built native (`ncs`) packages alongside the 18 CI-built managed packages?** GitHub Actions runners do not have `ncs` (which lives in the private `DevTools` repository), so `.github/workflows/release.yml` automatically builds the 18 managed packages (Windows 12, Linux 4, macOS 2), whereas the 3 native packages (`WebLingo-<ver>-win-x64-native.zip`, `weblingo-<ver>-osx-arm64-native.tar.gz`, `weblingo-<ver>-osx-x64-native.tar.gz`) are built locally via `Installers\Windows\package-native.bat` (and the cross-built macOS native archives have not yet been smoke-tested on a Mac). What is being decided: whether to ship managed packages only or managed + native packages in this beta.

- (a) Managed packages only (the 18 CI-built Windows, Linux, and macOS packages): 100% reproducible by GitHub Actions, tested on all three platforms by CI.
- (b) Managed packages (18 from CI) plus the 3 locally built native `ncs` packages (`win-x64`, `osx-arm64`, `osx-x64`), uploaded to the draft release and added to `SHA256SUMS` and `Installers/release-notes.md` (noting that cross-built macOS native archives are experimental until run on macOS).
- (c) Managed packages (18 from CI) plus the Windows x64 native package only (`WebLingo-<ver>-win-x64-native.zip`, which is built and smoke-tested locally on Windows).

I recommend (c) if you want testers to try the fast native runtime on Windows right away without shipping untested cross-built macOS archives, or (a) if you prefer a purely CI-built beta first. Assumed until answered: waiting before building or uploading packages.

A2:

## [DEFER] Unify Managed and Native, Part 8: Native Linux and macOS Targets

`Documents/unifying-managed-and-native.md`, section 4, Part 8: once `ncs` supports Linux (`x64`/`arm64`) and macOS (`arm64`/`x64`), enable `UnixProcessCapture.cs` in native Unix builds and add native archive outputs to `Installers/Linux/package.sh` and `Installers/macOS/package.sh`. Deferred until `ncs` targets Linux and macOS.

## [DEFER] A 1.0 Scope and a Compatibility Policy

Production needs a WebLingo whose sites keep working from one version to the next (`Documents/production-readiness.md`, section 3.1). Write what a 1.0 freezes, the language, the standard modules, `wasp.config`, WLBC and the native modules' contract, and how later versions keep it: deprecations, versions, and what may break only at a 2.0. Added by Claude, 2026-11-24, at the owner's request ("Turn all of its recommendations into actionable TO-DO items"), `Documents/production-readiness.md`'s recommendation 12.

Deferred: nothing is frozen until the owner says the work is done (the owner's word, 16 November 2026). Taken up when they do.

## [DEFER] IIS Running WebLingo's Own Server

What "M0.23: A Standalone HTTP Host" left, A2's last words, "IIS's running the standalone server out of process a question for later": under IIS, `wasp serve` runs on ASP.NET Core's server, which IIS's ASP.NET Core Module talks to. Whether IIS should run WebLingo's own server instead, the module passing requests to it out of process as it passes them to Kestrel, is to be asked when the owner takes it up. Added by Claude, 2026-11-26.

## [DEFER] Serialization: Text That Rebuilds a Value

What `write` writes is for people to read, and does not reliably rebuild a value. Writing  a classed value as if it were a call (`Celsius(21.5)`, `Stack([1, 2])`, "Classes of Values, Extensions") reads back as the same value only when the class's constructor takes the held value as it is; a class with a constructor of its own (`constructor(fahrenheit) { super((fahrenheit - 32) * 5 / 9); }`) would make something else from it. Discussed with the owner, 2026-11-13; added by Claude the same day.

If text that rebuilds a value (round-trip text) is wanted, it is a serialization feature: a way to write a value, and to read it back into an equal one, that does not depend on its class's constructor (a rebuilt instance gets its fields set directly, as a runtime error's `Error` already does, specification, section 15.2, "Exceptions"). It deserves a design of its own, rather than borrowing call syntax for `write`'s text. Such a design would decide, among other things: its format (JSON, a WebLingo literal form, or both); how a class is named in it, and found again when it is read (a class in another module, or one renamed since); whether a class may shape its own serialized form, as `toString()` shapes its text; what cannot be serialized (functions, closures, tasks, native resources) and what reading one then does; cycles and shared references; and the security of reading text from outside (no code runs, and no class is made, that the reader did not allow).

It is deferred: nothing needs it yet, and it can be added later, if it proves necessary, without changing `write`'s text or any program.

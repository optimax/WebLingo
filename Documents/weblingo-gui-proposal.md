# WebLingo GUI Apps — Proposal for Optional `weblingow` UI Support

**Written:** 28 December 2026, at the owner's request.
**Status:** **Proposed** — architectural options, technical feasibility findings, and open questions for the owner. Nothing in this document is approved or scheduled for implementation until confirmed by the owner.

## 1. Overview and Motivation

`weblingow` (`WebLingo.Windowed.Cli`) is already a Windows GUI-subsystem entry point sharing the same runtime and command-line driver as `weblingo` (`WebLingoMain.Run`). Today it runs windowless automation scripts cleanly without flashing a console window, allocates a console on demand only if `std:console` is imported, and reports uncaught errors in a Win32 message box. However, WebLingo currently has no native UI module for building interactive desktop applications.

Because WebLingo's native build and the sibling `Native.UI` repository (`../Native.UI`) are both built on the same Native Compiler Platform (`ncs`, `npas`, `ncp`, `NativeCore`), `weblingow` can gain optional, zero-`.NET`, cross-platform desktop UI support without adding any GUI dependencies to WebLingo's portable core or imposing startup/memory overhead on scripts that do not use UI.

## 2. Existing Building Blocks in Both Repositories

Most of the runtime and GUI infrastructure required for desktop WebLingo apps already exists across the two repositories:

### 2.1 In `WebLingo`

- **Windowless GUI host (`weblingow`):** `WebLingo/src/WebLingo.Windowed.Cli/Program.cs` builds a Windows `WinExe` that invokes `WebLingoMain.Run` (`WebLingo.Cli/WebLingoMain.cs`) with `WebLingoConsoleSession`, opening no console unless `std:console` is loaded and reporting non-zero exits in a Win32 `MessageBoxW` when detached.
- **Dedicated compiler/VM thread (`WebLingoCommandThread`):** `WebLingo/src/WebLingo.Cli/WebLingoCommandThread.cs` already executes every command on a dedicated 16 MB worker thread (`STA` on Windows) while OS thread 0 waits in `thread.Join()`.
- **Lazy scheme-based native modules (`WebLingoNativeModuleLoader`):** Native modules are loaded dynamically from configured scheme folders (`std/`, `windows/`, or `weblingo.config` / `--scheme`) via reflection on `.NET 10` and via `LoadLibrary`/`dlopen` (`weblingo_native_module`) on native `ncs` builds. Unused modules incur zero load cost.
- **Host-driven async events (`WebLingoScheduler.TryWaitForHost<T>`):** `WebLingo/src/WebLingo.Runtime/WebLingoTasks.cs` already lets a native module create a WebLingo `Task` that resolves from any thread via `IWebLingoSchedulerHost.Post`.
- **WebLingo-authored helper methods on native classes (`DeclareWebLingoMethods`):** `WebLingo/src/WebLingo.Runtime/WebLingoNativeClass.cs` lets a native class declare methods written in WebLingo so the module can invoke and `await` user script callbacks cleanly without re-entering the VM from raw native functions.
- **Dynamic property/method fallback (`DeclareFallback`):** `WebLingoNativeClass.DeclareFallback` lets a native wrapper class expose dynamic member reads, writes, and calls (used today by `windows:com`) without hand-declaring every property of every control class.

### 2.2 In `Native.UI` (`../Native.UI`)

- **Cross-platform native GUI framework (`Native.UI.Multiplatform`):** Compiles with `ncs` into `Native.UI.Multiplatform.nlib` with zero `.NET` runtime, zero GC, zero Skia, zero `gdiplus.dll`, and zero VC++ redistributable. Provides 60-control parity across Windows (Win32 + Direct2D/DirectWrite/WIC), Linux (GTK 4 + Cairo/Pango via `dlopen`), and macOS (AppKit + CoreGraphics/CoreText), plus OS-adaptive light/dark themes.
- **Windows-specific alternative (`Native.UI.Windows`):** Provides Win32 + Direct2D controls, VCL-style deterministic ownership (`owner` parameter and `Link<T>`), WPF-inspired layout/MVVM/animations, and `CodeEditor`.
- **Zero-reflection runtime `.nuiform` v2.1 loader (`NuiformHydrator`):** `libraries/Native.UI.Multiplatform/src/Design/NuiformHydrator.cs` parses `.nuiform` v2.1 XML at runtime and instantiates all 60 controls and non-visual components (`MainMenu`, `ContextMenu`, `OpenFileDialog`, `SaveFileDialog`, `FolderDialog`, `ColorDialog`, `FontDialog`, `Timer`, `ActionList`, `Observable*`, `Storyboard`, `DataGrid`, `CodeEditor`, etc.) without reflection.
- **Reflection-free property inspection (`PropertyInspection`):** `libraries/Native.UI.Multiplatform/src/Design/PropertyInspection.cs` reads and writes control properties by name without reflection.
- **Cross-thread UI marshaling (`NativeUiMarshal`):** `libraries/Native.UI.Multiplatform/src/Core/UiThreading.cs` provides a coalesced MPSC queue (`Application.Invoke` and `Application.BeginInvoke` backed by `IPlatformApp.PostWakeup()`) so background threads can safely update UI controls without overflowing OS message queues.
- **Visual design and codegen tools:** `FormDesigner.exe` (self-hosted 60-control visual form IDE authoring `.nuiform` v2.1 files) and `NuiformGen.exe` (CLI code generator for C# and Native Pascal).
- **Headless offscreen rendering:** `form.RenderToBitmap()` renders any control tree into a BGRA bitmap without opening a visible desktop window.

## 3. Proposed Approaches

The four approaches below are not mutually exclusive. Options 1, 2, and 3 form a single progressive `Native.UI` track, while Option 4 is an alternative or complement for web-oriented UIs.

### Option 1: Optional Native UI Module Backed by `Native.UI.Multiplatform` (Imperative + Runtime `.nuiform`)

Ship an optional native module DLL (for example `import ui from "ui:native"` or `import ui from "std:ui"`) linking `Native.UI.Multiplatform.nlib`. Scripts that do not import it pay zero overhead. Under one module, authors can choose between two styles:

**1. Imperative scripting** (best for small utilities, launchers, and dynamic layouts):

```javascript
import ui from "ui:native";
import http from "std:http";

const form = new ui.Form({ title: "Status", width: 420, height: 220 });
const stack = form.add(new ui.StackPanel({
  dock: "fill", spacing: 8, padding: 16
}));
const lbl = stack.add(new ui.Label({ text: "Ready" }));
const btn = stack.add(new ui.Button({
  text: "Check", isDefault: true
}));

btn.onClick(async () => {
  lbl.text = "Checking...";
  const res = await http.get("https://example.com");
  lbl.text = `HTTP ${res.status}`;
});

await ui.run(form);
```

**2. Visual design in `FormDesigner.exe` + runtime `.nuiform` hydration** (best for data-entry forms, settings screens, and multi-control dialogs):

```javascript
import ui from "ui:native";

const form = ui.loadForm("SettingsForm.nuiform");
const chkDark = form.find("chkDark");

form.find("btnSave").onClick(() => {
  ui.themeMode = chkDark.checked ? "dark" : "light";
  ui.messageBox("Saved!", "Settings");
});

await ui.run(form);
```

Because `NuiformHydrator.HydrateForm` already builds the full control tree at runtime without reflection, scripts can load `.nuiform` files edited in `FormDesigner.exe` directly with no intermediate code-generation or build step.

### Option 2: Typed Code-Behind via `NuiformGen --lang wlg`

As an optional companion to Option 1 for larger multi-form applications, `NuiformGen` (`../Native.UI/libraries/Native.UI.Shared/Design/NuiformCodeGen.cs`) could gain a `--lang wlg` target that generates a typed WebLingo base class from a `.nuiform` file, mirroring its existing `--lang cs` and `--lang pas` targets:

```javascript
import { SettingsFormBase } from "./SettingsForm.designer.wlg";

class SettingsForm extends SettingsFormBase {
  onSaveClick() {
    this.lblStatus.text = this.chkDark.checked ? "Dark" : "Light";
  }
}
```

This keeps `.nuiform` files as the single visual source of truth while giving larger applications named control properties, event wiring from `OnClick="..."` attributes, and cleaner separation between layout and logic. Note that any change to `NuiformGen` itself would be made in the `Native.UI` repository under its own rules.

### Option 3: Tiered Rollout ("Script UI Essentials" First)

Rather than hand-binding all 60 controls in one initial pass, `Native.UI` exposure can be staged into three usable tiers:

| Tier | Scope | Value Delivered |
| --- | --- | --- |
| Tier 1 — Script UI Essentials | `messageBox`, `confirm`, `prompt`, `openFile`, `saveFile`, `selectFolder`, `colorDialog`, `fontDialog`, `clipboard`, `Form`, and 8–10 core controls (`Label`, `Button`, `TextBox`, `CheckBox`, `ComboBox`, `ListBox`, `ProgressBar`, `StackPanel`, `GridPanel`) | Immediate practical GUI scripts and interactive dialogs with a compact, well-tested API |
| Tier 2 — Visual `.nuiform` Hydration | `ui.loadForm(path)` via `NuiformHydrator` plus generic `Control` wrapper using `PropertyInspection` and `WebLingoNativeClass.DeclareFallback` | Unlocks all 60 controls and visual `FormDesigner.exe` authoring without writing 60 bespoke native wrapper classes up front |
| Tier 3 — Rich Controls, Menus, and MVVM | First-class APIs for `DataGrid`, `CodeEditor`, `TreeView`, `MainMenu`, `ToolBar`, `StatusBar`, `PaintBox`, `SvgImage`, system tray/notifications, themes, and WebLingo map/object binding to `Observable*` models | Full desktop application development on par with compiled Native C#/Pascal apps |

### Option 4: Alternative or Complement — Local WASP + Embedded WebView

For developers who already prefer HTML, CSS, and `.wasp` templates over desktop widget trees, `weblingow` could host an in-process loopback WASP server inside a lightweight native window embedding the OS webview (WebView2 on Windows, WebKitGTK on Linux, WKWebView on macOS), either as a standalone `ui:webview` module or as a `WebView` control hosted inside a `Native.UI` form.

| Aspect | `Native.UI` Module | Local WASP + Embedded WebView |
| --- | --- | --- |
| Startup time and memory | Instant startup, a few MB RAM, no browser engine | Higher memory and startup overhead (browser/WebView2 process) |
| Native look and feel | True native Win32/Direct2D, GTK 4, and AppKit controls with OS dark mode | Web/CSS UI (well suited to dashboards and rich HTML documents) |
| Authoring workflow | Visual `FormDesigner.exe` (`.nuiform`) or imperative WebLingo | `.wasp` templates + HTML/CSS/JavaScript |
| External runtime dependencies | None (self-contained native binary) | Requires WebView2 runtime on Windows / WebKitGTK on Linux |

## 4. Technical Seams and Platform Feasibility

Before committing to an implementation, five concrete architectural boundaries must be respected across all supported hosts, platforms, and build modes.

### 4.1 Event Loop and `async`/`await` Integration

WebLingo's `WebLingoNativeFunction` delegate is synchronous and cannot directly invoke arbitrary WebLingo script closures re-entrantly from inside an OS window procedure. However, combining three existing mechanisms solves this cleanly with **zero changes to WebLingo's VM, bytecode, or scheduler**:

1. `Native.UI.Multiplatform` runs its OS message loop (`Application.Run`) on a dedicated UI thread.
2. Property reads, property writes, and control methods called from the WebLingo script marshal to the UI thread via `Application.Invoke` / `Application.BeginInvoke` (`NativeUiMarshal`).
3. OS UI events (`Click`, `TextChanged`, `Closing`, `Timer`, etc.) enqueue a lightweight event record and resolve a pending `WebLingoScheduler.TryWaitForHost<UiEvent>` task on the WebLingo worker.
4. A small event-dispatch loop declared via `WebLingoNativeClass.DeclareWebLingoMethods` awaits incoming UI events and invokes each registered WebLingo callback (including `async` handlers).

Because callbacks execute on WebLingo's normal single-threaded cooperative scheduler rather than inside `WndProc`, `async` event handlers calling `std:http`, `std:db`, `std:fs`, `delay`, or `std:workers` run concurrently without freezing the window or corrupting VM state.

**macOS thread-0 constraint:** Windows (Win32) and Linux (GTK 4) allow the UI message loop to run on a dedicated UI thread, so no CLI host changes are needed there. macOS AppKit, however, requires `NSApplication.run` on OS thread 0 (the process main thread). Because `WebLingoCommandThread` already runs the WebLingo VM on a secondary 16 MB thread while thread 0 merely blocks in `thread.Join()`, supporting macOS GUI apps later requires only a small main-thread handoff hook in `WebLingoCommandThread` so thread 0 can enter the platform UI loop when requested.

### 4.2 Native (`ncs`) vs. Managed (`.NET 10`) Builds

`Native.UI.Multiplatform` and `Native.UI.Windows` are Native C# (`ncs`) libraries built around deterministic manual ownership (`Object.Free`, `Link<T>`, no CLR GC) and compile to `.nlib` / native binaries, not managed `.NET 10` assemblies. This creates a deliberate build-mode choice:

- **Choice A — Native-only module (simplest):** Ship the `Native.UI` module only in the native `ncs` builds of `weblingow` / `weblingo` (the primary Windows MSI and native ZIP/tarball distributions), documenting it as native-only just as `windows:com` is Windows-only. Managed `.NET 10` builds either omit it or report a clear diagnostic if imported.
- **Choice B — Thin C-ABI bridge (`nativeui.dll`) for dual-build parity:** Expose a narrow `cdecl` C ABI around `Native.UI.Multiplatform` (or around the hydrator + property inspection + event queue), linked directly in native builds and called via `P/Invoke` from managed `.NET 10` builds. This adds maintenance surface but preserves managed/native parity if desired.

### 4.3 Portable Core Boundary and Zero Cost When Unused

- Keep `WebLingo.Core`, `WebLingo.Language`, `WebLingo.Bytecode`, `WebLingo.Compiler`, `WebLingo.Runtime`, `WebLingo.VM`, `WebLingo.Templates`, and `WebLingo.Hosting*` completely free of GUI references.
- Add the UI module to `wasp`'s refused module list (`WebLingoNativeModuleLoader.Refused`), just as `std:console` and `std:workers` are refused in web sites.
- Keep the module in its own DLL (`ui/native.dll` or `std/ui.dll`) so console scripts, WASP sites, and `WebLingo.Embed` never load or ship UI code unless needed.

### 4.4 Packaging, File Associations, and `weblingow` Ergonomics

- **File extension:** `.wlg` is already registered by the Windows MSI (`Installers/Windows/Msi/Package.wxs`) and ZIP installers. Decide whether GUI scripts remain `.wlg` (launched with `weblingow` or via shortcut) or whether an optional `.wlgw` extension (mirroring Python's `.py` / `.pyw`) should associate directly with `weblingow.exe "%1" %*` so double-clicking a GUI script in Explorer opens no console while console `.wlg` scripts still work normally.
- **Bare `weblingow` with no arguments:** Today running `weblingow.exe` with no arguments prints usage to a detached buffer and exits silently with code 0. With an optional UI module (or even a lightweight Win32 dialog), bare `weblingow` could either stay silent (current behavior) or show a small native About / Open Script dialog.
- **App polish (later):** Setting a custom window icon from a script (`form.icon = "app.ico"`), and optionally packaging a `.wlg` script plus `.nuiform` assets for distribution.

### 4.5 Automated Testing Without Disrupting the User's Desktop

Per `AGENTS.md` (section 11, "Exercising a Program Without a Person"), no test may open a window or dialog on the user's interactive desktop:

- Control creation, `.nuiform` hydration, layout, property binding, and visual rendering tests can run headlessly via `Native.UI.Multiplatform`'s `form.RenderToBitmap()`.
- End-to-end window and message-loop tests on Windows must run on an isolated desktop via `Tools\OnDesk` (in `.projects`).

## 5. Recommended Direction

For the best balance of capability, native weight, and implementation effort, **Option 1 paired with Option 3's tiered rollout using `Native.UI.Multiplatform`** is recommended:

1. Build an optional native module (targeting native `ncs` builds first) using the `NativeUiMarshal` + `WebLingoScheduler.TryWaitForHost<T>` + `DeclareWebLingoMethods` async event pump so zero core VM changes are required and `async` handlers stay responsive.
2. Deliver **Tier 1** (common dialogs, `Form`, core controls) and **Tier 2** (`ui.loadForm("*.nuiform")` via `NuiformHydrator` + dynamic properties via `PropertyInspection` and `DeclareFallback`) together early, giving WebLingo users immediate visual design via `FormDesigner.exe`.
3. Expand to **Tier 3** (rich controls like `DataGrid` and `CodeEditor`, menus, tray, MVVM) and optional **Option 2** (`NuiformGen --lang wlg`) once real apps validate the API ergonomics.

## 6. Open Questions for the Owner

The following decisions are **Open** and should be settled before any implementation begins:

1. **Module scheme and name:** Should the module be `std:ui` (installed under `std/ui.dll`), or a separate optional scheme such as `ui:native` (installed under `ui/native.dll` so GUI support can be packaged or toggled independently of `std`)?
2. **UI library target:** Should the module target `Native.UI.Multiplatform` (Windows, Linux, macOS parity) or `Native.UI.Windows` (Windows-only)?
3. **Managed `.NET 10` parity vs. native-only:** Is a native-only (`ncs`) UI module acceptable (mirroring how `windows:com` is Windows-only), or should managed `.NET 10` builds of `weblingow` also support it through a thin C-ABI wrapper DLL?
4. **Initial scope:** Should v1 cover Tier 1 + Tier 2 (`Form`, common dialogs, core controls, and runtime `.nuiform` loading via `NuiformHydrator`), or start with dialogs-only or full Tier 3?
5. **File association and bare `weblingow` UX:** Should GUI scripts use `.wlg` only, or introduce `.wlgw` associated with `weblingow.exe` (like `.py` / `.pyw`)? Should running `weblingow.exe` with no arguments stay silent or show a small About / Open Script dialog?
6. **MaxLingo sharing:** Should `maxlingo` / a future `maxlingow` share the same optional UI module so standalone general-purpose scripts can also build desktop GUIs?

# MaxLingo — General-Purpose Scripting and Embedding Plan

**Written:** 3 December 2026, at the owner's request.
**Status:** Direction and names **Approved** (3 December 2026); architectural details in sections 3 and 4 **Proposed** or **Open** until approved by the owner.

## 1. Overview and Approved Decisions

The existing **WebLingo** name stays attached to the web-oriented language and its integration with **WASP** on the Web. Alongside it, **MaxLingo** is introduced as the compiler and runtime for general-purpose scripting and host-application embedding.

In short: **MaxLingo is WebLingo without the Web** — equivalently, **WebLingo is MaxLingo specialized for the Web**. Initially they are the same core language, with WebLingo acting as the web-oriented dialect tied to WASP.

| Item | MaxLingo (general-purpose / embeddable) | WebLingo (web-oriented dialect) | Status |
| --- | --- | --- | --- |
| Product name | MaxLingo | WebLingo (paired with WASP) | Approved (3 December 2026) |
| Primary role | General-purpose scripting and embedding in host applications | Server-side web scripting and WASP web templates | Approved (3 December 2026) |
| Compiler / runtime CLI | `maxlingo` (`maxlingo.exe` on Windows) | `weblingo` (`weblingo.exe`) and `wasp` (`wasp.exe`) | Approved (3 December 2026) |
| Source file extension | `.maxl` | `.wlg` (scripts/modules), `.wasp` (templates) | Approved (3 December 2026) |
| Bytecode file extension | `.maxb` | `.wlb` | Approved (3 December 2026) |

## 2. Rationale

Keeping WebLingo for the Web and introducing MaxLingo for general-purpose scripting and embedding avoids churn while giving each use case an accurate identity:

- **Zero disruption to WebLingo and WASP:** Existing `.wlg`, `.wlb`, and `.wasp` files, documentation, installers, editor extensions, and deployment workflows stay intact with no breaking rename.
- **Clear identity for non-web users:** Developers adopting the language for CLI scripting, automation, or embedding inside desktop/native applications (such as Optimax tools) are not misled by a "Web" prefix.
- **Clean names and extensions:** `MaxLingo`, `maxlingo.exe`, `.maxl`, and `.maxb` are free in GitHub Linguist and carry no mainstream Windows file-association conflicts (unlike `.max`, which collides heavily with Autodesk 3ds Max; `.maxl` has only a niche secondary convention in Oracle Essbase MaxL, and `.maxb` was used only by legacy Cycling '74 Max 4 binary patchers).

## 3. Proposed Architecture

The following architectural choices are **Proposed** to keep MaxLingo and WebLingo maintainable without duplicating the compiler or VM. None of them is approved until the owner confirms it.

### 3.1 One Shared Core Engine, Not a Fork

Maintain a single shared compiler, bytecode verifier, runtime, register VM, and non-web standard library core owned by MaxLingo, rather than two parallel codebases. WebLingo sits on top of that core as a thin web-oriented dialect and host layer that adds WASP templates, HTTP/hosting abstractions, web-specific standard modules, and per-site capability policies. Bug fixes, optimizations, and core language improvements then land once for both products.

### 3.2 Unified Bytecode Format With a Dialect/Capability Flag

Keep `.maxb` and `.wlb` on the same underlying portable bytecode container format (currently WLBC), distinguished by a header dialect or required-capabilities flag:

- `weblingo` and `wasp` can load `.maxb` libraries directly, since MaxLingo is the core subset.
- `maxlingo` can reject a `.wlb` module that requires web/WASP host capabilities with a clear diagnostic instead of failing later with missing globals or host hooks.

### 3.3 One-Way Cross-Import Direction

Allow WebLingo scripts and WASP pages (`.wlg` / `.wasp`) to import MaxLingo libraries (`.maxl` / `.maxb`) directly, so general-purpose libraries written once for MaxLingo work on the Web unchanged. Keep MaxLingo unaware of `.wlg` and `.wasp` files so standalone scripts and embedded hosts never take an accidental dependency on web-only features.

### 3.4 Embedding First

Because embedding is a primary goal for MaxLingo, keep the core engine strictly free of process-global state, console assumptions, and web-host dependencies (building directly on WebLingo's existing portable-core architecture and Native C# portability contract in `Documents/native-compatibility.md`). Host applications should be able to instantiate isolated runtimes, expose host objects/functions, enforce execution/memory budgets, and compile or load `.maxl`/`.maxb` code in-process.

## 4. Open Questions for the Owner

The following choices are **Open** and should be settled before implementation begins:

1. **Windowless Windows host (`maxlingow.exe`):** Should MaxLingo also ship a windowless Windows executable (`maxlingow.exe`, mirroring `weblingow.exe`) for GUI and desktop automation scripts that should not open a console window?
2. **Configuration file name:** Should standalone MaxLingo scripts read `maxlingo.config` (mirroring `weblingo.config`) for configured module schemes, databases, and host permissions?
3. **Repository and namespace layout:** Should MaxLingo live in this repository (with shared `MaxLingo.*` core projects referenced by `WebLingo.*` projects), in the Native C# port repository, or in a separate repository once the Native C# compiler builds it?
4. **Embedding ABI (Approved, 13 December 2026; updated 18 and 25 December 2026):** Expose MaxLingo/WebLingo to non-C# host applications (starting with MarkPad in Delphi 13, both Win32 and Win64) through a self-contained C-ABI shared library (`maxlingo.dll`, `libmaxlingo.so`, `libmaxlingo.dylib`) compiled directly from the single C# source via `ncs --target dll` across all 7 concrete targets (`win-x64`, `win-x86`, `win-arm64`, `linux-x64`, `linux-arm64`, `macos-arm64`, `macos-x64`) with zero external `.NET` runtime dependency, together with a thin Delphi wrapper unit (`Bindings/Delphi/MaxLingo.pas`), while retaining the managed AnyCPU `WebLingo.Embed` NuGet package for `.NET 10` hosts. The v2 C ABI (adding retained script functions, argument builder, and result return values) is specified in `Documents/maxlingo-embedding-abi.md` and `Bindings/C/maxlingo.h`.
5. **Editor and tooling support:** Should `Editors/VSCode` and `Editors/NotepadPlusPlus` register `.maxl` alongside `.wlg` right away, sharing the same grammar while the core language is identical?

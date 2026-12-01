# WebLingo and WASP on macOS

**Begun:** 30 November 2026, at the owner's request (the task "macOS Support" of `TO-DO.md`): WebLingo and WASP run on
macOS, on Apple Silicon (arm64) and Intel (x64), as they run on Linux.
**Scope:** what is decided, what may differ on macOS, and the work's parts, each a task of `TO-DO.md`. Kept to what is
decided and built.

## 1. What is decided

- **CI on macOS** (the owner's answer, 30 November 2026, A1 (a) of "macOS Support"): `.github/workflows/build.yml`'s
  build-and-test job runs on `macos-latest` too, GitHub's arm64 machines, beside Windows and Linux, on every push and
  pull request, building and running the whole suite.
- **Unsigned for the beta** (A2 (a)): the macOS package is not signed or notarized; its readme says how to allow a
  download Gatekeeper stops, signing left for a later release.
- **Windows's alone, by design:** `windows:com`, `weblingow` and IIS.

## 2. What may differ on macOS

Every project targets plain `net10.0`, which .NET 10 runs on macOS, and `std:env` gives `"macos"` as
`Environment.os`; but nothing had been built, tested or run on a Mac before this work. What may differ:

- **Running a program.** `std:process` runs a program through the platform's `DotNetProcessRunner`, which has a
  Windows way (`WindowsProcessCapture`, a job object) and a Unix way (`UnixProcessCapture`, a process group) of
  stopping a program's descendants with it, and on any other system .NET's `Process`, which stops the program alone.
  The Unix way was Linux's alone, macOS falling to .NET's; it serves macOS too since 1 December 2026, macOS making a
  pipe without `pipe2` and duplicating a descriptor with its own constant, its test run there.
- **The console's members**, some of which .NET has on Windows alone (`PlatformError` elsewhere).
- **File names.** APFS, macOS's file system, compares names ignoring case by default, as Windows does and Linux does
  not: the site's paths and the file capabilities already compare so on macOS (`WebLingoSchemes`,
  `DotNetFileCapabilities`, `WebLingoWaspServer`), the debugger's not yet (`WebLingoDebugSession`).
- **Tests** that start nginx, Apache httpd or the databases, which run on Windows alone and are skipped elsewhere, and
  tests written for Linux where they mean any system but Windows.

## 3. Its parts

Each a task of `TO-DO.md`, of the title "macOS Support, Part N: …", under the task "macOS Support".

1. **CI on macOS, and what fails there fixed.** The job's platforms gain `macos-latest`, on the branch
   `claude/macos-support`, pushed with the owner's go-ahead, which lands on `main` once macOS passes, so that `main`'s
   CI stays green meanwhile. Done: its first run passed (1 December 2026, run 46567916715); and `std:process` stops a
   program's descendants there since, its test run there (run 46568866887).
2. **The package.** `weblingo-<version>-osx-arm64.tar.gz` and `…-osx-x64.tar.gz`, as Linux's archive is, with
   `install.sh`, `uninstall.sh` and a readme saying how to allow it; installed, run and removed on CI's macOS machine;
   made by the release workflow with the others, in `SHA256SUMS`. Done: `Installers/macOS`, CI's `macos-installer`
   job passing (run 46569158300).
3. **The documents.** The release notes' table, the root `README.md`, the getting-started guide, the WASP User Manual
   and `Documents/beta-release.md` say what macOS has, and what is not tried there yet.

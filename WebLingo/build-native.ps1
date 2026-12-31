param(
    [switch]$O0,
    [switch]$Trace,
    [switch]$RebuildCore,
    [switch]$Incremental,
    [switch]$UiOnly,
    [string]$NcsPath = "",
    [ValidateSet("win-x64", "win-x86", "win-arm64", "linux-x64", "linux-arm64", "macos-arm64", "macos-x64")]
    [string]$Platform = "win-x64",
    [string]$MacOsSdk = "",
    [string]$LinuxSysroot = "",
    [string]$OutputDir = "",
    [string]$BuildStamp = ""
)

$ErrorActionPreference = "Stop"

$isWindowsTarget = ($Platform -like "win-*")
$isMacTarget = ($Platform -like "macos-*")
$isLinuxTarget = ($Platform -like "linux-*")
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$srcRoot = Join-Path $scriptDir "src"
$baseVariant = if ($Platform -eq "win-x64") { "native" } else { "native-$Platform" }
$variant = if ($Trace) { "$baseVariant-trace" } else { $baseVariant }
$objRoot = Join-Path $scriptDir "obj\$variant"
$pubRoot = if (-not [string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir } else { Join-Path $scriptDir "publish\$variant" }
$stdObjRoot = Join-Path $objRoot "std"
$stdPubRoot = Join-Path $pubRoot "std"
$winObjRoot = Join-Path $objRoot "windows"
$winPubRoot = Join-Path $pubRoot "windows"
$uiObjRoot = Join-Path $objRoot "ui"
$uiPubRoot = Join-Path $pubRoot "ui"

function Test-NcsSupportsPlatform([string]$exe, [string]$targetPlatform) {
    $help = (& $exe --help 2>&1) -join "`n"
    if ($help -notmatch '--platform') { return $false }
    if ($targetPlatform -like 'linux-*') {
        return ($help -match [regex]::Escape($targetPlatform))
    }
    if ($targetPlatform -eq 'win-x86') {
        if ($help -match 'win-x86') { return $true }
        $ver = (& $exe --version 2>&1) -join "`n"
        if ($ver -match 'HNIR format (\d+)') {
            return ([int]$Matches[1] -ge 44)
        }
        return $false
    }
    return ($help -match [regex]::Escape($targetPlatform))
}

if ([string]::IsNullOrWhiteSpace($NcsPath)) {
    if (-not [string]::IsNullOrWhiteSpace($env:NCS_EXE)) {
        $NcsPath = $env:NCS_EXE
    } else {
        $parentDir = Split-Path -Parent $repoRoot
        $candidates = [System.Collections.Generic.List[string]]::new()
        $fromPath = Get-Command "ncs.exe" -ErrorAction SilentlyContinue
        if ($null -ne $fromPath) { $candidates.Add($fromPath.Source) }
        $candidates.Add((Join-Path $parentDir "DevTools\artifacts\ncp-dist\bin\ncs.exe"))
        $candidates.Add((Join-Path $parentDir "DevTools\src\frontends\csharp\NativeCSharp.Compiler\bin\Release\net10.0\ncs.exe"))
        $fallback = ""
        foreach ($cand in $candidates) {
            if (-not (Test-Path $cand)) { continue }
            if ([string]::IsNullOrWhiteSpace($fallback)) { $fallback = $cand }
            if (Test-NcsSupportsPlatform $cand $Platform) { $NcsPath = $cand; break }
        }
        if ([string]::IsNullOrWhiteSpace($NcsPath)) { $NcsPath = $fallback }
    }
}
if ([string]::IsNullOrWhiteSpace($NcsPath) -or -not (Test-Path $NcsPath)) {
    throw "ncs.exe not found. Install ncs on PATH, set NCS_EXE, or pass -NcsPath."
}
Write-Host "Using ncs: $NcsPath"
if ([string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_CORE)) {
    $parentDir = Split-Path -Parent $repoRoot
    $siblingCore = Join-Path $parentDir "DevTools\runtime\NativeCore"
    if (Test-Path $siblingCore) {
        $env:NATIVE_COMPILER_CORE = $siblingCore
    }
}
$parentDir = Split-Path -Parent $repoRoot
if ($isMacTarget) {
    if ([string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_LLVM)) {
        $ncsRoot = Split-Path -Parent (Split-Path -Parent $NcsPath)
        $localLd64 = Join-Path $ncsRoot "toolchains\LLVM-23.1.4\bin\ld64.lld.exe"
        if (-not (Test-Path $localLd64)) {
            $siblingLlvm = Join-Path $parentDir "DevTools\toolchains\LLVM-23.1.4"
            if (Test-Path (Join-Path $siblingLlvm "bin\ld64.lld.exe")) {
                $env:NATIVE_COMPILER_LLVM = $siblingLlvm
            }
        }
    }
    if ([string]::IsNullOrWhiteSpace($MacOsSdk) -and [string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_MACOS_SDK)) {
        $siblingSdk = Join-Path $parentDir "DevTools\toolchains\MacOSX.sdk"
        if (Test-Path $siblingSdk) {
            $MacOsSdk = $siblingSdk
        }
    }
}
if ($isLinuxTarget) {
    $linuxArch = if ($Platform -eq "linux-arm64") { "arm64" } else { "x64" }
    if ([string]::IsNullOrWhiteSpace($LinuxSysroot) -and [string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_LINUX_SYSROOT)) {
        $siblingSysroot = Join-Path $parentDir "DevTools\toolchains\linux-sysroot-$linuxArch"
        if (Test-Path $siblingSysroot) {
            $LinuxSysroot = $siblingSysroot
        }
    }
}

New-Item -ItemType Directory -Force -Path $objRoot, $pubRoot, $stdObjRoot, $stdPubRoot | Out-Null
if ($isWindowsTarget) {
    New-Item -ItemType Directory -Force -Path $winObjRoot, $winPubRoot | Out-Null
}

$optFlag = if ($O0) { "-O0" } else { "-O2" }
$commonFlags = @($optFlag, "--platform", $Platform, "--nullable", "enable", "-d", "NATIVE_CSHARP")
if (-not [string]::IsNullOrWhiteSpace($MacOsSdk)) { $commonFlags += @("--macos-sdk", $MacOsSdk) }
if (-not [string]::IsNullOrWhiteSpace($LinuxSysroot)) { $commonFlags += @("--linux-sysroot", $LinuxSysroot) }
if ($Trace) { $commonFlags += "--trace" }

# 1. Implicit global usings matching Microsoft.NET.Sdk (<ImplicitUsings>enable</ImplicitUsings>)
$globalUsingsFile = Join-Path $objRoot "GlobalUsings.g.cs"
$globalUsingsContent = @"
// <auto-generated/>
global using global::System;
global using global::System.Collections.Generic;
global using global::System.IO;
global using global::System.Linq;
global using global::System.Threading;
global using global::System.Threading.Tasks;
"@
if (-not (Test-Path $globalUsingsFile) -or (Get-Content -Raw $globalUsingsFile) -ne $globalUsingsContent) {
    [System.IO.File]::WriteAllText($globalUsingsFile, $globalUsingsContent, [System.Text.UTF8Encoding]::new($false))
}

function Write-WebLingoSources([string]$projectDir, [string]$namespaceName, [string]$wlgPattern, [string]$outFile) {
    $files = Get-ChildItem -Path (Join-Path $projectDir $wlgPattern) -File | Sort-Object Name
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.Append("// <auto-generated/>`n")
    [void]$sb.Append("// The built-ins written in WebLingo, from their .wlg files (build-native.ps1).`n")
    [void]$sb.Append("namespace $namespaceName;`n`n")
    [void]$sb.Append("internal static class WebLingoSources`n{`n")
    foreach ($f in $files) {
        $text = [System.IO.File]::ReadAllText($f.FullName).Replace("`r`n", "`n").Replace("`r", "`n")
        if ($text.EndsWith("`n")) { $text = $text.Substring(0, $text.Length - 1) }
        $name = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
        [void]$sb.Append("    public const string $name = `"")
        foreach ($c in $text.ToCharArray()) {
            switch ($c) {
                '\' { [void]$sb.Append("\\") }
                '"' { [void]$sb.Append('\"') }
                "`n" { [void]$sb.Append("\n") }
                "`t" { [void]$sb.Append("\t") }
                default {
                    $code = [int]$c
                    if ($code -lt 32 -or $code -gt 126) { [void]$sb.Append("\u" + $code.ToString("X4")) }
                    else { [void]$sb.Append($c) }
                }
            }
        }
        [void]$sb.Append("`";`n`n")
    }
    $sb.Length -= 1
    [void]$sb.Append("}`n")
    $generated = $sb.ToString()
    $dir = Split-Path -Parent $outFile
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    if (-not (Test-Path $outFile) -or [System.IO.File]::ReadAllText($outFile) -ne $generated) {
        [System.IO.File]::WriteAllText($outFile, $generated, [System.Text.UTF8Encoding]::new($false))
    }
}

function Write-BuildInfo([string]$outFile) {
    $props = [xml](Get-Content (Join-Path $scriptDir "Directory.Build.props"))
    $productVersion = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
    if ([string]::IsNullOrWhiteSpace($productVersion)) { $productVersion = "0.26" }
    if (-not [string]::IsNullOrWhiteSpace($BuildStamp)) {
        $stamp = $BuildStamp
    } else {
        $now = (Get-Date).ToUniversalTime()
        $stamp = "$($now.Year).$($now.Month).$($now.Day).$([int]($now.ToString('HHmm')))"
    }
    $commit = ""
    try {
        $rev = (git -C $repoRoot rev-parse --short=7 HEAD 2>$null)
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($rev)) { $commit = $rev.Trim() }
    } catch { }
    $content = @"
// <auto-generated/>
namespace WebLingo.Cli;

internal static class WebLingoBuildInfo
{
    public const string ProductVersion = "$productVersion";
    public const string BuildStamp = "$stamp";
    public const string Commit = "$commit";
}
"@
    if (-not (Test-Path $outFile) -or [System.IO.File]::ReadAllText($outFile) -ne $content) {
        [System.IO.File]::WriteAllText($outFile, $content, [System.Text.UTF8Encoding]::new($false))
    }
}

function Get-ProjectSources([string[]]$projects, [string[]]$excludeFileNames = @()) {
    $list = [System.Collections.Generic.List[string]]::new()
    foreach ($p in $projects) {
        $dir = Join-Path $srcRoot $p
        if (-not (Test-Path $dir)) { throw "Project folder not found: $dir" }
        $cs = Get-ChildItem -Path $dir -Recurse -Filter "*.cs" | Where-Object {
            $_.FullName -notmatch '\\(bin|obj)\\' -and ($excludeFileNames -notcontains $_.Name)
        } | Sort-Object FullName
        foreach ($f in $cs) { $list.Add($f.FullName) }
    }
    return $list
}

function Invoke-Ncs([string]$label, [string[]]$argsList) {
    $rsp = Join-Path $objRoot ("$label.rsp")
    [System.IO.File]::WriteAllLines($rsp, $argsList, [System.Text.UTF8Encoding]::new($false))
    Write-Host "==> ncs [$label]"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $NcsPath "@$rsp"
    if ($LASTEXITCODE -ne 0) {
        throw "ncs failed for '$label' with exit code $LASTEXITCODE"
    }
    Write-Host "    done in $([math]::Round($sw.Elapsed.TotalSeconds, 1))s"
}

# 2. Emit shared NativeCore library + .nlib
$coreDir = Join-Path $objRoot "core"
New-Item -ItemType Directory -Force -Path $coreDir | Out-Null
$coreFileName = if ($isWindowsTarget) { "NativeCore.dll" } elseif ($isMacTarget) { "libNativeCore.dylib" } else { "libNativeCore.so" }
$coreNlibName = "NativeCore.nlib"
$coreDll = Join-Path $coreDir $coreFileName
$coreNlib = Join-Path $coreDir $coreNlibName
if ($RebuildCore -or -not (Test-Path $coreDll) -or -not (Test-Path $coreNlib)) {
    Invoke-Ncs "NativeCore" (@("--emit-core-dll", $coreDll) + $commonFlags)
}
Copy-Item -Force $coreDll (Join-Path $pubRoot $coreFileName)

# 3. Generate WebLingo.Compiler WebLingoSources.g.cs and build WebLingo.Engine library
$compilerSourcesGen = Join-Path $objRoot "WebLingo.Compiler.Sources.g.cs"
Write-WebLingoSources (Join-Path $srcRoot "WebLingo.Compiler") "WebLingo.Compiler" "Builtins\*.wlg" $compilerSourcesGen

$engineProjects = @(
    "WebLingo.Core",
    "WebLingo.Language",
    "WebLingo.Bytecode",
    "WebLingo.Compiler",
    "WebLingo.Runtime",
    "WebLingo.VM",
    "WebLingo.Platform.Abstractions"
)
$engineFileName = if ($isWindowsTarget) { "WebLingo.Engine.dll" } elseif ($isMacTarget) { "libWebLingo.Engine.dylib" } else { "libWebLingo.Engine.so" }
$engineNlibName = if ($isWindowsTarget) { "WebLingo.Engine.nlib" } else { "libWebLingo.Engine.nlib" }
$engineDll = Join-Path $objRoot $engineFileName
$engineNlib = Join-Path $objRoot $engineNlibName
$engineArgs = [System.Collections.Generic.List[string]]::new()
foreach ($f in $commonFlags) { $engineArgs.Add($f) }
$engineArgs.Add("--target"); $engineArgs.Add("library")
$engineArgs.Add("--shared-core"); $engineArgs.Add($coreDir)
$engineArgs.Add("-o"); $engineArgs.Add($engineDll)
$engineArgs.Add($globalUsingsFile)
$engineArgs.Add($compilerSourcesGen)
foreach ($s in (Get-ProjectSources $engineProjects)) { $engineArgs.Add($s) }
$engineRebuilt = $false
if (-not $Incremental -or -not (Test-Path $engineDll) -or -not (Test-Path $engineNlib)) {
    Invoke-Ncs "WebLingo.Engine" $engineArgs.ToArray()
    $engineRebuilt = $true
}
Copy-Item -Force $engineDll (Join-Path $pubRoot $engineFileName)

# 4. Build each std module as a separate native library
$modExt = if ($isWindowsTarget) { ".dll" } elseif ($isMacTarget) { ".dylib" } else { ".so" }
$exeExt = if ($isWindowsTarget) { ".exe" } else { "" }
$stdModules = @(
    @{ Project = "WebLingo.StdLib";             Stem = "system";       ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Math";        Stem = "math";         ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Path";        Stem = "path";         ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Csv";         Stem = "csv";          ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Random";      Stem = "random";       ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Console";     Stem = "console";      ExtraLibs = @((Join-Path $stdObjRoot "system.nlib")); Wlg = "Console.wlg" },
    @{ Project = "WebLingo.StdLib.Env";         Stem = "env";          ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Fs";          Stem = "fs";           ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Process";     Stem = "process";      ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Test";        Stem = "test-support"; ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Tasks";       Stem = "tasks";        ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Compression"; Stem = "compression";  ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Url";         Stem = "url";          ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Log";         Stem = "log";          ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Shared";      Stem = "shared";       ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Workers";     Stem = "workers";      ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Crypto";      Stem = "crypto";       ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Net";         Stem = "net";          ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Http";        Stem = "http";         ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Mail";        Stem = "mail";         ExtraLibs = @(); Wlg = $null },
    @{ Project = "WebLingo.StdLib.Db";          Stem = "db";           ExtraLibs = @(); Wlg = "Database.wlg" }
)

foreach ($mod in $stdModules) {
    $projDir = Join-Path $srcRoot $mod.Project
    if (-not (Test-Path $projDir)) { continue }
    $modFile = "$($mod.Stem)$modExt"
    $modDll = Join-Path $stdObjRoot $modFile
    $modArgs = [System.Collections.Generic.List[string]]::new()
    foreach ($f in $commonFlags) { $modArgs.Add($f) }
    $modArgs.Add("--target"); $modArgs.Add("library")
    $modArgs.Add("--shared-core"); $modArgs.Add($coreDir)
    $modArgs.Add("-l"); $modArgs.Add($engineNlib)
    foreach ($lib in $mod.ExtraLibs) { $modArgs.Add("-l"); $modArgs.Add($lib) }
    $modArgs.Add("-o"); $modArgs.Add($modDll)
    $modArgs.Add($globalUsingsFile)
    if ($null -ne $mod.Wlg) {
        $gen = Join-Path $objRoot "$($mod.Project).Sources.g.cs"
        Write-WebLingoSources $projDir $mod.Project $mod.Wlg $gen
        $modArgs.Add($gen)
    }
    foreach ($s in (Get-ProjectSources @($mod.Project))) { $modArgs.Add($s) }
    if (-not $Incremental -or $engineRebuilt -or -not (Test-Path $modDll)) {
        Invoke-Ncs ("std-" + $mod.Stem) $modArgs.ToArray()
    }
    Copy-Item -Force $modDll (Join-Path $stdPubRoot $modFile)
}

# 4b. Build windows\*.dll native modules (windows:com) for Windows targets only
if ($isWindowsTarget) {
    $winModules = @(
        @{ Project = "WebLingo.Windows.Com"; Dll = "com.dll" }
    )
    foreach ($mod in $winModules) {
        $projDir = Join-Path $srcRoot $mod.Project
        if (-not (Test-Path $projDir)) { continue }
        $modDll = Join-Path $winObjRoot $mod.Dll
        $modArgs = [System.Collections.Generic.List[string]]::new()
        foreach ($f in $commonFlags) { $modArgs.Add($f) }
        $modArgs.Add("--target"); $modArgs.Add("library")
        $modArgs.Add("--shared-core"); $modArgs.Add($coreDir)
        $modArgs.Add("-l"); $modArgs.Add($engineNlib)
        $modArgs.Add("-o"); $modArgs.Add($modDll)
        $modArgs.Add($globalUsingsFile)
        foreach ($s in (Get-ProjectSources @($mod.Project))) { $modArgs.Add($s) }
        if (-not $Incremental -or $engineRebuilt -or -not (Test-Path $modDll)) {
            Invoke-Ncs ("windows-" + [System.IO.Path]::GetFileNameWithoutExtension($mod.Dll)) $modArgs.ToArray()
        }
        Copy-Item -Force $modDll (Join-Path $winPubRoot $mod.Dll)
    }
}

# 4c. Build ui\native.{dll,so,dylib} (ui:native) if sibling ../Native.UI is present (64-bit targets; Native.UI.Multiplatform imports 64-bit-only GetWindowLongPtrW/SetWindowLongPtrW on Windows)
$uiProjDir = Join-Path $srcRoot "WebLingo.Ui.Native"
$nativeUiRoot = Join-Path $parentDir "Native.UI"
$nativeUiShared = Join-Path $nativeUiRoot "libraries\Native.UI.Shared"
$nativeUiMpSrc = Join-Path $nativeUiRoot "libraries\Native.UI.Multiplatform\src"
if ($Platform -eq "win-x86") {
    Write-Host "Skipping ui:native on win-x86 (Native.UI.Multiplatform Win32User.cs imports 64-bit-only GetWindowLongPtrW/SetWindowLongPtrW)."
} elseif ((Test-Path $uiProjDir) -and (Test-Path $nativeUiShared) -and (Test-Path $nativeUiMpSrc)) {
    New-Item -ItemType Directory -Force -Path $uiObjRoot, $uiPubRoot | Out-Null
    $genSharedDir = Join-Path $uiObjRoot "gen-shared"
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    $uiSources = [System.Collections.Generic.List[string]]::new()
    foreach ($sf in (Get-ChildItem -Path $nativeUiShared -Filter "*.cs" -Recurse | Sort-Object FullName)) {
        $rel = $sf.FullName.Substring($nativeUiShared.Length).TrimStart('\', '/')
        $dst = Join-Path $genSharedDir $rel
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        $text = "#define NATIVE_UI_MULTIPLATFORM`r`n" + [System.IO.File]::ReadAllText($sf.FullName)
        if (-not (Test-Path $dst) -or [System.IO.File]::ReadAllText($dst) -ne $text) {
            [System.IO.File]::WriteAllText($dst, $text, $utf8NoBom)
        }
        $uiSources.Add($dst)
    }
    foreach ($mf in (Get-ChildItem -Path $nativeUiMpSrc -Filter "*.cs" -Recurse | Sort-Object FullName)) {
        $uiSources.Add($mf.FullName)
    }
    $uiWlgGen = Join-Path $uiObjRoot "WebLingo.Ui.Native.Sources.g.cs"
    Write-WebLingoSources $uiProjDir "WebLingo.Ui.Native" "*.wlg" $uiWlgGen
    $uiModFile = "native$modExt"
    $uiModDll = Join-Path $uiObjRoot $uiModFile
    $uiArgs = [System.Collections.Generic.List[string]]::new()
    foreach ($f in $commonFlags) { $uiArgs.Add($f) }
    $uiArgs.Add("--target"); $uiArgs.Add("library")
    $uiArgs.Add("--shared-core"); $uiArgs.Add($coreDir)
    $uiArgs.Add("-l"); $uiArgs.Add($engineNlib)
    $uiArgs.Add("-o"); $uiArgs.Add($uiModDll)
    $uiArgs.Add($globalUsingsFile)
    $uiArgs.Add($uiWlgGen)
    foreach ($s in $uiSources) { $uiArgs.Add($s) }
    foreach ($s in (Get-ProjectSources @("WebLingo.Ui.Native"))) { $uiArgs.Add($s) }
    Invoke-Ncs "ui-native" $uiArgs.ToArray()
    Copy-Item -Force $uiModDll (Join-Path $uiPubRoot $uiModFile)
} elseif (Test-Path $uiProjDir) {
    Write-Host "Skipping ui:native (sibling $nativeUiRoot not found)."
}

# 5. Build weblingo, weblingow (Windows only), and wasp
if ($UiOnly) {
    Write-Host "Native UI build complete ($Platform) -> $uiPubRoot"
    exit 0
}
$nativePlatformExclude = if ($isWindowsTarget) { @("UnixProcessCapture.cs") } else { @("WindowsProcessCapture.cs") }
$nativeSharedProjects = @("WebLingo.Platform.DotNet", "WebLingo.Data.Native")
$buildInfoGen = Join-Path $objRoot "WebLingoBuildInfo.g.cs"
Write-BuildInfo $buildInfoGen

$exeOut = Join-Path $pubRoot "weblingo$exeExt"
$cliArgs = [System.Collections.Generic.List[string]]::new()
foreach ($f in $commonFlags) { $cliArgs.Add($f) }
$cliArgs.Add("--shared-core"); $cliArgs.Add($coreDir)
$cliArgs.Add("-l"); $cliArgs.Add($engineNlib)
$cliArgs.Add("-o"); $cliArgs.Add($exeOut)
$cliArgs.Add($globalUsingsFile)
$cliArgs.Add($buildInfoGen)
foreach ($s in (Get-ProjectSources $nativeSharedProjects $nativePlatformExclude)) { $cliArgs.Add($s) }
foreach ($s in (Get-ProjectSources @("WebLingo.Cli"))) { $cliArgs.Add($s) }
Invoke-Ncs "weblingo" $cliArgs.ToArray()

# 5b. Build weblingow.exe (Windows GUI subsystem, no console attached)
if ($isWindowsTarget) {
    $winExeOut = Join-Path $pubRoot "weblingow.exe"
    $winArgs = [System.Collections.Generic.List[string]]::new()
    foreach ($f in $commonFlags) { $winArgs.Add($f) }
    $winArgs.Add("--subsystem"); $winArgs.Add("windows")
    $winArgs.Add("--shared-core"); $winArgs.Add($coreDir)
    $winArgs.Add("-l"); $winArgs.Add($engineNlib)
    $winArgs.Add("-o"); $winArgs.Add($winExeOut)
    $winArgs.Add($globalUsingsFile)
    $winArgs.Add($buildInfoGen)
    foreach ($s in (Get-ProjectSources $nativeSharedProjects $nativePlatformExclude)) { $winArgs.Add($s) }
    foreach ($s in (Get-ProjectSources @("WebLingo.Cli") @("Program.cs"))) { $winArgs.Add($s) }
    foreach ($s in (Get-ProjectSources @("WebLingo.Windowed.Cli"))) { $winArgs.Add($s) }
    Invoke-Ncs "weblingow" $winArgs.ToArray()
}

# 5c. Build wasp (WASP template compiler + Standalone HTTP + FastCGI server)
$hostingSourcesGen = Join-Path $objRoot "WebLingo.Hosting.Sources.g.cs"
Write-WebLingoSources (Join-Path $srcRoot "WebLingo.Hosting") "WebLingo.Hosting" "*.wlg" $hostingSourcesGen
$waspExeOut = Join-Path $pubRoot "wasp$exeExt"
$waspArgs = [System.Collections.Generic.List[string]]::new()
foreach ($f in $commonFlags) { $waspArgs.Add($f) }
$waspArgs.Add("--shared-core"); $waspArgs.Add($coreDir)
$waspArgs.Add("-l"); $waspArgs.Add($engineNlib)
$waspArgs.Add("-o"); $waspArgs.Add($waspExeOut)
$waspArgs.Add($globalUsingsFile)
$waspArgs.Add($buildInfoGen)
$waspArgs.Add($hostingSourcesGen)
$waspArgs.Add((Join-Path $srcRoot "WebLingo.StdLib\WebLingoTemplateWriteFunctions.cs"))
foreach ($s in (Get-ProjectSources $nativeSharedProjects $nativePlatformExclude)) { $waspArgs.Add($s) }
foreach ($s in (Get-ProjectSources @("WebLingo.Cli") @("Program.cs"))) { $waspArgs.Add($s) }
$waspProjects = @(
    "WebLingo.Templates",
    "WebLingo.Hosting.Abstractions",
    "WebLingo.Hosting",
    "WebLingo.Hosting.DotNet",
    "WebLingo.Hosting.Standalone",
    "WebLingo.Hosting.FastCgi",
    "WebLingo.Wasp.Cli"
)
foreach ($s in (Get-ProjectSources $waspProjects)) { $waspArgs.Add($s) }
Invoke-Ncs "wasp" $waspArgs.ToArray()

# 6. Copy native SQLite DLL (e_sqlite3.dll) beside the native Windows executables
if ($isWindowsTarget) {
    $sqliteCandidates = @(
        (Join-Path $scriptDir "src\WebLingo.Cli\bin\Release\net10.0\runtimes\$Platform\native\e_sqlite3.dll"),
        (Join-Path $env:USERPROFILE ".nuget\packages\sqlitepclraw.lib.e_sqlite3\2.1.13\runtimes\$Platform\native\e_sqlite3.dll")
    )
    $copiedSqlite = $false
    foreach ($cand in $sqliteCandidates) {
        if (Test-Path $cand) {
            Copy-Item -Force $cand (Join-Path $pubRoot "e_sqlite3.dll")
            $copiedSqlite = $true
            break
        }
    }
    if (-not $copiedSqlite) {
        Write-Warning "e_sqlite3.dll for $Platform was not found; SQLite will require e_sqlite3.dll on PATH."
    }
    $stampScript = Join-Path $repoRoot "Installers\Windows\stamp-version.ps1"
    if (Test-Path -LiteralPath $stampScript) {
        $propsXml = [xml](Get-Content (Join-Path $scriptDir "Directory.Build.props"))
        $prodVer = @($propsXml.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
        if ([string]::IsNullOrWhiteSpace($prodVer)) { $prodVer = "0.27" }
        $effStamp = $BuildStamp
        if ([string]::IsNullOrWhiteSpace($effStamp)) {
            $nowUtc = (Get-Date).ToUniversalTime()
            $effStamp = "$($nowUtc.Year).$($nowUtc.Month).$($nowUtc.Day).$([int]$nowUtc.ToString('HHmm'))"
        }
        $nativePes = @(Get-ChildItem -LiteralPath $pubRoot -Recurse -File | Where-Object { $_.Extension -in @('.exe', '.dll') } | ForEach-Object { $_.FullName })
        if ($nativePes.Count -gt 0) {
            & $stampScript -Paths $nativePes -FileVersion $effStamp -ProductVersion $prodVer -ProductName 'WebLingo'
        }
    }
}

Write-Host "Native build complete ($Platform) -> $pubRoot"

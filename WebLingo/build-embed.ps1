<#
.SYNOPSIS
    Builds the native ncs-compiled C-ABI MaxLingo shared library for one or more targets and stages C/Delphi bindings.
.DESCRIPTION
    Compiles WebLingo.Embed and its sandboxed engine/stdlib closure directly to a self-contained native C-ABI shared
    library (maxlingo.dll on Windows, libmaxlingo.so on Linux, libmaxlingo.dylib on macOS) using ncs --target dll
    (zero .NET runtime dependency) into WebLingo\publish\embed\<target>\ alongside Bindings\C\maxlingo.h and
    Bindings\Delphi\MaxLingo.pas.
    Supported targets: all, windows, linux, macos, win-x64, win-x86, win-arm64, linux-x64, linux-arm64,
    macos-arm64, macos-x64.
#>
param(
    [string[]]$Targets = @("all"),
    [string]$OutputDir = "",
    [string]$BuildStamp = "",
    [string]$NcsPath = "",
    [string]$MacOsSdk = "",
    [string]$LinuxSysroot = "",
    [switch]$O0
)

$ErrorActionPreference = "Stop"

$allTargets = @("win-x64", "win-x86", "win-arm64", "linux-x64", "linux-arm64", "macos-arm64", "macos-x64")
$resolvedTargets = [System.Collections.Generic.List[string]]::new()
foreach ($raw in $Targets) {
    foreach ($part in ($raw -split '[,;]')) {
        $t = $part.Trim().ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($t)) { continue }
        switch ($t) {
            "all" {
                foreach ($a in $allTargets) { if (-not $resolvedTargets.Contains($a)) { $resolvedTargets.Add($a) } }
            }
            "windows" {
                foreach ($a in @("win-x64", "win-x86", "win-arm64")) { if (-not $resolvedTargets.Contains($a)) { $resolvedTargets.Add($a) } }
            }
            "linux" {
                foreach ($a in @("linux-x64", "linux-arm64")) { if (-not $resolvedTargets.Contains($a)) { $resolvedTargets.Add($a) } }
            }
            "macos" {
                foreach ($a in @("macos-arm64", "macos-x64")) { if (-not $resolvedTargets.Contains($a)) { $resolvedTargets.Add($a) } }
            }
            { $_ -in $allTargets } {
                if (-not $resolvedTargets.Contains($t)) { $resolvedTargets.Add($t) }
            }
            default {
                throw "Unsupported target '$part'. Supported targets: all, windows, linux, macos, $($allTargets -join ', ')."
            }
        }
    }
}
if ($resolvedTargets.Count -eq 0) {
    throw "At least one target must be specified."
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$parentDir = Split-Path -Parent $repoRoot
$srcRoot = Join-Path $scriptDir "src"
$pubRoot = if (-not [string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir } else { Join-Path $scriptDir "publish\embed" }

if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
    $now = (Get-Date).ToUniversalTime()
    $BuildStamp = "$($now.Year).$($now.Month).$($now.Day).$([int]$now.ToString('HHmm'))"
}

$embedProj = [xml](Get-Content (Join-Path $srcRoot "WebLingo.Embed\WebLingo.Embed.csproj"))
$productVersion = @($embedProj.Project.PropertyGroup | ForEach-Object { $_.PackageVersion } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($productVersion)) {
    $props = [xml](Get-Content (Join-Path $scriptDir "Directory.Build.props"))
    $productVersion = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
}
if ([string]::IsNullOrWhiteSpace($productVersion)) { $productVersion = "0.26" }

$commit = ""
try {
    $rev = (git -C $repoRoot rev-parse --short=7 HEAD 2>$null)
    if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($rev)) { $commit = $rev.Trim() }
} catch { }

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

function Resolve-NcsForPlatform([string]$targetPlatform) {
    if (-not [string]::IsNullOrWhiteSpace($NcsPath)) {
        if (-not (Test-Path $NcsPath)) { throw "ncs.exe not found at -NcsPath: $NcsPath" }
        return $NcsPath
    }
    if (-not [string]::IsNullOrWhiteSpace($env:NCS_EXE)) {
        if (-not (Test-Path $env:NCS_EXE)) { throw "ncs.exe not found at NCS_EXE: $($env:NCS_EXE)" }
        return $env:NCS_EXE
    }
    $candidates = [System.Collections.Generic.List[string]]::new()
    $fromPath = Get-Command "ncs.exe" -ErrorAction SilentlyContinue
    if ($null -ne $fromPath) { $candidates.Add($fromPath.Source) }
    $candidates.Add((Join-Path $parentDir "DevTools\artifacts\ncp-dist\bin\ncs.exe"))
    $candidates.Add((Join-Path $parentDir "DevTools\src\frontends\csharp\NativeCSharp.Compiler\bin\Release\net10.0\ncs.exe"))
    $fallback = ""
    foreach ($cand in $candidates) {
        if (-not (Test-Path $cand)) { continue }
        if ([string]::IsNullOrWhiteSpace($fallback)) { $fallback = $cand }
        if (Test-NcsSupportsPlatform $cand $targetPlatform) { return $cand }
    }
    if ([string]::IsNullOrWhiteSpace($fallback)) {
        throw "ncs.exe not found. Install ncs on PATH, set NCS_EXE, or pass -NcsPath."
    }
    return $fallback
}

if ([string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_CORE)) {
    $siblingCore = Join-Path $parentDir "DevTools\runtime\NativeCore"
    if (Test-Path $siblingCore) {
        $env:NATIVE_COMPILER_CORE = $siblingCore
    }
}

function Write-WebLingoSources([string]$projectDir, [string]$namespaceName, [string]$wlgPattern, [string]$outFile) {
    $files = Get-ChildItem -Path (Join-Path $projectDir $wlgPattern) -File | Sort-Object Name
    $sb = [System.Text.StringBuilder]::new()
    [void]$sb.Append("// <auto-generated/>`n")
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

$embedProjects = @(
    "WebLingo.Core",
    "WebLingo.Language",
    "WebLingo.Bytecode",
    "WebLingo.Compiler",
    "WebLingo.Runtime",
    "WebLingo.VM",
    "WebLingo.Platform.Abstractions",
    "WebLingo.StdLib",
    "WebLingo.StdLib.Console",
    "WebLingo.StdLib.Math",
    "WebLingo.StdLib.Path",
    "WebLingo.StdLib.Csv",
    "WebLingo.StdLib.Random",
    "WebLingo.StdLib.Url",
    "WebLingo.StdLib.Compression",
    "WebLingo.StdLib.Crypto",
    "WebLingo.StdLib.Tasks",
    "WebLingo.Embed"
)

$platformDotNetFiles = @(
    "DotNetBlockingPool.cs",
    "DotNetClock.cs",
    "DotNetCrypto.cs",
    "DotNetFileSystem.cs",
    "DotNetTimeZone.cs"
)

$genRoot = Join-Path $scriptDir "obj\embed-gen"
New-Item -ItemType Directory -Force -Path $genRoot, $pubRoot | Out-Null

$globalUsingsFile = Join-Path $genRoot "GlobalUsings.g.cs"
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

$buildInfoFile = Join-Path $genRoot "MaxLingoBuildInfo.g.cs"
$buildInfoContent = @"
// <auto-generated/>
namespace WebLingo.Embed;

internal static class MaxLingoBuildInfo
{
    public const string ProductVersion = "$productVersion";
    public const string BuildStamp = "$BuildStamp";
    public const string Commit = "$commit";
}
"@
if (-not (Test-Path $buildInfoFile) -or (Get-Content -Raw $buildInfoFile) -ne $buildInfoContent) {
    [System.IO.File]::WriteAllText($buildInfoFile, $buildInfoContent, [System.Text.UTF8Encoding]::new($false))
}

$compilerSourcesGen = Join-Path $genRoot "WebLingo.Compiler.Sources.g.cs"
Write-WebLingoSources (Join-Path $srcRoot "WebLingo.Compiler") "WebLingo.Compiler" "Builtins\*.wlg" $compilerSourcesGen
$consoleSourcesGen = Join-Path $genRoot "WebLingo.StdLib.Console.Sources.g.cs"
Write-WebLingoSources (Join-Path $srcRoot "WebLingo.StdLib.Console") "WebLingo.StdLib.Console" "Console.wlg" $consoleSourcesGen

$allSources = [System.Collections.Generic.List[string]]::new()
$allSources.Add($globalUsingsFile)
$allSources.Add($buildInfoFile)
$allSources.Add($compilerSourcesGen)
$allSources.Add($consoleSourcesGen)
foreach ($f in $platformDotNetFiles) {
    $allSources.Add((Join-Path (Join-Path $srcRoot "WebLingo.Platform.DotNet") $f))
}
foreach ($s in (Get-ProjectSources $embedProjects @("NativeModuleEntry.cs"))) {
    $allSources.Add($s)
}

$optFlag = if ($O0) { "-O0" } else { "-O2" }
$outputs = [System.Collections.Generic.List[object]]::new()

foreach ($rid in $resolvedTargets) {
    $ncsExe = Resolve-NcsForPlatform $rid
    $isWindowsTarget = ($rid -like "win-*")
    $isMacTarget = ($rid -like "macos-*")
    $isLinuxTarget = ($rid -like "linux-*")

    $libName = if ($isWindowsTarget) { "maxlingo.dll" } elseif ($isMacTarget) { "libmaxlingo.dylib" } else { "libmaxlingo.so" }
    $ridOut = Join-Path $pubRoot $rid
    $ridObj = Join-Path $scriptDir "obj\embed-$rid"
    New-Item -ItemType Directory -Force -Path $ridOut, $ridObj | Out-Null
    $outLib = Join-Path $ridOut $libName

    $argsList = [System.Collections.Generic.List[string]]::new()
    $argsList.Add($optFlag)
    $argsList.Add("--platform"); $argsList.Add($rid)
    $argsList.Add("--target"); $argsList.Add("dll")
    $argsList.Add("--nullable"); $argsList.Add("enable")
    $argsList.Add("-d"); $argsList.Add("NATIVE_CSHARP")

    if ($isMacTarget) {
        if ([string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_LLVM)) {
            $ncsRoot = Split-Path -Parent (Split-Path -Parent $ncsExe)
            $localLd64 = Join-Path $ncsRoot "toolchains\LLVM-23.1.4\bin\ld64.lld.exe"
            if (-not (Test-Path $localLd64)) {
                $siblingLlvm = Join-Path $parentDir "DevTools\toolchains\LLVM-23.1.4"
                if (Test-Path (Join-Path $siblingLlvm "bin\ld64.lld.exe")) {
                    $env:NATIVE_COMPILER_LLVM = $siblingLlvm
                }
            }
        }
        $sdk = $MacOsSdk
        if ([string]::IsNullOrWhiteSpace($sdk) -and [string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_MACOS_SDK)) {
            $siblingSdk = Join-Path $parentDir "DevTools\toolchains\MacOSX.sdk"
            if (Test-Path $siblingSdk) { $sdk = $siblingSdk }
        }
        if (-not [string]::IsNullOrWhiteSpace($sdk)) {
            $argsList.Add("--macos-sdk"); $argsList.Add($sdk)
        }
    }
    if ($isLinuxTarget) {
        $linuxArch = if ($rid -eq "linux-arm64") { "arm64" } else { "x64" }
        $sysroot = $LinuxSysroot
        if ([string]::IsNullOrWhiteSpace($sysroot) -and [string]::IsNullOrWhiteSpace($env:NATIVE_COMPILER_LINUX_SYSROOT)) {
            $siblingSysroot = Join-Path $parentDir "DevTools\toolchains\linux-sysroot-$linuxArch"
            if (Test-Path $siblingSysroot) { $sysroot = $siblingSysroot }
        }
        if (-not [string]::IsNullOrWhiteSpace($sysroot)) {
            $argsList.Add("--linux-sysroot"); $argsList.Add($sysroot)
        }
    }

    $argsList.Add("-o"); $argsList.Add($outLib)
    foreach ($s in $allSources) { $argsList.Add($s) }

    $rsp = Join-Path $ridObj "maxlingo.rsp"
    [System.IO.File]::WriteAllLines($rsp, $argsList.ToArray(), [System.Text.UTF8Encoding]::new($false))
    Write-Host "=== Building $libName ($rid, BuildStamp=$BuildStamp) via $ncsExe ==="
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    & $ncsExe "@$rsp"
    if ($LASTEXITCODE -ne 0) {
        throw "ncs failed for MaxLingo ($rid) with exit code $LASTEXITCODE."
    }
    if (-not (Test-Path $outLib)) { throw "Expected native library not found: $outLib" }
    Write-Host ("    done in {0:N1}s -> {1} ({2:N2} MB)" -f $sw.Elapsed.TotalSeconds, $outLib, ((Get-Item $outLib).Length / 1MB))
    $outputs.Add([pscustomobject]@{ Target = $rid; Path = $outLib; SizeMB = [Math]::Round((Get-Item $outLib).Length / 1MB, 2) })
}

$headerSrc = Join-Path $repoRoot "Bindings\C\maxlingo.h"
$delphiSrc = Join-Path $repoRoot "Bindings\Delphi\MaxLingo.pas"
if (Test-Path $headerSrc) { Copy-Item $headerSrc -Destination (Join-Path $pubRoot "maxlingo.h") -Force }
if (Test-Path $delphiSrc) { Copy-Item $delphiSrc -Destination (Join-Path $pubRoot "MaxLingo.pas") -Force }

Write-Host ""
Write-Host "=== Built native MaxLingo embedding libraries (ncs --target dll) ==="
foreach ($o in $outputs) {
    Write-Host ("  {0,-12} {1} ({2} MB)" -f $o.Target, $o.Path, $o.SizeMB)
}
Write-Host ("  C header     {0}" -f (Join-Path $pubRoot "maxlingo.h"))
Write-Host ("  Delphi       {0}" -f (Join-Path $pubRoot "MaxLingo.pas"))

# Packages WebLingo.Native as a self-contained Windows x64 zip and verifies the extracted binaries outside the repository.
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File WebLingo\package-native.ps1 [-SkipBuild] [-RebuildCore] [-OutputDir <dir>] [-Version <ver>] [-SkipVerify]
param(
    [switch]$SkipBuild,
    [switch]$RebuildCore,
    [string]$NcsPath = "",
    [string]$OutputDir = "",
    [string]$Version = "",
    [switch]$SkipVerify
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$pubDir = Join-Path $scriptDir "publish\native"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $props = [xml](Get-Content (Join-Path $scriptDir "Directory.Build.props"))
    $Version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
    if ([string]::IsNullOrWhiteSpace($Version)) {
        throw "Could not determine <Version> from WebLingo\Directory.Build.props."
    }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $scriptDir "publish"
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path

if (-not $SkipBuild) {
    $buildScript = Join-Path $scriptDir "build-native.ps1"
    $buildArgs = @{}
    if ($RebuildCore) { $buildArgs["RebuildCore"] = $true }
    if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $buildArgs["NcsPath"] = $NcsPath }
    & $buildScript @buildArgs
    if ($LASTEXITCODE -ne 0) {
        throw "build-native.ps1 failed with exit code $LASTEXITCODE."
    }
}

$requiredNativeFiles = @(
    "weblingo.exe",
    "weblingow.exe",
    "wasp.exe",
    "WebLingo.Engine.dll",
    "NativeCore.dll",
    "e_sqlite3.dll",
    "std\compression.dll",
    "std\console.dll",
    "std\crypto.dll",
    "std\csv.dll",
    "std\db.dll",
    "std\env.dll",
    "std\fs.dll",
    "std\http.dll",
    "std\log.dll",
    "std\mail.dll",
    "std\math.dll",
    "std\net.dll",
    "std\path.dll",
    "std\process.dll",
    "std\random.dll",
    "std\shared.dll",
    "std\system.dll",
    "std\tasks.dll",
    "std\test-support.dll",
    "std\url.dll",
    "std\workers.dll",
    "windows\com.dll"
)

foreach ($rel in $requiredNativeFiles) {
    $full = Join-Path $pubDir $rel
    if (-not (Test-Path $full)) {
        throw "Required native file not found: $full (run WebLingo\build-native.ps1 first)."
    }
}

$requiredDocs = @("LICENSE", "THIRD_PARTY_NOTICES.md")
foreach ($doc in $requiredDocs) {
    $full = Join-Path $repoRoot $doc
    if (-not (Test-Path $full)) {
        throw "Required distribution notice file not found: $full"
    }
}

$zipName = "WebLingo.Native-$Version-win-x64.zip"
$zipPath = Join-Path $OutputDir $zipName
$tempBase = Join-Path ([IO.Path]::GetTempPath()) ("weblingo-native-pkg-" + [Guid]::NewGuid().ToString("N"))
$stageDir = Join-Path $tempBase "stage"
$verifyDir = Join-Path $tempBase "verify"
$workDir = Join-Path $tempBase "work"

function Invoke-Smoke([string]$exe, [string]$arguments, [string]$cwd) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $psi.Arguments = $arguments
    $psi.WorkingDirectory = $cwd
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $stdout = $p.StandardOutput.ReadToEnd()
    $stderr = $p.StandardError.ReadToEnd()
    if (-not $p.WaitForExit(30000)) {
        try { $p.Kill() } catch { }
        throw "Smoke check timed out: $exe $arguments"
    }
    return [pscustomobject]@{
        ExitCode = $p.ExitCode
        StdOut   = $stdout
        StdErr   = $stderr
    }
}

try {
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    foreach ($rel in $requiredNativeFiles) {
        $dst = Join-Path $stageDir $rel
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath (Join-Path $pubDir $rel) -Destination $dst
    }
    foreach ($doc in $requiredDocs) {
        Copy-Item -LiteralPath (Join-Path $repoRoot $doc) -Destination (Join-Path $stageDir $doc)
    }

    if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
    $archive = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -Path $stageDir -File -Recurse | Sort-Object FullName)) {
            $entry = $file.FullName.Substring($stageDir.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $file.FullName,
                $entry,
                [IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }

    $sizeMb = (Get-Item $zipPath).Length / 1MB
    Write-Host ("Packaged {0} ({1:N2} MB, {2} files)" -f $zipPath, $sizeMb, ($requiredNativeFiles.Count + $requiredDocs.Count))

    if (-not $SkipVerify) {
        Write-Host "==> Verifying extracted package outside repository..."
        New-Item -ItemType Directory -Force -Path $verifyDir, $workDir | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $verifyDir)

        $extWebLingo = Join-Path $verifyDir "weblingo.exe"
        $extWebLingoW = Join-Path $verifyDir "weblingow.exe"
        $extWasp = Join-Path $verifyDir "wasp.exe"

        # 1. weblingo --version
        $r = Invoke-Smoke $extWebLingo "--version" $workDir
        if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WebLingo $Version", [StringComparison]::Ordinal)) {
            throw "weblingo --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        # 2. weblingo run (std:console + std:crypto + std:db SQLite :memory:)
        $smokeWlg = Join-Path $workDir "smoke.wlg"
        [System.IO.File]::WriteAllText($smokeWlg, @"
import { writeLn } from "std:console";
import crypto from "std:crypto";
import { Database } from "std:db";

var digest = crypto.sha256("abc").toHex();
using (var db = await Database.open("sqlite::memory:")) {
  await db.execute("CREATE TABLE t (v TEXT)");
  await db.execute("INSERT INTO t (v) VALUES (@v)", { v: "ok" });
  var rows = await db.query("SELECT v FROM t");
  writeLn("db=" + rows[0]["v"] + " sha=" + digest.slice(0, 8));
}
"@, [System.Text.UTF8Encoding]::new($false))
        $r = Invoke-Smoke $extWebLingo "run `"$smokeWlg`"" $workDir
        if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne "db=ok sha=ba7816bf") {
            throw "weblingo run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        # 3. weblingow run (std:fs)
        $windowedWlg = Join-Path $workDir "windowed.wlg"
        $windowedOut = Join-Path $workDir "windowed.txt"
        [System.IO.File]::WriteAllText($windowedWlg, @"
import fs from "std:fs";
fs.writeText("windowed.txt", "pkg-windowed-ok");
"@, [System.Text.UTF8Encoding]::new($false))
        $r = Invoke-Smoke $extWebLingoW "run `"$windowedWlg`"" $workDir
        if ($r.ExitCode -ne 0 -or -not (Test-Path $windowedOut) -or (Get-Content -Raw $windowedOut) -ne "pkg-windowed-ok") {
            throw "weblingow run smoke failed (exit $($r.ExitCode)): err='$($r.StdErr)'"
        }

        # 4. wasp --version
        $r = Invoke-Smoke $extWasp "--version" $workDir
        if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WASP $Version", [StringComparison]::Ordinal)) {
            throw "wasp --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        # 5. wasp run (.wasp template)
        $smokeWasp = Join-Path $workDir "hello.wasp"
        [System.IO.File]::WriteAllText($smokeWasp, "<% param who = `"world`"; %><p>Hello, <%= who %>!</p>", [System.Text.UTF8Encoding]::new($false))
        $r = Invoke-Smoke $extWasp "run `"$smokeWasp`" who=Native" $workDir
        if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne "<p>Hello, Native!</p>") {
            throw "wasp run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        Write-Host "    verified: weblingo (--version, console+crypto+sqlite), weblingow (fs), wasp (--version, template run)"
    }
}
finally {
    if (Test-Path $tempBase) {
        try { Remove-Item -Recurse -Force $tempBase } catch { }
    }
}

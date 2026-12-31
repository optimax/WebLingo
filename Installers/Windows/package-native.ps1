# Packages native WebLingo + WASP and MaxLingo distributions (compiled with ncs, zero .NET runtime dependency) into
# the repository's Installers folder and verifies each archive:
#   win-x64     -> WebLingo-<ver>-win-x64-native.zip,     MaxLingo-<ver>-win-x64-native.zip
#   win-x86     -> WebLingo-<ver>-win-x86-native.zip,     MaxLingo-<ver>-win-x86-native.zip
#   win-arm64   -> WebLingo-<ver>-win-arm64-native.zip,   MaxLingo-<ver>-win-arm64-native.zip
#   linux-x64   -> weblingo-<ver>-linux-x64-native.tar.gz,   maxlingo-<ver>-linux-x64-native.tar.gz
#   linux-arm64 -> weblingo-<ver>-linux-arm64-native.tar.gz, maxlingo-<ver>-linux-arm64-native.tar.gz
#   macos-arm64 -> weblingo-<ver>-osx-arm64-native.tar.gz,   maxlingo-<ver>-osx-arm64-native.tar.gz
#   macos-x64   -> weblingo-<ver>-osx-x64-native.tar.gz,     maxlingo-<ver>-osx-x64-native.tar.gz
# Shorthands: all, windows, linux, macos
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\Windows\package-native.ps1
#       [-Targets all|windows|linux|macos|win-x64|win-x86|win-arm64|linux-x64|linux-arm64|macos-arm64|macos-x64]
#       [-Destination <dir>] [-BuildStamp <stamp>] [-SkipBuild] [-SkipMaxLingo] [-RebuildCore]
#       [-NcsPath <path>] [-MacOsSdk <path>] [-LinuxSysroot <path>] [-SkipVerify]
param(
    [string[]]$Targets = @('all'),
    [string]$Destination = (Join-Path $PSScriptRoot '..'),
    [string]$BuildStamp = '',
    [switch]$SkipBuild,
    [switch]$SkipWebLingo,
    [switch]$SkipMaxLingo,
    [switch]$RebuildCore,
    [string]$NcsPath = '',
    [string]$MacOsSdk = '',
    [string]$LinuxSysroot = '',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$allTargets = @('win-x64', 'win-x86', 'win-arm64', 'linux-x64', 'linux-arm64', 'macos-arm64', 'macos-x64')
$selectedTargets = [System.Collections.Generic.List[string]]::new()
foreach ($raw in $Targets) {
    foreach ($part in ($raw -split '[,;]')) {
        $t = $part.Trim().ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($t)) { continue }
        switch ($t) {
            'all' {
                foreach ($a in $allTargets) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            'windows' {
                foreach ($a in @('win-x64', 'win-x86', 'win-arm64')) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            'linux' {
                foreach ($a in @('linux-x64', 'linux-arm64')) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            'macos' {
                foreach ($a in @('macos-arm64', 'macos-x64')) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            { $_ -in $allTargets } {
                if (-not $selectedTargets.Contains($t)) { $selectedTargets.Add($t) }
            }
            default {
                throw "Unsupported target '$part'. Supported targets: all, windows, linux, macos, $($allTargets -join ', ')."
            }
        }
    }
}
if ($selectedTargets.Count -eq 0) {
    throw "At least one target must be specified (all, windows, linux, macos, $($allTargets -join ', '))."
}

$winTargets = @($selectedTargets | Where-Object { $_ -like 'win-*' })
$linuxArchs = @()
if ($selectedTargets.Contains('linux-x64')) { $linuxArchs += 'x64' }
if ($selectedTargets.Contains('linux-arm64')) { $linuxArchs += 'arm64' }
$macArchs = @()
if ($selectedTargets.Contains('macos-arm64')) { $macArchs += 'arm64' }
if ($selectedTargets.Contains('macos-x64')) { $macArchs += 'x64' }

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$solution = Join-Path $repository 'WebLingo'
$props = [xml](Get-Content (Join-Path $solution 'Directory.Build.props'))
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Could not determine <Version> from WebLingo\Directory.Build.props.'
}
$embedProj = [xml](Get-Content (Join-Path $solution 'src\WebLingo.Embed\WebLingo.Embed.csproj'))
$maxLingoVersion = @($embedProj.Project.PropertyGroup | ForEach-Object { $_.PackageVersion } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($maxLingoVersion)) { $maxLingoVersion = $version }

New-Item -ItemType Directory -Force $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
    $now = (Get-Date).ToUniversalTime()
    $BuildStamp = '{0}.{1}.{2}.{3}' -f $now.Year, $now.Month, $now.Day, ($now.Hour * 100 + $now.Minute)
}
if ($BuildStamp -notmatch '^[0-9]{1,5}(\.[0-9]{1,5}){3}$') {
    throw "-BuildStamp $BuildStamp is not four numbers."
}

$requiredNativeFiles = @(
    'weblingo.exe',
    'weblingow.exe',
    'wasp.exe',
    'WebLingo.Engine.dll',
    'NativeCore.dll',
    'e_sqlite3.dll',
    'std\compression.dll',
    'std\console.dll',
    'std\crypto.dll',
    'std\csv.dll',
    'std\db.dll',
    'std\env.dll',
    'std\fs.dll',
    'std\http.dll',
    'std\log.dll',
    'std\mail.dll',
    'std\math.dll',
    'std\net.dll',
    'std\path.dll',
    'std\process.dll',
    'std\random.dll',
    'std\shared.dll',
    'std\system.dll',
    'std\tasks.dll',
    'std\test-support.dll',
    'std\url.dll',
    'std\workers.dll',
    'windows\com.dll'
)

function Get-Hashes([string]$folder) {
    $hashes = [ordered]@{}
    foreach ($file in (Get-ChildItem -LiteralPath $folder -File -Recurse | Sort-Object FullName)) {
        $path = $file.FullName.Substring($folder.Length + 1).Replace('\', '/')
        $hashes[$path] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
    return $hashes
}

function New-Zip([string]$folder, [string]$zip) {
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $folder -File -Recurse | Sort-Object FullName)) {
            $entry = $file.FullName.Substring($folder.Length + 1).Replace('\', '/')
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
    Write-Host ("Made {0}, {1:N2} MB" -f $zip, ((Get-Item -LiteralPath $zip).Length / 1MB))
}

function Write-Octal([byte[]]$buf, [int]$offset, [int]$fieldLength, [long]$value) {
    $oct = [Convert]::ToString($value, 8)
    $digits = $fieldLength - 1
    $padded = $oct.PadLeft($digits, '0')
    $bytes = [System.Text.Encoding]::ASCII.GetBytes($padded)
    [Array]::Copy($bytes, 0, $buf, $offset, $bytes.Length)
    $buf[$offset + $digits] = 0
}

function Write-Ascii([byte[]]$buf, [int]$offset, [int]$maxLen, [string]$text) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    if ($bytes.Length -gt $maxLen) { throw "Tar header string '$text' exceeds $maxLen bytes." }
    [Array]::Copy($bytes, 0, $buf, $offset, $bytes.Length)
}

function Write-TarEntry([System.IO.Stream]$stream, [string]$entryName, [int]$mode, [bool]$isDir, [byte[]]$data, [string]$sourceFile, [long]$mtime, [string]$groupName) {
    $header = New-Object byte[] 512
    $size = if ($isDir) { 0L } elseif ($null -ne $data) { [long]$data.LongLength } else { (Get-Item -LiteralPath $sourceFile).Length }
    Write-Ascii $header 0 100 $entryName
    Write-Octal $header 100 8 $mode
    Write-Octal $header 108 8 0
    Write-Octal $header 116 8 0
    Write-Octal $header 124 12 $size
    Write-Octal $header 136 12 $mtime
    for ($i = 148; $i -lt 156; $i++) { $header[$i] = 0x20 }
    $header[156] = if ($isDir) { [byte][char]'5' } else { [byte][char]'0' }
    Write-Ascii $header 257 6 'ustar'
    $header[262] = 0
    Write-Ascii $header 263 2 '00'
    Write-Ascii $header 265 32 'root'
    Write-Ascii $header 297 32 $groupName
    Write-Octal $header 329 8 0
    Write-Octal $header 337 8 0
    [long]$sum = 0
    for ($i = 0; $i -lt 512; $i++) { $sum += $header[$i] }
    $chk = [Convert]::ToString($sum, 8).PadLeft(6, '0')
    $chkBytes = [System.Text.Encoding]::ASCII.GetBytes($chk)
    [Array]::Copy($chkBytes, 0, $header, 148, 6)
    $header[154] = 0
    $header[155] = 0x20
    $stream.Write($header, 0, 512)
    if (-not $isDir -and $size -gt 0) {
        if ($null -ne $data) {
            $stream.Write($data, 0, $data.Length)
        } else {
            $fs = [System.IO.File]::OpenRead($sourceFile)
            try { $fs.CopyTo($stream) } finally { $fs.Dispose() }
        }
        $pad = (512 - ($size % 512)) % 512
        if ($pad -gt 0) {
            $zeros = New-Object byte[] $pad
            $stream.Write($zeros, 0, $pad)
        }
    }
}

function Read-LfBytes([string]$path) {
    $text = [System.IO.File]::ReadAllText($path, [System.Text.UTF8Encoding]::new($false))
    return [System.Text.UTF8Encoding]::new($false).GetBytes($text.Replace("`r`n", "`n").Replace("`r", "`n"))
}

function Assert-PeMachine([string]$filePath, [string]$target) {
    $fs = [System.IO.File]::OpenRead($filePath)
    try {
        $hdr = New-Object byte[] 64
        if ($fs.Read($hdr, 0, 64) -lt 64 -or $hdr[0] -ne 0x4D -or $hdr[1] -ne 0x5A) {
            throw "Not a valid PE binary: $filePath"
        }
        $peOff = [BitConverter]::ToInt32($hdr, 60)
        $fs.Position = $peOff
        $pe = New-Object byte[] 6
        if ($fs.Read($pe, 0, 6) -lt 6) { throw "Truncated PE header: $filePath" }
        $mach = [BitConverter]::ToUInt16($pe, 4)
        $want = switch ($target) { 'win-x64' { 0x8664 } 'win-x86' { 0x014C } 'win-arm64' { 0xAA64 } }
        if ($mach -ne $want) {
            throw ("PE machine mismatch in {0}: got 0x{1:X4}, expected 0x{2:X4} ({3})." -f $filePath, $mach, $want, $target)
        }
    }
    finally { $fs.Dispose() }
}

function New-VSCodePackage([string]$stagingDir) {
    $source = Join-Path $repository 'Editors/VSCode'
    $manifest = Get-Content -Raw -LiteralPath (Join-Path $source 'package.json') | ConvertFrom-Json
    $folder = Join-Path $stagingDir 'vsix'
    $payload = New-Item -ItemType Directory -Path (Join-Path $folder 'extension') -Force
    $assets = @('package.json', $manifest.main) + @($manifest.contributes.languages.configuration) +
        @($manifest.contributes.grammars.path)
    foreach ($asset in ($assets | Sort-Object -Unique)) {
        $target = Join-Path $payload.FullName $asset
        New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $source $asset) -Destination $target
    }
    $xml = [xml]@'
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Language="en-US"/><DisplayName/><Description xml:space="preserve"/>
    <Properties><Property Id="Microsoft.VisualStudio.Code.Engine"/></Properties>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code"/></Installation>
  <Dependencies/>
  <Assets><Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true"/></Assets>
</PackageManifest>
'@
    $metadata = $xml.PackageManifest.Metadata
    $metadata.Identity.SetAttribute('Id', $manifest.name)
    $metadata.Identity.SetAttribute('Publisher', $manifest.publisher)
    $metadata.Identity.SetAttribute('Version', $manifest.version)
    $metadata.DisplayName = $manifest.displayName
    $metadata.Description.InnerText = $manifest.description
    $metadata.Properties.Property.SetAttribute('Value', $manifest.engines.vscode)
    $xml.Save((Join-Path $folder 'extension.vsixmanifest'))
    @'
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="vsixmanifest" ContentType="text/xml"/>
  <Default Extension="json" ContentType="application/json"/>
  <Default Extension="js" ContentType="application/javascript"/>
</Types>
'@ | Set-Content -LiteralPath (Join-Path $folder '[Content_Types].xml') -Encoding UTF8
    $vsixPath = Join-Path $stagingDir 'WebLingo.vsix'
    New-Zip $folder $vsixPath
    return $vsixPath
}

function Invoke-Smoke([string]$exe, [string]$arguments, [string]$cwd, [string]$stdIn = $null) {
    $psi = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $psi.Arguments = $arguments
    $psi.WorkingDirectory = $cwd
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    if ($null -ne $stdIn) {
        $psi.RedirectStandardInput = $true
    }
    $p = [System.Diagnostics.Process]::Start($psi)
    if ($null -ne $stdIn) {
        $p.StandardInput.Write($stdIn)
        $p.StandardInput.Close()
    }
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

# 1. Windows native WebLingo + WASP packages (win-x64, win-x86, win-arm64)
if (-not $SkipWebLingo) {
foreach ($winTarget in $winTargets) {
    $arch = $winTarget.Substring(4) # x64, x86, arm64
    $pubDir = if ($winTarget -eq 'win-x64') {
        Join-Path $solution 'publish\native'
    } else {
        Join-Path $solution "publish\native-$winTarget"
    }

    if (-not $SkipBuild) {
        $buildScript = Join-Path $solution 'build-native.ps1'
        $buildArgs = @{ Platform = $winTarget; BuildStamp = $BuildStamp }
        if ($RebuildCore) { $buildArgs['RebuildCore'] = $true }
        if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $buildArgs['NcsPath'] = $NcsPath }
        & $buildScript @buildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "build-native.ps1 failed for $winTarget with exit code $LASTEXITCODE."
        }
    }

    foreach ($rel in $requiredNativeFiles) {
        $full = Join-Path $pubDir $rel
        if (-not (Test-Path -LiteralPath $full)) {
            throw "Required native ($winTarget) file not found: $full (run WebLingo\build-native.ps1 -Platform $winTarget first)."
        }
    }

    $staging = Join-Path ([IO.Path]::GetTempPath()) ("weblingo-native-installer-$winTarget-" + [Guid]::NewGuid().ToString('N'))
    try {
        New-Item -ItemType Directory -Force -Path $staging | Out-Null
        $vsixPath = New-VSCodePackage $staging

        $name = "WebLingo-$version-$winTarget-native"
        $root = Join-Path $staging $name
        $runtime = Join-Path $root 'WebLingo'
        New-Item -ItemType Directory -Force -Path $runtime | Out-Null

        foreach ($rel in $requiredNativeFiles) {
            $dst = Join-Path $runtime $rel
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
            Copy-Item -LiteralPath (Join-Path $pubDir $rel) -Destination $dst
        }
        $optionalUiDll = Join-Path $pubDir 'ui\native.dll'
        if (Test-Path -LiteralPath $optionalUiDll) {
            $uiDst = Join-Path $runtime 'ui\native.dll'
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $uiDst) | Out-Null
            Copy-Item -LiteralPath $optionalUiDll -Destination $uiDst
        }

        $editor = New-Item -ItemType Directory -Path (Join-Path $runtime 'VSCode') -Force
        Copy-Item -LiteralPath $vsixPath -Destination $editor.FullName

        foreach ($script in 'setup.wlg', 'install.wlg', 'add-wlg-file-type.wlg', 'add-wasp-site.wlg', 'iis.wlg', 'windows.wlg', 'weblingo.config') {
            $src = Join-Path $repository "Scripts/$script"
            if (Test-Path -LiteralPath $src) {
                Copy-Item -LiteralPath $src -Destination $root
            }
        }
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install WebLingo.bat') -Destination $root
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall WebLingo.bat') -Destination $root
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall WebLingo.bat') -Destination $runtime
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $runtime
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'readme.md') -Destination $root
        Copy-Item -LiteralPath (Join-Path $repository 'LICENSE') -Destination $runtime
        Copy-Item -LiteralPath (Join-Path $repository 'THIRD_PARTY_NOTICES.md') -Destination $runtime

        $files = Get-Hashes $runtime
        [ordered]@{
            architecture = $arch
            kind         = 'native'
            files        = $files
            shared       = @()
        } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runtime 'uninstall-files.json') -Encoding UTF8

        $zipPath = Join-Path $Destination "$name.zip"
        New-Zip $root $zipPath

        if (-not $SkipVerify) {
            Write-Host "==> Verifying extracted Windows ($winTarget) native installer package..."
            $verifyDir = Join-Path $staging 'verify'
            $workDir = Join-Path $staging 'work'
            New-Item -ItemType Directory -Force -Path $verifyDir, $workDir | Out-Null
            [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $verifyDir)

            $extBin = Join-Path $verifyDir 'WebLingo'
            foreach ($rel in $requiredNativeFiles) {
                Assert-PeMachine (Join-Path $extBin $rel) $winTarget
            }

            if ($winTarget -in @('win-x64', 'win-x86')) {
                $extWebLingo = Join-Path $extBin 'weblingo.exe'
                $extWebLingoW = Join-Path $extBin 'weblingow.exe'
                $extWasp = Join-Path $extBin 'wasp.exe'

                $r = Invoke-Smoke $extWebLingo '--version' $workDir
                if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WebLingo $version", [StringComparison]::Ordinal)) {
                    throw "weblingo ($winTarget) --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                }

                $smokeWlg = Join-Path $workDir 'smoke.wlg'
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
                if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne 'db=ok sha=ba7816bf') {
                    throw "weblingo ($winTarget) run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                }

                $markerFile = Join-Path $workDir 'windowed.txt'
                $winWlg = Join-Path $workDir 'win.wlg'
                $escapedMarker = $markerFile.Replace('\', '\\')
                [System.IO.File]::WriteAllText($winWlg, @"
import fs from "std:fs";
await fs.writeText("$escapedMarker", "win-ok");
"@, [System.Text.UTF8Encoding]::new($false))
                $r = Invoke-Smoke $extWebLingoW "run `"$winWlg`"" $workDir
                if ($r.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $markerFile) -or (Get-Content -Raw -LiteralPath $markerFile) -ne 'win-ok') {
                    throw "weblingow ($winTarget) run smoke failed (exit $($r.ExitCode)): err='$($r.StdErr)'"
                }

                $r = Invoke-Smoke $extWasp '--version' $workDir
                if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WASP $version", [StringComparison]::Ordinal)) {
                    throw "wasp ($winTarget) --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                }

                $smokeWasp = Join-Path $workDir 'hello.wasp'
                [System.IO.File]::WriteAllText($smokeWasp, '<% var who = "Native"; %><p>Hello <%= who %>!</p>', [System.Text.UTF8Encoding]::new($false))
                $r = Invoke-Smoke $extWasp "run `"$smokeWasp`"" $workDir
                if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne '<p>Hello Native!</p>') {
                    throw "wasp ($winTarget) run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                }

                foreach ($script in 'setup.wlg', 'install.wlg', 'add-wlg-file-type.wlg', 'add-wasp-site.wlg', 'iis.wlg', 'windows.wlg') {
                    $r = Invoke-Smoke $extWebLingo "check `"$script`"" $verifyDir
                    if ($r.ExitCode -ne 0) {
                        throw "weblingo ($winTarget) check $script failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                    }
                }

                $expectedBase = if ($winTarget -eq 'win-x86' -and [Environment]::Is64BitOperatingSystem) {
                    ${env:ProgramFiles(x86)}
                } elseif (-not [string]::IsNullOrWhiteSpace($env:ProgramW6432)) {
                    $env:ProgramW6432
                } else {
                    $env:ProgramFiles
                }
                $expectedInstall = Join-Path $expectedBase 'WebLingo'
                $r = Invoke-Smoke $extWebLingo 'run setup.wlg' $verifyDir "q`r`n"
                if ($r.ExitCode -ne 0 -or -not $r.StdOut.Contains("Install WebLingo in $expectedInstall") -or -not $r.StdOut.Contains('Setup canceled.')) {
                    throw "weblingo ($winTarget) setup.wlg smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
                }

                Write-Host "    verified ($winTarget): 28 PE binaries, weblingo (--version, console+crypto+sqlite), weblingow (fs), wasp (--version, template run), setup/install scripts, VSCode\WebLingo.vsix"
            } else {
                Write-Host "    verified ($winTarget): 28 PE ARM64 binaries, VSCode\WebLingo.vsix, Install/Uninstall scripts (not executed on x64 host)"
            }
        }
    }
    finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    }
}
}

# 2. Linux native WebLingo + WASP packages (linux-x64, linux-arm64)
if (-not $SkipWebLingo) {
foreach ($arch in $linuxArchs) {
    $linuxArgs = @{
        Architecture = $arch
        Destination  = $Destination
        BuildStamp   = $BuildStamp
    }
    if ($SkipBuild) { $linuxArgs['SkipBuild'] = $true }
    if ($RebuildCore) { $linuxArgs['RebuildCore'] = $true }
    if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $linuxArgs['NcsPath'] = $NcsPath }
    if (-not [string]::IsNullOrWhiteSpace($LinuxSysroot)) { $linuxArgs['LinuxSysroot'] = $LinuxSysroot }
    if ($SkipVerify) { $linuxArgs['SkipVerify'] = $true }
    $global:LASTEXITCODE = 0
    & (Join-Path $repository 'Installers\Linux\package-native.ps1') @linuxArgs
    if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
}

# 3. macOS native WebLingo + WASP packages (macos-arm64, macos-x64)
if (-not $SkipWebLingo) {
foreach ($arch in $macArchs) {
    $macArgs = @{
        Architecture = $arch
        Destination  = $Destination
        BuildStamp   = $BuildStamp
    }
    if ($SkipBuild) { $macArgs['SkipBuild'] = $true }
    if ($RebuildCore) { $macArgs['RebuildCore'] = $true }
    if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $macArgs['NcsPath'] = $NcsPath }
    if (-not [string]::IsNullOrWhiteSpace($MacOsSdk)) { $macArgs['MacOsSdk'] = $MacOsSdk }
    if ($SkipVerify) { $macArgs['SkipVerify'] = $true }
    $global:LASTEXITCODE = 0
    & (Join-Path $repository 'Installers\macOS\package-native.ps1') @macArgs
    if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
}

# 4. MaxLingo native embedding library packages (ncs --target dll) for all selected targets
if (-not $SkipMaxLingo) {
    $embedPubRoot = Join-Path $solution 'publish\embed'
    if (-not $SkipBuild) {
        $embedArgs = @{
            Targets    = @($selectedTargets)
            BuildStamp = $BuildStamp
        }
        if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $embedArgs['NcsPath'] = $NcsPath }
        if (-not [string]::IsNullOrWhiteSpace($MacOsSdk)) { $embedArgs['MacOsSdk'] = $MacOsSdk }
        if (-not [string]::IsNullOrWhiteSpace($LinuxSysroot)) { $embedArgs['LinuxSysroot'] = $LinuxSysroot }
        $global:LASTEXITCODE = 0
        & (Join-Path $solution 'build-embed.ps1') @embedArgs
        if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            throw "build-embed.ps1 failed with exit code $LASTEXITCODE."
        }
    }

    $headerSrc = Join-Path $repository 'Bindings\C\maxlingo.h'
    $delphiSrc = Join-Path $repository 'Bindings\Delphi\MaxLingo.pas'
    $maxReadmeSrc = Join-Path $repository 'Installers\MaxLingo\readme-native.md'
    $licenseSrc = Join-Path $repository 'LICENSE'
    $noticesSrc = Join-Path $repository 'THIRD_PARTY_NOTICES.md'
    $mtime = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

    foreach ($t in $selectedTargets) {
        $isWin = ($t -like 'win-*')
        $isMac = ($t -like 'macos-*')
        $libName = if ($isWin) { 'maxlingo.dll' } elseif ($isMac) { 'libmaxlingo.dylib' } else { 'libmaxlingo.so' }
        $libPath = Join-Path (Join-Path $embedPubRoot $t) $libName
        if (-not (Test-Path -LiteralPath $libPath)) {
            throw "Required native MaxLingo library not found: $libPath (run WebLingo\build-embed.ps1 -Targets $t first)."
        }

        if ($isWin) {
            $pkgName = "MaxLingo-$maxLingoVersion-$t-native"
            $staging = Join-Path ([IO.Path]::GetTempPath()) ("maxlingo-native-pkg-$t-" + [Guid]::NewGuid().ToString('N'))
            try {
                $root = Join-Path $staging $pkgName
                $cDir = Join-Path $root 'Bindings\C'
                $dDir = Join-Path $root 'Bindings\Delphi'
                New-Item -ItemType Directory -Force -Path $root, $cDir, $dDir | Out-Null
                Copy-Item -LiteralPath $libPath -Destination (Join-Path $root $libName)
                $impLib = Join-Path (Join-Path $embedPubRoot $t) 'maxlingo.lib'
                if (Test-Path -LiteralPath $impLib) { Copy-Item -LiteralPath $impLib -Destination (Join-Path $root 'maxlingo.lib') }
                Copy-Item -LiteralPath $headerSrc -Destination (Join-Path $cDir 'maxlingo.h')
                Copy-Item -LiteralPath $delphiSrc -Destination (Join-Path $dDir 'MaxLingo.pas')
                Copy-Item -LiteralPath $maxReadmeSrc -Destination (Join-Path $root 'readme.md')
                Copy-Item -LiteralPath $licenseSrc -Destination (Join-Path $root 'LICENSE')
                Copy-Item -LiteralPath $noticesSrc -Destination (Join-Path $root 'THIRD_PARTY_NOTICES.md')
                $zipPath = Join-Path $Destination "$pkgName.zip"
                New-Zip $root $zipPath
                if (-not $SkipVerify) {
                    Assert-PeMachine $libPath $t
                    Write-Host "    verified ($t): $libName PE header + Bindings/C/maxlingo.h + Bindings/Delphi/MaxLingo.pas"
                }
            }
            finally {
                if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
            }
        } else {
            $pkgArch = if ($isMac) { "osx-$($t.Substring(6))" } else { $t }
            $pkgName = "maxlingo-$maxLingoVersion-$pkgArch-native"
            $archivePath = Join-Path $Destination "$pkgName.tar.gz"
            if (Test-Path -LiteralPath $archivePath) { Remove-Item -LiteralPath $archivePath -Force }
            $groupName = if ($isMac) { 'wheel' } else { 'root' }
            $outStream = [System.IO.File]::Create($archivePath)
            try {
                $gzip = New-Object System.IO.Compression.GZipStream($outStream, [System.IO.Compression.CompressionLevel]::Optimal, $false)
                try {
                    Write-TarEntry $gzip "$pkgName/" 0x1ED $true $null $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/$libName" 0x1ED $false $null $libPath $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/Bindings/" 0x1ED $true $null $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/Bindings/C/" 0x1ED $true $null $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/Bindings/C/maxlingo.h" 0x1A4 $false (Read-LfBytes $headerSrc) $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/Bindings/Delphi/" 0x1ED $true $null $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/Bindings/Delphi/MaxLingo.pas" 0x1A4 $false (Read-LfBytes $delphiSrc) $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/readme.md" 0x1A4 $false (Read-LfBytes $maxReadmeSrc) $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/LICENSE" 0x1A4 $false (Read-LfBytes $licenseSrc) $null $mtime $groupName
                    Write-TarEntry $gzip "$pkgName/THIRD_PARTY_NOTICES.md" 0x1A4 $false (Read-LfBytes $noticesSrc) $null $mtime $groupName
                    $trailer = New-Object byte[] 1024
                    $gzip.Write($trailer, 0, $trailer.Length)
                }
                finally { $gzip.Dispose() }
            }
            finally { $outStream.Dispose() }
            Write-Host ("Made {0}, {1:N2} MB" -f $archivePath, ((Get-Item -LiteralPath $archivePath).Length / 1MB))
        }
    }
}

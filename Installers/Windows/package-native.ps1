# Packages native WebLingo + WASP distributions (compiled with self-hosted ncs.exe, zero CLR dependency) into the
# repository's Installers folder and verifies each archive:
#   win-x64     -> WebLingo-<version>-win-x64-native.zip
#   macos-arm64 -> weblingo-<version>-osx-arm64-native.tar.gz
#   macos-x64   -> weblingo-<version>-osx-x64-native.tar.gz
#   macos       -> shorthand for macos-arm64,macos-x64
#   all         -> all supported native targets (default)
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\Windows\package-native.ps1
#       [-Targets all|win-x64|macos|macos-arm64|macos-x64] [-Destination <dir>] [-BuildStamp <stamp>]
#       [-SkipBuild] [-RebuildCore] [-NcsPath <path>] [-MacOsSdk <path>] [-SkipVerify]
param(
    [string[]]$Targets = @('all'),
    [string]$Destination = (Join-Path $PSScriptRoot '..'),
    [string]$BuildStamp = '',
    [switch]$SkipBuild,
    [switch]$RebuildCore,
    [string]$NcsPath = '',
    [string]$MacOsSdk = '',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$allTargets = @('win-x64', 'macos-arm64', 'macos-x64')
$selectedTargets = [System.Collections.Generic.List[string]]::new()
foreach ($raw in $Targets) {
    foreach ($part in ($raw -split '[,;]')) {
        $t = $part.Trim().ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($t)) { continue }
        switch ($t) {
            'all' {
                foreach ($a in $allTargets) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            'macos' {
                foreach ($a in @('macos-arm64', 'macos-x64')) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            { $_ -in $allTargets } {
                if (-not $selectedTargets.Contains($t)) { $selectedTargets.Add($t) }
            }
            default {
                throw "Unsupported target '$part'. Supported targets: all, win-x64, macos, macos-arm64, macos-x64."
            }
        }
    }
}
if ($selectedTargets.Count -eq 0) {
    throw 'At least one target must be specified (all, win-x64, macos, macos-arm64, macos-x64).'
}
$buildWinX64 = $selectedTargets.Contains('win-x64')
$macArchs = @()
if ($selectedTargets.Contains('macos-arm64')) { $macArchs += 'arm64' }
if ($selectedTargets.Contains('macos-x64')) { $macArchs += 'x64' }

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$solution = Join-Path $repository 'WebLingo'
$pubDir = Join-Path $solution 'publish\native'
$props = [xml](Get-Content (Join-Path $solution 'Directory.Build.props'))
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Could not determine <Version> from WebLingo\Directory.Build.props.'
}

New-Item -ItemType Directory -Force $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
    $now = Get-Date
    $BuildStamp = '{0}.{1}.{2}.{3}' -f $now.Year, $now.Month, $now.Day, ($now.Hour * 100 + $now.Minute)
}
if ($BuildStamp -notmatch '^[0-9]{1,5}(\.[0-9]{1,5}){3}$') {
    throw "-BuildStamp $BuildStamp is not four numbers."
}

if ($buildWinX64) {
    if (-not $SkipBuild) {
        $buildScript = Join-Path $solution 'build-native.ps1'
        $buildArgs = @{ BuildStamp = $BuildStamp }
        if ($RebuildCore) { $buildArgs['RebuildCore'] = $true }
        if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $buildArgs['NcsPath'] = $NcsPath }
        & $buildScript @buildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "build-native.ps1 failed with exit code $LASTEXITCODE."
        }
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

    foreach ($rel in $requiredNativeFiles) {
        $full = Join-Path $pubDir $rel
        if (-not (Test-Path -LiteralPath $full)) {
            throw "Required native file not found: $full (run WebLingo\build-native.ps1 first)."
        }
    }
}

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

if ($buildWinX64) {
    $staging = Join-Path ([IO.Path]::GetTempPath()) ('weblingo-native-installer-' + [Guid]::NewGuid().ToString('N'))
    try {
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    $vsixPath = New-VSCodePackage $staging

    $name = "WebLingo-$version-win-x64-native"
    $root = Join-Path $staging $name
    $runtime = Join-Path $root 'WebLingo'
    New-Item -ItemType Directory -Force -Path $runtime | Out-Null

    foreach ($rel in $requiredNativeFiles) {
        $dst = Join-Path $runtime $rel
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
        Copy-Item -LiteralPath (Join-Path $pubDir $rel) -Destination $dst
    }

    $editor = New-Item -ItemType Directory -Path (Join-Path $runtime 'VSCode') -Force
    Copy-Item -LiteralPath $vsixPath -Destination $editor.FullName

    foreach ($script in 'setup.wlg', 'install.wlg', 'add-wlg-file-type.wlg', 'add-wasp-site.wlg', 'windows.wlg', 'weblingo.config') {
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
        architecture = 'x64'
        kind = 'native'
        files = $files
        shared = @()
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runtime 'uninstall-files.json') -Encoding UTF8

    $zipPath = Join-Path $Destination "$name.zip"
    New-Zip $root $zipPath

    if (-not $SkipVerify) {
        Write-Host '==> Verifying extracted native installer package outside repository...'
        $verifyDir = Join-Path $staging 'verify'
        $workDir = Join-Path $staging 'work'
        New-Item -ItemType Directory -Force -Path $verifyDir, $workDir | Out-Null
        [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $verifyDir)

        $extBin = Join-Path $verifyDir 'WebLingo'
        $extWebLingo = Join-Path $extBin 'weblingo.exe'
        $extWebLingoW = Join-Path $extBin 'weblingow.exe'
        $extWasp = Join-Path $extBin 'wasp.exe'

        $r = Invoke-Smoke $extWebLingo '--version' $workDir
        if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WebLingo $version", [StringComparison]::Ordinal)) {
            throw "weblingo --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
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
            throw "weblingo run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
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
            throw "weblingow run smoke failed (exit $($r.ExitCode)): err='$($r.StdErr)'"
        }

        $r = Invoke-Smoke $extWasp '--version' $workDir
        if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WASP $version", [StringComparison]::Ordinal)) {
            throw "wasp --version smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        $smokeWasp = Join-Path $workDir 'hello.wasp'
        [System.IO.File]::WriteAllText($smokeWasp, '<% var who = "Native"; %><p>Hello <%= who %>!</p>', [System.Text.UTF8Encoding]::new($false))
        $r = Invoke-Smoke $extWasp "run `"$smokeWasp`"" $workDir
        if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne '<p>Hello Native!</p>') {
            throw "wasp run smoke failed (exit $($r.ExitCode)): out='$($r.StdOut)' err='$($r.StdErr)'"
        }

        Write-Host '    verified: WebLingo\weblingo (--version, console+crypto+sqlite), weblingow (fs), wasp (--version, template run), VSCode\WebLingo.vsix, Install/Uninstall scripts'
    }
}
    finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force }
    }
}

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
    & (Join-Path $repository 'Installers\macOS\package-native.ps1') @macArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

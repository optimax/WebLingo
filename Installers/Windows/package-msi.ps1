# Builds WiX 5.0.2 MSI installers for native WebLingo + WASP (win-x64 and/or win-x86, zero .NET runtime required)
# into the repository's Installers folder and verifies each MSI via non-interactive administrative extract (msiexec /a):
#   win-x64 -> WebLingo-<version>-win-x64-native.msi
#   win-x86 -> WebLingo-<version>-win-x86-native.msi
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\Windows\package-msi.ps1
#       [-Targets all|win-x64|win-x86] [-Destination <dir>] [-BuildStamp <stamp>]
#       [-SkipBuild] [-RebuildCore] [-NcsPath <path>] [-SkipVerify]
param(
    [string[]]$Targets = @('all'),
    [string]$Destination = (Join-Path $PSScriptRoot '..'),
    [string]$BuildStamp = '',
    [switch]$SkipBuild,
    [switch]$RebuildCore,
    [string]$NcsPath = '',
    [switch]$SkipVerify
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$allTargets = @('win-x64', 'win-x86')
$selectedTargets = [System.Collections.Generic.List[string]]::new()
foreach ($raw in $Targets) {
    foreach ($part in ($raw -split '[,;]')) {
        $t = $part.Trim().ToLowerInvariant()
        if ([string]::IsNullOrWhiteSpace($t)) { continue }
        switch ($t) {
            'all' {
                foreach ($a in $allTargets) { if (-not $selectedTargets.Contains($a)) { $selectedTargets.Add($a) } }
            }
            { $_ -in $allTargets } {
                if (-not $selectedTargets.Contains($t)) { $selectedTargets.Add($t) }
            }
            default {
                throw "Unsupported MSI target '$part'. Supported targets: all, win-x64, win-x86."
            }
        }
    }
}
if ($selectedTargets.Count -eq 0) {
    throw 'At least one target must be specified (all, win-x64, win-x86).'
}

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$solution = Join-Path $repository 'WebLingo'
$wixProj = Join-Path $PSScriptRoot 'Msi\WebLingo.Setup.wixproj'
$props = [xml](Get-Content (Join-Path $solution 'Directory.Build.props'))
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Could not determine <Version> from WebLingo\Directory.Build.props.'
}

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

function New-Zip([string]$folder, [string]$zip) {
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in (Get-ChildItem -LiteralPath $folder -File -Recurse | Sort-Object FullName)) {
            $entry = $file.FullName.Substring($folder.Length + 1).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal
            ) | Out-Null
        }
    }
    finally { $archive.Dispose() }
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
    return [pscustomobject]@{ ExitCode = $p.ExitCode; StdOut = $stdout; StdErr = $stderr }
}

foreach ($winTarget in $selectedTargets) {
    $arch = $winTarget.Substring(4) # x64 or x86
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
        $global:LASTEXITCODE = 0
        & $buildScript @buildArgs
        if ($null -ne $LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            throw "build-native.ps1 failed for $winTarget with exit code $LASTEXITCODE."
        }
    }

    foreach ($rel in $requiredNativeFiles) {
        $full = Join-Path $pubDir $rel
        if (-not (Test-Path -LiteralPath $full)) {
            throw "Required native ($winTarget) file not found: $full (run WebLingo\build-native.ps1 -Platform $winTarget first)."
        }
    }

    $staging = Join-Path ([IO.Path]::GetTempPath()) ("weblingo-msi-$winTarget-" + [Guid]::NewGuid().ToString('N'))
    try {
        $payloadDir = Join-Path $staging 'payload'
        New-Item -ItemType Directory -Force -Path $payloadDir | Out-Null

        $stagedNativeFiles = [System.Collections.Generic.List[string]]::new()
        foreach ($rel in $requiredNativeFiles) { $stagedNativeFiles.Add($rel) }
        if (Test-Path -LiteralPath (Join-Path $pubDir 'ui\native.dll')) {
            $stagedNativeFiles.Add('ui\native.dll')
        }
        foreach ($rel in $stagedNativeFiles) {
            $dst = Join-Path $payloadDir $rel
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dst) | Out-Null
            Copy-Item -LiteralPath (Join-Path $pubDir $rel) -Destination $dst
        }
        $peFiles = @($stagedNativeFiles | Where-Object { $_ -like '*.exe' -or $_ -like '*.dll' } | ForEach-Object { Join-Path $payloadDir $_ })
        & (Join-Path $PSScriptRoot 'stamp-version.ps1') -Paths $peFiles -FileVersion $BuildStamp -ProductVersion $version -ProductName 'WebLingo'
        $vsixPath = New-VSCodePackage $staging
        $vsixDir = Join-Path $payloadDir 'VSCode'
        New-Item -ItemType Directory -Force -Path $vsixDir | Out-Null
        Copy-Item -LiteralPath $vsixPath -Destination $vsixDir
        Copy-Item -LiteralPath (Join-Path $repository 'LICENSE') -Destination $payloadDir
        Copy-Item -LiteralPath (Join-Path $repository 'THIRD_PARTY_NOTICES.md') -Destination $payloadDir

        $msiName = "WebLingo-$version-$winTarget-native"
        Write-Host "=== Building WiX 5.0.2 MSI: $msiName.msi ==="
        $global:LASTEXITCODE = 0
        & dotnet build $wixProj -c Release --nologo `
            "-p:InstallerPlatform=$arch" `
            "-p:PayloadDir=$payloadDir" `
            "-p:AppVersion=$version" `
            "-p:BuildNumber=$BuildStamp" `
            "-p:OutputName=$msiName"
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed for $msiName.msi with exit code $LASTEXITCODE."
        }

        $archOutDir = Join-Path $PSScriptRoot "Msi\bin\Release\$arch"
        $builtMsi = Join-Path $archOutDir "en-US\$msiName.msi"
        if (-not (Test-Path -LiteralPath $builtMsi)) {
            $builtMsi = Join-Path $archOutDir "$msiName.msi"
        }
        if (-not (Test-Path -LiteralPath $builtMsi)) {
            throw "Built MSI not found under $archOutDir"
        }
        $destMsi = Join-Path $Destination "$msiName.msi"
        Copy-Item -LiteralPath $builtMsi -Destination $destMsi -Force
        Write-Host ("Made {0}, {1:N2} MB" -f $destMsi, ((Get-Item -LiteralPath $destMsi).Length / 1MB))

        if (-not $SkipVerify) {
            Write-Host "==> Verifying $msiName.msi metadata (File table versions & REINSTALLMODE) and silent extract (msiexec /a /qn)..."
            $wi = New-Object -ComObject WindowsInstaller.Installer
            $db = $wi.OpenDatabase($destMsi, 0)
            try {
                $vProp = $db.OpenView("SELECT Target FROM CustomAction WHERE Source='REINSTALLMODE'")
                $vProp.Execute()
                $rProp = $vProp.Fetch()
                $reinstallMode = if ($null -ne $rProp) { $rProp.StringData(1) } else { '' }
                $vProp.Close()
                if ($reinstallMode -ne 'amus') {
                    throw "MSI $msiName.msi missing SetProperty REINSTALLMODE=amus (got '$reinstallMode')."
                }
                $vFile = $db.OpenView("SELECT FileName, Version FROM File")
                $vFile.Execute()
                $unversionedPe = [System.Collections.Generic.List[string]]::new()
                while ($rFile = $vFile.Fetch()) {
                    $fn = $rFile.StringData(1)
                    $ver = $rFile.StringData(2)
                    if (($fn -match '\.(exe|dll)$') -and [string]::IsNullOrWhiteSpace($ver)) {
                        $unversionedPe.Add($fn)
                    }
                }
                $vFile.Close()
                if ($unversionedPe.Count -gt 0) {
                    throw "MSI $msiName.msi has unversioned PE files in File table: $($unversionedPe -join ', ')"
                }
            }
            finally {
                [void][Runtime.InteropServices.Marshal]::ReleaseComObject($db)
                [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wi)
            }
            $extractDir = Join-Path $staging 'admin-extract'
            $workDir = Join-Path $staging 'work'
            New-Item -ItemType Directory -Force -Path $extractDir, $workDir | Out-Null
            $logPath = Join-Path $staging 'msi-verify.log'
            $proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList "/a `"$destMsi`" /qn TARGETDIR=`"$extractDir`" /l*v `"$logPath`"" -Wait -PassThru -NoNewWindow
            if ($proc.ExitCode -ne 0) {
                throw "msiexec /a verification failed for $destMsi (exit $($proc.ExitCode)); see $logPath"
            }

            $extractedWebLingo = Get-ChildItem -LiteralPath $extractDir -Filter 'weblingo.exe' -Recurse | Select-Object -First 1
            if ($null -eq $extractedWebLingo) {
                throw "weblingo.exe not found in extracted MSI tree: $extractDir"
            }
            $extBin = $extractedWebLingo.DirectoryName
            foreach ($rel in $requiredNativeFiles) {
                $f = Join-Path $extBin $rel
                if (-not (Test-Path -LiteralPath $f)) { throw "Missing file in extracted MSI: $rel" }
            }
            foreach ($extra in @('VSCode\WebLingo.vsix', 'LICENSE', 'THIRD_PARTY_NOTICES.md')) {
                if (-not (Test-Path -LiteralPath (Join-Path $extBin $extra))) { throw "Missing file in extracted MSI: $extra" }
            }

            $r = Invoke-Smoke (Join-Path $extBin 'weblingo.exe') '--version' $workDir
            if ($r.ExitCode -ne 0 -or -not $r.StdOut.StartsWith("WebLingo $version", [StringComparison]::Ordinal)) {
                throw "MSI extracted weblingo ($winTarget) --version failed: exit=$($r.ExitCode) out='$($r.StdOut)' err='$($r.StdErr)'"
            }
            $smokeWlg = Join-Path $workDir 'smoke.wlg'
            [System.IO.File]::WriteAllText($smokeWlg, @"
import { writeLn } from "std:console";
import crypto from "std:crypto";
import { Database } from "std:db";
var digest = crypto.sha256("abc").toHex();
using (var db = await Database.open("sqlite::memory:")) {
  await db.execute("CREATE TABLE t (v TEXT)");
  await db.execute("INSERT INTO t (v) VALUES (@v)", { v: "msi-ok" });
  var rows = await db.query("SELECT v FROM t");
  writeLn("db=" + rows[0]["v"] + " sha=" + digest.slice(0, 8));
}
"@, [System.Text.UTF8Encoding]::new($false))
            $r = Invoke-Smoke (Join-Path $extBin 'weblingo.exe') "run `"$smokeWlg`"" $workDir
            if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne 'db=msi-ok sha=ba7816bf') {
                throw "MSI extracted weblingo ($winTarget) run smoke failed: exit=$($r.ExitCode) out='$($r.StdOut)' err='$($r.StdErr)'"
            }

            $smokeWasp = Join-Path $workDir 'hello.wasp'
            [System.IO.File]::WriteAllText($smokeWasp, '<% var who = "MSI"; %><p>Hello <%= who %>!</p>', [System.Text.UTF8Encoding]::new($false))
            $r = Invoke-Smoke (Join-Path $extBin 'wasp.exe') "run `"$smokeWasp`"" $workDir
            if ($r.ExitCode -ne 0 -or $r.StdOut.Trim() -ne '<p>Hello MSI!</p>') {
                throw "MSI extracted wasp ($winTarget) run smoke failed: exit=$($r.ExitCode) out='$($r.StdOut)' err='$($r.StdErr)'"
            }

            Write-Host "    verified ($winTarget MSI): all 31 files extracted cleanly, weblingo (--version, console+crypto+sqlite) and wasp (template run) passed"
        }
    }
    finally {
        if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

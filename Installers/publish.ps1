# Copies WebLingo's, WASP's and MaxLingo's final distribution packages to the project's folder on the publishing drive,
# %OPTIMAX_PUBLISH_DRIVE%\Software\WebLingo, verifies every copied file's SHA-256, and writes SHA256SUMS there.
# Takes the drive from the environment variable OPTIMAX_PUBLISH_DRIVE only and stops with a message where it is not set
# or its drive is not mounted; never copies anywhere else.
#
# By default, copies packages matching the current <Version> (WebLingo/Directory.Build.props) and <PackageVersion>
# (WebLingo/src/WebLingo.Embed/WebLingo.Embed.csproj) from Installers\ and WebLingo\packages\WebLingo.Embed.<ver>.nupkg
# when present. Pass -AllVersions to copy every package archive in Installers\, -SkipNuGet to skip the .nupkg, -Clean to
# remove superseded package files in the destination folder before refreshing SHA256SUMS, or -WhatIf for a dry run.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\publish.ps1 [-AllVersions] [-SkipNuGet] [-Clean] [-WhatIf]
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$AllVersions,
    [switch]$SkipNuGet,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'

$drive = $env:OPTIMAX_PUBLISH_DRIVE
if ([string]::IsNullOrWhiteSpace($drive)) {
    Write-Error 'OPTIMAX_PUBLISH_DRIVE is not set: set it to the publishing drive. Nothing was published.'
    exit 1
}
$drive = $drive.Trim().TrimEnd('\', '/')
if ($drive -notmatch '^[A-Za-z]:$') {
    Write-Error "OPTIMAX_PUBLISH_DRIVE ('$($env:OPTIMAX_PUBLISH_DRIVE)') must be a drive letter followed by a colon. Nothing was published."
    exit 1
}
$driveRoot = "$drive\"
if (-not (Test-Path -LiteralPath $driveRoot -PathType Container)) {
    Write-Error "The publishing drive '$drive' is not available. Nothing was published."
    exit 1
}

$repository = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$installersDir = Join-Path $repository 'Installers'
$solutionDir = Join-Path $repository 'WebLingo'

$propsPath = Join-Path $solutionDir 'Directory.Build.props'
$props = [xml](Get-Content -Raw -LiteralPath $propsPath)
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })[0]
if ([string]::IsNullOrWhiteSpace($version)) {
    throw "Could not determine <Version> from $propsPath."
}

$embedProjPath = Join-Path $solutionDir 'src\WebLingo.Embed\WebLingo.Embed.csproj'
$embedProj = [xml](Get-Content -Raw -LiteralPath $embedProjPath)
$embedVersion = ($embedProj.SelectSingleNode('//PackageVersion')).InnerText
if ([string]::IsNullOrWhiteSpace($embedVersion)) {
    throw "Could not determine <PackageVersion> from $embedProjPath."
}

$targetDir = Join-Path $driveRoot 'Software\WebLingo'

# Package archives in Installers\ that belong to WebLingo, WASP or MaxLingo.
$packageExtensions = @('.zip', '.msi', '.deb')
function Test-PackageFile([string]$name) {
    $lower = $name.ToLowerInvariant()
    if ($lower.EndsWith('.tar.gz')) { return $true }
    foreach ($ext in $packageExtensions) {
        if ($lower.EndsWith($ext)) { return $true }
    }
    return $false
}

function Test-CurrentVersionPackage([string]$name) {
    $vEsc = [regex]::Escape($version)
    $eEsc = [regex]::Escape($embedVersion)
    if ($name -match "^(WebLingo|WASP|weblingo)-$vEsc-.+\.(zip|msi|tar\.gz)$") { return $true }
    if ($name -match "^weblingo_${vEsc}_.+\.deb$") { return $true }
    if ($name -match "^(MaxLingo|maxlingo)-$eEsc-.+\.(zip|tar\.gz)$") { return $true }
    return $false
}

$sources = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
foreach ($file in (Get-ChildItem -LiteralPath $installersDir -File | Sort-Object Name)) {
    if (-not (Test-PackageFile $file.Name)) { continue }
    if (-not $AllVersions -and -not (Test-CurrentVersionPackage $file.Name)) { continue }
    $sources.Add($file)
}

if (-not $SkipNuGet) {
    $nupkgPath = Join-Path $solutionDir "packages\WebLingo.Embed.$embedVersion.nupkg"
    if (Test-Path -LiteralPath $nupkgPath -PathType Leaf) {
        $sources.Add((Get-Item -LiteralPath $nupkgPath))
    }
}

if ($sources.Count -eq 0) {
    Write-Error ("No packages found to publish for WebLingo $version / MaxLingo $embedVersion in '$installersDir'. " +
        "Build installers first (Installers\Windows\package*.bat) or pass -AllVersions.")
    exit 1
}

Write-Host "Publishing $($sources.Count) package(s) for WebLingo $version / MaxLingo $embedVersion to $targetDir"

if ($PSCmdlet.ShouldProcess($targetDir, 'Create publishing folder')) {
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
}

$copiedNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$knownHashes = @{}
foreach ($src in $sources) {
    $dest = Join-Path $targetDir $src.Name
    [void]$copiedNames.Add($src.Name)
    $sizeMb = '{0:N2} MB' -f ($src.Length / 1MB)
    if ($PSCmdlet.ShouldProcess($dest, "Copy $($src.Name) ($sizeMb)")) {
        $srcHash = (Get-FileHash -LiteralPath $src.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        Copy-Item -LiteralPath $src.FullName -Destination $dest -Force
        $dstHash = (Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($dstHash -ne $srcHash) {
            throw "SHA-256 mismatch after copying '$($src.Name)': source $srcHash != destination $dstHash."
        }
        $knownHashes[$src.Name] = $dstHash
        Write-Host ("  {0} ({1})" -f $src.Name, $sizeMb)
    }
}

if ($Clean -and (Test-Path -LiteralPath $targetDir -PathType Container)) {
    foreach ($existing in (Get-ChildItem -LiteralPath $targetDir -File | Sort-Object Name)) {
        $isPkg = (Test-PackageFile $existing.Name) -or $existing.Name.ToLowerInvariant().EndsWith('.nupkg')
        if ($isPkg -and -not $copiedNames.Contains($existing.Name)) {
            if ($PSCmdlet.ShouldProcess($existing.FullName, "Remove superseded package $($existing.Name)")) {
                Remove-Item -LiteralPath $existing.FullName -Force
                Write-Host "  Removed superseded $($existing.Name)"
            }
        }
    }
}

# Refresh SHA256SUMS for every published package currently in the destination folder.
$checksumPath = Join-Path $targetDir 'SHA256SUMS'
if ($PSCmdlet.ShouldProcess($checksumPath, 'Write SHA256SUMS')) {
    $publishedFiles = @(Get-ChildItem -LiteralPath $targetDir -File |
        Where-Object { (Test-PackageFile $_.Name) -or $_.Name.ToLowerInvariant().EndsWith('.nupkg') } |
        Sort-Object Name)
    $lines = foreach ($f in $publishedFiles) {
        $hash = if ($knownHashes.ContainsKey($f.Name)) { $knownHashes[$f.Name] } else { (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
        "$hash  $($f.Name)"
    }
    $utf8NoBom = [System.Text.UTF8Encoding]::new($false)
    [System.IO.File]::WriteAllText($checksumPath, (($lines -join "`n") + "`n"), $utf8NoBom)
    Write-Host "Wrote $checksumPath ($($publishedFiles.Count) entries)."
}

Write-Host "Published $($sources.Count) package(s) to $targetDir."

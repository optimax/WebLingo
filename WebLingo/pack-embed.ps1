<#
.SYNOPSIS
    Packs WebLingo.Embed as a self-contained managed AnyCPU NuGet package (net10.0) and optionally copies it to client LocalPackages folders.
.DESCRIPTION
    Produces WebLingo.Embed.<PackageVersion>.nupkg in WebLingo\packages\ (bundling WebLingo.Embed.dll and all 18 internal
    WebLingo.*.dll assemblies in lib/net10.0/ with MIT license metadata and zero third-party dependencies):
      1. Refuses uncommitted changes in WebLingo/src (unless -AllowDirty is passed), so every packed version maps to a commit.
      2. Refuses to pack a version that already exists in WebLingo\packages\, any client LocalPackages\, or the NuGet cache.
      3. Runs dotnet pack in Release configuration and verifies the resulting .nupkg contents and .nuspec metadata.
      4. When -Clients is supplied, copies the package into each client's LocalPackages folder and reports any PackageReference
         entries to raise and older WebLingo.Embed.*.nupkg files to retire.

    Raise <PackageVersion> in WebLingo\src\WebLingo.Embed\WebLingo.Embed.csproj before packing a new version.
.PARAMETER Clients
    Client repository paths (relative to the WebLingo repository root or absolute) or LocalPackages folder paths.
    When omitted, copies to any sibling client repository with a LocalPackages folder (currently ..\HtmlTools if present).
.PARAMETER NoCopy
    Packs into OutputDir only without copying to any client LocalPackages folder.
.PARAMETER OutputDir
    Directory where WebLingo.Embed.<PackageVersion>.nupkg is written. Defaults to WebLingo\packages.
.PARAMETER CopyOnly
    Skips packing and copies the already-packed WebLingo.Embed.<PackageVersion>.nupkg from OutputDir into each client's LocalPackages.
.PARAMETER AllowDirty
    Allows packing when the working tree has uncommitted edits (intended for local verification before commit).
.PARAMETER BuildStamp
    Optional explicit four-part build stamp (e.g. 2026.12.16.800) passed to MSBuild as -p:BuildStamp.
.EXAMPLE
    .\WebLingo\pack-embed.bat
.EXAMPLE
    .\WebLingo\pack-embed.bat -CopyOnly
.EXAMPLE
    .\WebLingo\pack-embed.bat -Clients ..\HtmlTools
#>
param(
    [string[]]$Clients = @(),
    [switch]$NoCopy,
    [string]$OutputDir = "",
    [switch]$CopyOnly,
    [switch]$AllowDirty,
    [string]$BuildStamp = ""
)

$ErrorActionPreference = "Stop"

$defaultClients = @("..\HtmlTools")

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$projectPath = Join-Path $scriptDir "src\WebLingo.Embed\WebLingo.Embed.csproj"
if (-not (Test-Path $projectPath)) {
    throw "Project not found: $projectPath"
}

$projXml = [xml](Get-Content -Raw $projectPath)
$packageId = ($projXml.SelectSingleNode("//PackageId")).InnerText
$packageVersion = ($projXml.SelectSingleNode("//PackageVersion")).InnerText
if ([string]::IsNullOrWhiteSpace($packageId)) { throw "$projectPath has no <PackageId>." }
if ([string]::IsNullOrWhiteSpace($packageVersion)) { throw "$projectPath has no <PackageVersion>." }

$packageFile = "$packageId.$packageVersion.nupkg"
$packagesDir = if (-not [string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir } else { Join-Path $scriptDir "packages" }
$packagePath = Join-Path $packagesDir $packageFile

function Resolve-ClientTarget([string]$rawClient, [bool]$optional) {
    $candidate = if ([System.IO.Path]::IsPathRooted($rawClient)) { $rawClient } else { Join-Path $repoRoot $rawClient }
    if (-not (Test-Path $candidate)) {
        if ($optional) { return $null }
        throw "Client path not found: $rawClient ($candidate)"
    }
    $resolved = (Resolve-Path $candidate).Path
    $leaf = Split-Path -Leaf $resolved
    if ($leaf -ieq "LocalPackages") {
        return [PSCustomObject]@{
            ClientRoot = Split-Path -Parent $resolved
            LocalPackages = $resolved
        }
    }
    $lp = Join-Path $resolved "LocalPackages"
    if (-not (Test-Path $lp)) {
        if ($optional) { return $null }
        throw "Client has no LocalPackages folder: $lp"
    }
    return [PSCustomObject]@{
        ClientRoot = $resolved
        LocalPackages = (Resolve-Path $lp).Path
    }
}

$resolvedClients = @()
if (-not $NoCopy) {
    if ($Clients.Count -gt 0) {
        $resolvedClients = @($Clients | ForEach-Object { Resolve-ClientTarget $_ $false })
    } else {
        $resolvedClients = @($defaultClients | ForEach-Object { Resolve-ClientTarget $_ $true } | Where-Object { $null -ne $_ })
    }
}

if (-not $CopyOnly) {
    if (-not $AllowDirty) {
        $dirty = & git -C $repoRoot status --porcelain -- WebLingo/src WebLingo/Directory.Build.props WebLingo/Directory.Build.targets WebLingo/Directory.Packages.props LICENSE
        if ($LASTEXITCODE -eq 0 -and $dirty) {
            throw "WebLingo/src has uncommitted changes. Commit them before packing (or pass -AllowDirty for local testing)."
        }
    }

    $cacheRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE ".nuget\packages" }
    $existingLocations = [System.Collections.Generic.List[string]]::new()
    $existingLocations.Add($packagePath)
    foreach ($client in $resolvedClients) {
        $existingLocations.Add((Join-Path $client.LocalPackages $packageFile))
    }
    $existingLocations.Add((Join-Path $cacheRoot "$($packageId.ToLowerInvariant())\$packageVersion"))

    foreach ($loc in $existingLocations) {
        if (Test-Path $loc) {
            throw "$packageId $packageVersion was packed before ($loc). Raise <PackageVersion> in WebLingo\src\WebLingo.Embed\WebLingo.Embed.csproj."
        }
    }

    if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
        $now = (Get-Date).ToUniversalTime()
        $BuildStamp = "$($now.Year).$($now.Month).$($now.Day).$([int]$now.ToString('HHmm'))"
    }

    New-Item -ItemType Directory -Force -Path $packagesDir | Out-Null
    Write-Host "=== Packing $packageFile (BuildStamp=$BuildStamp) ==="
    & dotnet pack $projectPath -c Release -o $packagesDir "-p:BuildStamp=$BuildStamp" --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet pack failed with exit code $LASTEXITCODE."
    }
    if (-not (Test-Path $packagePath)) {
        throw "Expected package was not created: $packagePath"
    }

    # Verify package contents and metadata (19 managed DLLs, MIT license, zero external dependencies).
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($packagePath)
    try {
        $entries = @($zip.Entries | ForEach-Object { $_.FullName })
        $dlls = @($entries | Where-Object { $_ -like "lib/net10.0/*.dll" })
        if ($dlls.Count -ne 19) {
            throw "Expected 19 assemblies in lib/net10.0/, found $($dlls.Count): $($dlls -join ', ')"
        }
        foreach ($required in @("lib/net10.0/WebLingo.Embed.dll", "LICENSE", "README.md", "$packageId.nuspec")) {
            if ($entries -notcontains $required) {
                throw "Package $packageFile is missing required entry: $required"
            }
        }
        $nuspecEntry = $zip.GetEntry("$packageId.nuspec")
        $reader = New-Object System.IO.StreamReader($nuspecEntry.Open())
        try { $nuspecText = $reader.ReadToEnd() } finally { $reader.Dispose() }
        [xml]$nuspec = $nuspecText
        $ns = New-Object System.Xml.XmlNamespaceManager($nuspec.NameTable)
        $ns.AddNamespace("n", $nuspec.DocumentElement.NamespaceURI)
        $licenseNode = $nuspec.SelectSingleNode("//n:metadata/n:license", $ns)
        if ($null -eq $licenseNode -or $licenseNode.InnerText -ne "MIT") {
            throw "Expected MIT license metadata in $packageId.nuspec."
        }
        $depNodes = $nuspec.SelectNodes("//n:metadata/n:dependencies//n:dependency", $ns)
        if ($depNodes.Count -ne 0) {
            throw "Expected zero external NuGet dependencies in $packageId.nuspec, found $($depNodes.Count)."
        }
    }
    finally {
        $zip.Dispose()
    }

    $kb = [Math]::Round((Get-Item $packagePath).Length / 1KB, 1)
    Write-Host "Packed $packagePath ($kb KB, 19 AnyCPU net10.0 assemblies, MIT, 0 third-party dependencies)."
}
else {
    if (-not (Test-Path $packagePath)) {
        throw "Package not found for -CopyOnly: $packagePath. Run without -CopyOnly first."
    }
    if ($resolvedClients.Count -eq 0) {
        Write-Host "No client LocalPackages folders found to copy $packageFile into (pass -Clients <path>)."
    }
}

foreach ($client in $resolvedClients) {
    $dest = Join-Path $client.LocalPackages $packageFile
    if (Test-Path $dest) {
        throw "$packageFile already exists in $($client.LocalPackages). Raise <PackageVersion> in WebLingo.Embed.csproj before repacking."
    }
    $older = @(Get-ChildItem $client.LocalPackages -Filter "$packageId.*.nupkg" -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "^$([regex]::Escape($packageId))\.\d" })
    Copy-Item $packagePath $dest
    Write-Host "Copied $packageFile into $($client.LocalPackages)."

    $refs = @(Get-ChildItem $client.ClientRoot -Recurse -Filter "*.csproj" -File -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '\\(bin|obj|artifacts|\.claude)\\' } |
        Select-String -Pattern "PackageReference Include=`"$([regex]::Escape($packageId))`"" -List)
    foreach ($r in $refs) {
        if ($r.Line -notmatch "Version=`"$([regex]::Escape($packageVersion))`"") {
            Write-Host "  Raise PackageReference to $packageVersion in $($r.Path)"
        }
    }
    foreach ($old in $older) {
        Write-Host "  Remove older $($old.Name) once nothing references it"
    }
}

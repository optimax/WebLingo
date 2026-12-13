<#
.SYNOPSIS
    Builds the NativeAOT C-ABI MaxLingo shared library (maxlingo.dll) and stages C/Delphi bindings.
.DESCRIPTION
    Publishes WebLingo.Embed with .NET 10 NativeAOT (PublishAot=true, NativeLib=Shared) for one or more
    runtime identifiers (default: win-x64 and win-x86) into WebLingo\publish\embed\<rid>\ alongside
    Bindings\C\maxlingo.h and Bindings\Delphi\MaxLingo.pas.
#>
param(
    [ValidateSet("all", "win-x64", "win-x86")]
    [string[]]$Targets = @("all"),
    [string]$OutputDir = "",
    [string]$BuildStamp = ""
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $scriptDir
$projectPath = Join-Path $scriptDir "src\WebLingo.Embed\WebLingo.Embed.csproj"
$pubRoot = if (-not [string]::IsNullOrWhiteSpace($OutputDir)) { $OutputDir } else { Join-Path $scriptDir "publish\embed" }

$resolvedTargets = [System.Collections.Generic.List[string]]::new()
foreach ($t in $Targets) {
    if ($t -eq "all") {
        foreach ($rid in @("win-x64", "win-x86")) {
            if (-not $resolvedTargets.Contains($rid)) { $resolvedTargets.Add($rid) }
        }
    } elseif (-not $resolvedTargets.Contains($t)) {
        $resolvedTargets.Add($t)
    }
}

if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
    $now = Get-Date
    $BuildStamp = "$($now.Year).$($now.Month).$($now.Day).$([int]$now.ToString('HHmm'))"
}

New-Item -ItemType Directory -Force -Path $pubRoot | Out-Null

foreach ($rid in $resolvedTargets) {
    $ridOut = Join-Path $pubRoot $rid
    New-Item -ItemType Directory -Force -Path $ridOut | Out-Null
    Write-Host "=== Publishing maxlingo.dll ($rid, BuildStamp=$BuildStamp) ==="
    & dotnet publish $projectPath -c Release -r $rid `
        -p:PublishAot=true `
        -p:NativeLib=Shared `
        -p:StripSymbols=true `
        -p:BuildStamp=$BuildStamp `
        -o $ridOut
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed for $rid with exit code $LASTEXITCODE."
    }
}

$headerSrc = Join-Path $repoRoot "Bindings\C\maxlingo.h"
$delphiSrc = Join-Path $repoRoot "Bindings\Delphi\MaxLingo.pas"
if (Test-Path $headerSrc) { Copy-Item $headerSrc -Destination (Join-Path $pubRoot "maxlingo.h") -Force }
if (Test-Path $delphiSrc) { Copy-Item $delphiSrc -Destination (Join-Path $pubRoot "MaxLingo.pas") -Force }

Write-Host ""
Write-Host "=== Published MaxLingo embedding artifacts ==="
foreach ($rid in $resolvedTargets) {
    $dll = Join-Path (Join-Path $pubRoot $rid) "maxlingo.dll"
    if (-not (Test-Path $dll)) { throw "Expected DLL not found: $dll" }
    $mb = [Math]::Round((Get-Item $dll).Length / 1MB, 2)
    Write-Host ("  {0,-8} {1} ({2} MB)" -f $rid, $dll, $mb)
}
Write-Host ("  C header {0}" -f (Join-Path $pubRoot "maxlingo.h"))
Write-Host ("  Delphi   {0}" -f (Join-Path $pubRoot "MaxLingo.pas"))

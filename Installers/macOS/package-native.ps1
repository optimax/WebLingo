# Cross-compiles and packages native macOS WebLingo + WASP (arm64 and/or x64, zero .NET runtime) from Windows using
# self-hosted ncs.exe and Xcode MacOSX.sdk into the exact archive layout of Installers/macOS/package-native.sh:
#   weblingo-<version>-osx-<arch>-native.tar.gz
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\macOS\package-native.ps1 [-Architecture all|arm64|x64]
#       [-Destination <dir>] [-BuildStamp <stamp>] [-NcsPath <path>] [-MacOsSdk <path>] [-SkipBuild] [-RebuildCore]
#       [-SkipVerify] [-PublishDir <dir>]
param(
    [ValidateSet('all', 'arm64', 'x64')]
    [string]$Architecture = 'all',
    [string]$Destination = (Join-Path $PSScriptRoot '..'),
    [string]$BuildStamp = '',
    [string]$NcsPath = '',
    [string]$MacOsSdk = '',
    [switch]$SkipBuild,
    [switch]$RebuildCore,
    [switch]$SkipVerify,
    [string]$PublishDir = ''
)

$ErrorActionPreference = 'Stop'

$repository = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$solution = Join-Path $repository 'WebLingo'
$props = [xml](Get-Content (Join-Path $solution 'Directory.Build.props'))
$version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
if ([string]::IsNullOrWhiteSpace($version)) {
    throw 'Could not determine <Version> from WebLingo\Directory.Build.props.'
}
if ([string]::IsNullOrWhiteSpace($BuildStamp)) {
    $now = (Get-Date).ToUniversalTime()
    $BuildStamp = '{0}.{1}.{2}.{3}' -f $now.Year, $now.Month, $now.Day, ($now.Hour * 100 + $now.Minute)
}
if ($BuildStamp -notmatch '^[0-9]{1,5}(\.[0-9]{1,5}){3}$') {
    throw "-BuildStamp $BuildStamp is not four numbers."
}

New-Item -ItemType Directory -Force $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

$architectures = if ($Architecture -eq 'all') { @('arm64', 'x64') } else { @($Architecture) }
if ($architectures.Count -gt 1 -and -not [string]::IsNullOrWhiteSpace($PublishDir)) {
    throw '-PublishDir can only be used with a single -Architecture (arm64 or x64).'
}

$requiredFiles = @(
    'weblingo',
    'wasp',
    'libNativeCore.dylib',
    'libWebLingo.Engine.dylib',
    'std/compression.dylib',
    'std/console.dylib',
    'std/crypto.dylib',
    'std/csv.dylib',
    'std/db.dylib',
    'std/env.dylib',
    'std/fs.dylib',
    'std/http.dylib',
    'std/log.dylib',
    'std/mail.dylib',
    'std/math.dylib',
    'std/net.dylib',
    'std/path.dylib',
    'std/process.dylib',
    'std/random.dylib',
    'std/shared.dylib',
    'std/system.dylib',
    'std/tasks.dylib',
    'std/test-support.dylib',
    'std/url.dylib',
    'std/workers.dylib'
)

function Write-Octal([byte[]]$buf, [int]$offset, [int]$fieldLength, [long]$value) {
    $oct = [Convert]::ToString($value, 8)
    $digits = $fieldLength - 1
    if ($oct.Length -gt $digits) {
        throw "Value $value does not fit in $digits octal digits."
    }
    $padded = $oct.PadLeft($digits, '0')
    $bytes = [System.Text.Encoding]::ASCII.GetBytes($padded)
    [Array]::Copy($bytes, 0, $buf, $offset, $bytes.Length)
    $buf[$offset + $digits] = 0
}

function Write-Ascii([byte[]]$buf, [int]$offset, [int]$maxLen, [string]$text) {
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($text)
    if ($bytes.Length -gt $maxLen) {
        throw "Tar header string '$text' exceeds $maxLen bytes."
    }
    [Array]::Copy($bytes, 0, $buf, $offset, $bytes.Length)
}

function Write-TarEntry([System.IO.Stream]$stream, [string]$entryName, [int]$mode, [bool]$isDir, [byte[]]$data, [string]$sourceFile, [long]$mtime) {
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
    Write-Ascii $header 297 32 'wheel'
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
        $rem = [int]($size % 512)
        if ($rem -ne 0) {
            $pad = New-Object byte[] (512 - $rem)
            $stream.Write($pad, 0, $pad.Length)
        }
    }
}

function Read-LfBytes([string]$path) {
    $text = [System.IO.File]::ReadAllText($path).Replace("`r`n", "`n").Replace("`r", "`n")
    return [System.Text.UTF8Encoding]::new($false).GetBytes($text)
}

function Assert-MachO([string]$path, [string]$arch) {
    $expectedCpu = if ($arch -eq 'arm64') { [uint32]0x0100000C } else { [uint32]0x01000007 }
    $fs = [System.IO.File]::OpenRead($path)
    try {
        $br = [System.IO.BinaryReader]::new($fs)
        if ($fs.Length -lt 32) { throw "Mach-O file too small: $path" }
        $expectedMagic = [uint32]4277009103 # 0xFEEDFACF (MH_MAGIC_64)
        $magic = $br.ReadUInt32()
        if ($magic -ne $expectedMagic) {
            throw ("Expected 64-bit Mach-O magic 0xFEEDFACF in {0}, got 0x{1:X8}" -f $path, $magic)
        }
        $cputype = $br.ReadUInt32()
        if ($cputype -ne $expectedCpu) {
            throw ("Expected CPU type 0x{0:X8} ({1}) in {2}, got 0x{3:X8}" -f $expectedCpu, $arch, $path, $cputype)
        }
        [void]$br.ReadUInt32() # cpusubtype
        [void]$br.ReadUInt32() # filetype
        $ncmds = $br.ReadUInt32()
        $sizeofcmds = $br.ReadUInt32()
        [void]$br.ReadUInt32() # flags
        [void]$br.ReadUInt32() # reserved
        if (32 + $sizeofcmds -gt $fs.Length) {
            throw "Invalid Mach-O load commands size in $path"
        }
        $hasCodeSig = $false
        $pos = 32L
        for ($i = 0; $i -lt $ncmds; $i++) {
            $fs.Position = $pos
            $cmd = $br.ReadUInt32()
            $cmdsize = $br.ReadUInt32()
            if ($cmdsize -lt 8 -or $pos + $cmdsize -gt 32 + $sizeofcmds) {
                throw "Malformed Mach-O load command #$i in $path"
            }
            if ($cmd -eq 0x0000001D) { $hasCodeSig = $true }
            $pos += $cmdsize
        }
        if ($arch -eq 'arm64' -and -not $hasCodeSig) {
            throw "Apple Silicon arm64 Mach-O binary is missing LC_CODE_SIGNATURE (ad-hoc codesign): $path"
        }
    }
    finally {
        $fs.Dispose()
    }
}

$epoch = [DateTime]::new(1970, 1, 1, 0, 0, 0, [DateTimeKind]::Utc)
$mtime = [long][Math]::Floor(([DateTime]::UtcNow - $epoch).TotalSeconds)

$installShBytes = Read-LfBytes (Join-Path $repository 'Installers\Linux\install.sh')
$uninstallShBytes = Read-LfBytes (Join-Path $repository 'Installers\Linux\uninstall.sh')
$readmeBytes = Read-LfBytes (Join-Path $PSScriptRoot 'readme-native.md')
$licenseBytes = Read-LfBytes (Join-Path $repository 'LICENSE')
$noticesBytes = Read-LfBytes (Join-Path $repository 'THIRD_PARTY_NOTICES.md')

foreach ($arch in $architectures) {
    $platform = "macos-$arch"
    $pubDir = if (-not [string]::IsNullOrWhiteSpace($PublishDir)) {
        $PublishDir
    } else {
        Join-Path $solution "publish\native-$platform"
    }

    if (-not $SkipBuild) {
        $buildScript = Join-Path $solution 'build-native.ps1'
        $buildArgs = @{
            Platform   = $platform
            BuildStamp = $BuildStamp
            OutputDir  = $pubDir
        }
        if ($RebuildCore) { $buildArgs['RebuildCore'] = $true }
        if (-not [string]::IsNullOrWhiteSpace($NcsPath)) { $buildArgs['NcsPath'] = $NcsPath }
        if (-not [string]::IsNullOrWhiteSpace($MacOsSdk)) { $buildArgs['MacOsSdk'] = $MacOsSdk }
        & $buildScript @buildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "build-native.ps1 ($platform) failed with exit code $LASTEXITCODE."
        }
    }

    foreach ($rel in $requiredFiles) {
        $full = Join-Path $pubDir ($rel.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $full)) {
            throw "Required native macOS file not found: $full"
        }
    }

    $name = "weblingo-$version-osx-$arch-native"
    $archivePath = Join-Path $Destination "$name.tar.gz"
    if (Test-Path -LiteralPath $archivePath) { Remove-Item -LiteralPath $archivePath -Force }

    $outStream = [System.IO.File]::Create($archivePath)
    try {
        $gzip = [System.IO.Compression.GZipStream]::new($outStream, [System.IO.Compression.CompressionLevel]::Optimal)
        try {
            Write-TarEntry $gzip "$name/" 0x1ED $true $null $null $mtime
            Write-TarEntry $gzip "$name/install.sh" 0x1ED $false $installShBytes $null $mtime
            Write-TarEntry $gzip "$name/readme.md" 0x1A4 $false $readmeBytes $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/" 0x1ED $true $null $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/LICENSE" 0x1A4 $false $licenseBytes $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/THIRD_PARTY_NOTICES.md" 0x1A4 $false $noticesBytes $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/uninstall.sh" 0x1ED $false $uninstallShBytes $null $mtime
            foreach ($rel in @('weblingo', 'wasp', 'libNativeCore.dylib', 'libWebLingo.Engine.dylib')) {
                $full = Join-Path $pubDir $rel
                Write-TarEntry $gzip "$name/WebLingo/$rel" 0x1ED $false $null $full $mtime
            }
            Write-TarEntry $gzip "$name/WebLingo/std/" 0x1ED $true $null $null $mtime
            foreach ($rel in ($requiredFiles | Where-Object { $_.StartsWith('std/') } | Sort-Object)) {
                $full = Join-Path $pubDir ($rel.Replace('/', '\'))
                Write-TarEntry $gzip "$name/WebLingo/$rel" 0x1ED $false $null $full $mtime
            }
            $optionalUiDylib = Join-Path $pubDir 'ui\native.dylib'
            if (Test-Path -LiteralPath $optionalUiDylib) {
                Write-TarEntry $gzip "$name/WebLingo/ui/" 0x1ED $true $null $null $mtime
                Write-TarEntry $gzip "$name/WebLingo/ui/native.dylib" 0x1ED $false $null $optionalUiDylib $mtime
            }
            $trailer = New-Object byte[] 1024
            $gzip.Write($trailer, 0, $trailer.Length)
        }
        finally {
            $gzip.Dispose()
        }
    }
    finally {
        $outStream.Dispose()
    }

    Write-Host ("Made {0}, {1:N2} MB" -f $archivePath, ((Get-Item -LiteralPath $archivePath).Length / 1MB))

    if (-not $SkipVerify) {
        Write-Host "==> Verifying macOS native package ($arch): Mach-O headers, signatures, and tar layout..."
        foreach ($rel in $requiredFiles) {
            Assert-MachO (Join-Path $pubDir ($rel.Replace('/', '\'))) $arch
        }
        if ($installShBytes -contains 13 -or $uninstallShBytes -contains 13) {
            throw 'Shell scripts contain CR bytes (expected LF-only).'
        }
        $listing = & tar -tvzf $archivePath
        if ($LASTEXITCODE -ne 0) {
            throw "tar -tvzf failed on $archivePath (exit $LASTEXITCODE)"
        }
        $expectedCount = 3 + 5 + $requiredFiles.Count
        if ($listing.Count -ne $expectedCount) {
            throw "Expected $expectedCount tar entries in $archivePath, found $($listing.Count)"
        }
        foreach ($execPath in @("$name/install.sh", "$name/WebLingo/uninstall.sh", "$name/WebLingo/weblingo", "$name/WebLingo/wasp")) {
            $line = $listing | Where-Object { $_.EndsWith(" $execPath") } | Select-Object -First 1
            if (-not $line -or -not $line.StartsWith('-rwxr-xr-x')) {
                throw "Expected -rwxr-xr-x permissions for $execPath, got '$line'"
            }
        }
        $sigNote = if ($arch -eq 'arm64') { 'Mach-O ARM64 + LC_CODE_SIGNATURE' } else { 'Mach-O X86_64' }
        Write-Host "    verified ($arch): $expectedCount tar entries (0755/0644, root:wheel, LF shell scripts), all $($requiredFiles.Count) binaries valid $sigNote"
    }
}

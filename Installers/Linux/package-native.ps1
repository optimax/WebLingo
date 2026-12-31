# Cross-compiles and packages native Linux WebLingo + WASP (x64 and/or arm64, zero .NET runtime) from Windows using
# ncs and a Linux glibc sysroot into a POSIX USTAR archive matching Installers/Linux/install.sh:
#   weblingo-<version>-linux-<arch>-native.tar.gz
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File Installers\Linux\package-native.ps1 [-Architecture all|x64|arm64]
#       [-Destination <dir>] [-BuildStamp <stamp>] [-NcsPath <path>] [-LinuxSysroot <path>] [-SkipBuild] [-RebuildCore]
#       [-SkipVerify] [-PublishDir <dir>]
param(
    [ValidateSet('all', 'x64', 'arm64')]
    [string]$Architecture = 'all',
    [string]$Destination = (Join-Path $PSScriptRoot '..'),
    [string]$BuildStamp = '',
    [string]$NcsPath = '',
    [string]$LinuxSysroot = '',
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

$architectures = if ($Architecture -eq 'all') { @('x64', 'arm64') } else { @($Architecture) }
if ($architectures.Count -gt 1 -and -not [string]::IsNullOrWhiteSpace($PublishDir)) {
    throw '-PublishDir can only be used with a single -Architecture (x64 or arm64).'
}

$requiredFiles = @(
    'weblingo',
    'wasp',
    'libNativeCore.so',
    'libWebLingo.Engine.so',
    'std/compression.so',
    'std/console.so',
    'std/crypto.so',
    'std/csv.so',
    'std/db.so',
    'std/env.so',
    'std/fs.so',
    'std/http.so',
    'std/log.so',
    'std/mail.so',
    'std/math.so',
    'std/net.so',
    'std/path.so',
    'std/process.so',
    'std/random.so',
    'std/shared.so',
    'std/system.so',
    'std/tasks.so',
    'std/test-support.so',
    'std/url.so',
    'std/workers.so'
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
    Write-Ascii $header 297 32 'root'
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
    $lf = $text.Replace("`r`n", "`n").Replace("`r", "`n")
    return [System.Text.UTF8Encoding]::new($false).GetBytes($lf)
}

function Assert-ElfBinary([string]$filePath, [string]$arch) {
    $fs = [System.IO.File]::OpenRead($filePath)
    try {
        $buf = New-Object byte[] 24
        $read = $fs.Read($buf, 0, $buf.Length)
        if ($read -lt 20) { throw "Binary too short to be ELF: $filePath" }
        if ($buf[0] -ne 0x7F -or $buf[1] -ne 0x45 -or $buf[2] -ne 0x4C -or $buf[3] -ne 0x46) {
            throw "Not a valid ELF binary: $filePath"
        }
        $em = [BitConverter]::ToUInt16($buf, 18)
        $want = if ($arch -eq 'arm64') { 183 } else { 62 }
        if ($em -ne $want) {
            throw "ELF architecture mismatch in ${filePath}: got e_machine=$em, expected $want ($arch)."
        }
    }
    finally {
        $fs.Dispose()
    }
}

function Test-TarGzArchive([string]$archivePath, [string]$rootPrefix, [string[]]$expectedEntries) {
    $found = [System.Collections.Generic.Dictionary[string, int]]::new([StringComparer]::Ordinal)
    $fs = [System.IO.File]::OpenRead($archivePath)
    try {
        $gz = New-Object System.IO.Compression.GZipStream($fs, [System.IO.Compression.CompressionMode]::Decompress)
        try {
            $header = New-Object byte[] 512
            $skipBuf = New-Object byte[] 65536
            while ($true) {
                $totalRead = 0
                while ($totalRead -lt 512) {
                    $n = $gz.Read($header, $totalRead, 512 - $totalRead)
                    if ($n -eq 0) { break }
                    $totalRead += $n
                }
                if ($totalRead -lt 512) { break }
                $allZero = $true
                for ($i = 0; $i -lt 512; $i++) { if ($header[$i] -ne 0) { $allZero = $false; break } }
                if ($allZero) { break }

                $nameEnd = 0
                while ($nameEnd -lt 100 -and $header[$nameEnd] -ne 0) { $nameEnd++ }
                $name = [System.Text.Encoding]::UTF8.GetString($header, 0, $nameEnd)
                $modeStr = [System.Text.Encoding]::ASCII.GetString($header, 100, 8).Trim([char]0, ' ')
                $sizeStr = [System.Text.Encoding]::ASCII.GetString($header, 124, 12).Trim([char]0, ' ')
                $mode = [Convert]::ToInt32($modeStr, 8)
                $size = [Convert]::ToInt64($sizeStr, 8)
                $found[$name] = $mode

                $padded = $size + ((512 - ($size % 512)) % 512)
                [long]$left = $padded
                while ($left -gt 0) {
                    $chunk = [int][Math]::Min([long]$skipBuf.Length, $left)
                    $n = $gz.Read($skipBuf, 0, $chunk)
                    if ($n -le 0) { throw "Unexpected EOF inside tar archive $archivePath at entry $name" }
                    $left -= $n
                }
            }
        }
        finally { $gz.Dispose() }
    }
    finally { $fs.Dispose() }

    foreach ($req in $expectedEntries) {
        $full = "$rootPrefix/$req"
        if (-not $found.ContainsKey($full)) {
            throw "Missing expected tar entry '$full' in $archivePath"
        }
    }
    foreach ($execRel in @('install.sh', 'WebLingo/uninstall.sh', 'WebLingo/weblingo', 'WebLingo/wasp')) {
        $full = "$rootPrefix/$execRel"
        if (($found[$full] -band 0x49) -eq 0) {
            throw ("Tar entry '$full' is not marked executable (mode={0})." -f [Convert]::ToString($found[$full], 8))
        }
    }
    return $found.Count
}

$mtime = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

foreach ($arch in $architectures) {
    $platform = "linux-$arch"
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
        if (-not [string]::IsNullOrWhiteSpace($LinuxSysroot)) { $buildArgs['LinuxSysroot'] = $LinuxSysroot }
        & $buildScript @buildArgs
        if ($LASTEXITCODE -ne 0) {
            throw "build-native.ps1 failed for $platform with exit code $LASTEXITCODE."
        }
    }

    foreach ($rel in $requiredFiles) {
        $full = Join-Path $pubDir ($rel.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $full)) {
            throw "Required native Linux ($arch) file not found: $full"
        }
    }

    $name = "weblingo-$version-linux-$arch-native"
    $archivePath = Join-Path $Destination "$name.tar.gz"
    if (Test-Path -LiteralPath $archivePath) { Remove-Item -LiteralPath $archivePath -Force }

    $installSh = Read-LfBytes (Join-Path $PSScriptRoot 'install.sh')
    $uninstallSh = Read-LfBytes (Join-Path $PSScriptRoot 'uninstall.sh')
    $readmeMd = Read-LfBytes (Join-Path $PSScriptRoot 'readme-native.md')
    $licenseBytes = Read-LfBytes (Join-Path $repository 'LICENSE')
    $noticesBytes = Read-LfBytes (Join-Path $repository 'THIRD_PARTY_NOTICES.md')

    $outStream = [System.IO.File]::Create($archivePath)
    try {
        $gzip = New-Object System.IO.Compression.GZipStream($outStream, [System.IO.Compression.CompressionLevel]::Optimal, $false)
        try {
            Write-TarEntry $gzip "$name/" 0x1ED $true $null $null $mtime
            Write-TarEntry $gzip "$name/install.sh" 0x1ED $false $installSh $null $mtime
            Write-TarEntry $gzip "$name/readme.md" 0x1A4 $false $readmeMd $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/" 0x1ED $true $null $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/std/" 0x1ED $true $null $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/uninstall.sh" 0x1ED $false $uninstallSh $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/LICENSE" 0x1A4 $false $licenseBytes $null $mtime
            Write-TarEntry $gzip "$name/WebLingo/THIRD_PARTY_NOTICES.md" 0x1A4 $false $noticesBytes $null $mtime

            foreach ($rel in $requiredFiles) {
                $src = Join-Path $pubDir ($rel.Replace('/', '\'))
                $mode = if ($rel -eq 'weblingo' -or $rel -eq 'wasp' -or $rel.EndsWith('.so')) { 0x1ED } else { 0x1A4 }
                Write-TarEntry $gzip "$name/WebLingo/$rel" $mode $false $null $src $mtime
            }
            $optionalUiSo = Join-Path $pubDir 'ui\native.so'
            if (Test-Path -LiteralPath $optionalUiSo) {
                Write-TarEntry $gzip "$name/WebLingo/ui/" 0x1ED $true $null $null $mtime
                Write-TarEntry $gzip "$name/WebLingo/ui/native.so" 0x1ED $false $null $optionalUiSo $mtime
            }

            $trailer = New-Object byte[] 1024
            $gzip.Write($trailer, 0, $trailer.Length)
        }
        finally { $gzip.Dispose() }
    }
    finally { $outStream.Dispose() }

    Write-Host ("Made {0}, {1:N2} MB" -f $archivePath, ((Get-Item -LiteralPath $archivePath).Length / 1MB))

    if (-not $SkipVerify) {
        Write-Host "==> Verifying Linux ($arch) native archive and ELF headers..."
        foreach ($rel in $requiredFiles) {
            Assert-ElfBinary (Join-Path $pubDir ($rel.Replace('/', '\'))) $arch
        }
        $expectedEntries = @('install.sh', 'readme.md', 'WebLingo/uninstall.sh', 'WebLingo/LICENSE', 'WebLingo/THIRD_PARTY_NOTICES.md') +
            ($requiredFiles | ForEach-Object { "WebLingo/$_" })
        $entryCount = Test-TarGzArchive $archivePath $name $expectedEntries
        Write-Host ("    verified: {0} tar entries, {1} ELF ({2}) binaries" -f $entryCount, $requiredFiles.Count, $arch)
    }
}

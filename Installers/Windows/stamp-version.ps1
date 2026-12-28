# Stamps a standard Win32 VS_VERSION_INFO resource (RT_VERSION, ID 1, en-US 0x0409) onto native Windows PE binaries
# (.exe/.dll) that lack one so Windows Explorer shows File/Product version metadata and Windows Installer's File table
# tracks real file versions (preventing versioned-vs-unversioned upgrade/overwrite bugs over managed .NET ZIP installs).
param(
    [Parameter(Mandatory = $true)][string[]]$Paths,
    [Parameter(Mandatory = $true)][string]$FileVersion,
    [Parameter(Mandatory = $true)][string]$ProductVersion,
    [string]$CompanyName = 'The WebLingo Authors',
    [string]$ProductName = 'WebLingo',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

if ($FileVersion -notmatch '^(\d{1,5})\.(\d{1,5})\.(\d{1,5})\.(\d{1,5})$') {
    throw "FileVersion '$FileVersion' must be four 16-bit numbers (e.g. 2026.12.28.306)."
}
$verMajor = [uint16]$Matches[1]
$verMinor = [uint16]$Matches[2]
$verBuild = [uint16]$Matches[3]
$verRev   = [uint16]$Matches[4]

if (-not ('WebLingoPeVersionStamper' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class WebLingoPeVersionStamper
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BeginUpdateResourceW(string pFileName, [MarshalAs(UnmanagedType.Bool)] bool bDeleteExistingResources);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateResourceW(IntPtr hUpdate, IntPtr lpType, IntPtr lpName, ushort wLanguage, byte[] lpData, uint cbData);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndUpdateResourceW(IntPtr hUpdate, [MarshalAs(UnmanagedType.Bool)] bool fDiscard);

    private static void Align4(MemoryStream ms)
    {
        while ((ms.Position & 3) != 0) ms.WriteByte(0);
    }

    private static byte[] BuildBlock(string key, ushort type, byte[] valueBytes, ushort valueLengthField, List<byte[]> children)
    {
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms, Encoding.Unicode, true))
        {
            bw.Write((ushort)0); // wLength placeholder
            bw.Write(valueLengthField);
            bw.Write(type);
            for (int i = 0; i < key.Length; i++) bw.Write((ushort)key[i]);
            bw.Write((ushort)0);
            Align4(ms);
            if (valueBytes != null && valueBytes.Length > 0)
            {
                bw.Write(valueBytes);
            }
            if (children != null)
            {
                for (int i = 0; i < children.Count; i++)
                {
                    Align4(ms);
                    bw.Write(children[i]);
                }
            }
            bw.Flush();
            byte[] data = ms.ToArray();
            ushort totalLen = checked((ushort)data.Length);
            data[0] = (byte)(totalLen & 0xFF);
            data[1] = (byte)((totalLen >> 8) & 0xFF);
            return data;
        }
    }

    private static byte[] BuildStringEntry(string name, string value)
    {
        byte[] valBytes = Encoding.Unicode.GetBytes(value + "\0");
        return BuildBlock(name, 1, valBytes, checked((ushort)(value.Length + 1)), null);
    }

    public static void Stamp(
        string pePath,
        ushort major, ushort minor, ushort build, ushort rev,
        string fileVersionStr, string productVersionStr,
        string companyName, string productName, string fileDescription, string originalFilename)
    {
        bool isDll = pePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

        byte[] ffi;
        using (var ms = new MemoryStream(52))
        using (var bw = new BinaryWriter(ms))
        {
            uint msVer = ((uint)major << 16) | minor;
            uint lsVer = ((uint)build << 16) | rev;
            bw.Write(0xFEEF04BDu);          // dwSignature
            bw.Write(0x00010000u);          // dwStrucVersion
            bw.Write(msVer);                // dwFileVersionMS
            bw.Write(lsVer);                // dwFileVersionLS
            bw.Write(msVer);                // dwProductVersionMS
            bw.Write(lsVer);                // dwProductVersionLS
            bw.Write(0x0000003Fu);          // dwFileFlagsMask
            bw.Write(0x00000000u);          // dwFileFlags
            bw.Write(0x00040004u);          // dwFileOS (VOS_NT_WINDOWS32)
            bw.Write(isDll ? 2u : 1u);      // dwFileType (VFT_DLL / VFT_APP)
            bw.Write(0u);                   // dwFileSubtype
            bw.Write(0u);                   // dwFileDateMS
            bw.Write(0u);                   // dwFileDateLS
            ffi = ms.ToArray();
        }

        var strings = new List<byte[]>
        {
            BuildStringEntry("CompanyName", companyName),
            BuildStringEntry("FileDescription", fileDescription),
            BuildStringEntry("FileVersion", fileVersionStr),
            BuildStringEntry("InternalName", originalFilename),
            BuildStringEntry("LegalCopyright", "Copyright (c) 2026 The WebLingo Authors"),
            BuildStringEntry("OriginalFilename", originalFilename),
            BuildStringEntry("ProductName", productName),
            BuildStringEntry("ProductVersion", productVersionStr)
        };
        byte[] stringTable = BuildBlock("040904B0", 1, null, 0, strings);
        byte[] stringFileInfo = BuildBlock("StringFileInfo", 1, null, 0, new List<byte[]> { stringTable });

        byte[] translationVal = new byte[] { 0x09, 0x04, 0xB0, 0x04 }; // 0x0409 (en-US), 0x04B0 (UTF-16)
        byte[] varBlock = BuildBlock("Translation", 0, translationVal, 4, null);
        byte[] varFileInfo = BuildBlock("VarFileInfo", 1, null, 0, new List<byte[]> { varBlock });

        byte[] versionResource = BuildBlock(
            "VS_VERSION_INFO",
            0,
            ffi,
            52,
            new List<byte[]> { stringFileInfo, varFileInfo });

        IntPtr hUpdate = BeginUpdateResourceW(pePath, false);
        if (hUpdate == IntPtr.Zero)
            throw new InvalidOperationException(string.Format("BeginUpdateResourceW failed for '{0}' (Win32 error {1}).", pePath, Marshal.GetLastWin32Error()));
        bool ok = false;
        try
        {
            if (!UpdateResourceW(hUpdate, (IntPtr)16, (IntPtr)1, 0x0409, versionResource, (uint)versionResource.Length))
                throw new InvalidOperationException(string.Format("UpdateResourceW failed for '{0}' (Win32 error {1}).", pePath, Marshal.GetLastWin32Error()));
            ok = true;
        }
        finally
        {
            if (!EndUpdateResourceW(hUpdate, !ok) && ok)
                throw new InvalidOperationException(string.Format("EndUpdateResourceW failed for '{0}' (Win32 error {1}).", pePath, Marshal.GetLastWin32Error()));
        }
    }
}
'@
}

$stamped = 0
foreach ($p in $Paths) {
    if (-not (Test-Path -LiteralPath $p)) { throw "File not found to stamp: $p" }
    $full = (Resolve-Path -LiteralPath $p).Path
    $ext = [IO.Path]::GetExtension($full).ToLowerInvariant()
    if ($ext -ne '.exe' -and $ext -ne '.dll') { continue }
    $vi = [Diagnostics.FileVersionInfo]::GetVersionInfo($full)
    $hasVer = (-not [string]::IsNullOrWhiteSpace($vi.FileVersion)) -or ($vi.FileMajorPart -ne 0) -or ($vi.FileMinorPart -ne 0) -or ($vi.FileBuildPart -ne 0) -or ($vi.FilePrivatePart -ne 0)
    if (-not $Force -and $hasVer) { continue }
    $leaf = Split-Path -Leaf $full
    $desc = switch ($leaf.ToLowerInvariant()) {
        'weblingo.exe'  { 'WebLingo Command-Line Runtime' }
        'weblingow.exe' { 'WebLingo Windowless Runtime' }
        'wasp.exe'      { 'WASP Web Application Server Pages Host' }
        default         { "$ProductName Native Runtime Component ($leaf)" }
    }
    [WebLingoPeVersionStamper]::Stamp(
        $full,
        $verMajor, $verMinor, $verBuild, $verRev,
        $FileVersion, $ProductVersion,
        $CompanyName, $ProductName, $desc, $leaf)
    $stamped++
}
Write-Host ("Stamped Win32 VS_VERSION_INFO ({0}, Product {1}) onto {2} PE file(s)." -f $FileVersion, $ProductVersion, $stamped)

#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Destination,
    [string] $Cache,
    [ValidateSet('x64', 'arm64', 'x86')] [string[]] $Architecture = @('x64', 'arm64', 'x86')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-OfflinePackage {
    param([string] $Path, [hashtable] $Product, [hashtable] $Package)

    if ((Get-Item -LiteralPath $Path).Length -ne $Package.bytes -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Package.sha256) {
        throw "Unexpected size or SHA-256 for $Path."
    }
    if ($Package.Contains('sha512') -and
        (Get-FileHash -LiteralPath $Path -Algorithm SHA512).Hash -ine $Package.sha512) {
        throw "Microsoft's published SHA-512 does not match $Path."
    }

    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $Package.machine) {
            throw "Unexpected PE machine type for $Path."
        }
    }
    finally { $reader.Dispose() }

    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    $version = [version]::new($info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart)
    if ($version -ne [version]$Product.fileVersion) {
        throw "Unexpected file version $version for $Path. Expected $($Product.fileVersion)."
    }

    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or -not $signature.SignerCertificate -or
        $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -cne $Product.signer) {
        throw "Authenticode signer verification failed for $Path ($($signature.Status))."
    }
}

$manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../WireSock/InstallerReleases.json') |
    ConvertFrom-Json -AsHashtable
$null = New-Item -ItemType Directory -Force -Path $Destination
foreach ($key in @('wireSock', 'desktopRuntime')) {
    $product = $manifest[$key]
    $kind = $key.Substring(0, 1).ToUpperInvariant() + $key.Substring(1)
    foreach ($target in $Architecture) {
        $arch = $target.ToLowerInvariant()
        $package = $product.packages[$arch]
        $name = "$kind-$arch.exe"
        $path = Join-Path $Destination $name
        if ($Cache) {
            Copy-Item -LiteralPath (Join-Path $Cache $name) -Destination $path
        }
        else {
            Invoke-WebRequest -Uri $package.url -OutFile $path
        }
        # The unique digest pins the actual target architecture. The Microsoft Burn wrappers
        # are x86 PE files even when their embedded Windows Desktop payload targets x64 or ARM64.
        Assert-OfflinePackage -Path $path -Product $product -Package $package
    }
}

# Xray-core and Wintun run Xray split tunneling; RouteDesk supports that engine only on Windows x64.
if ('x64' -in $Architecture) {
    $xray = $manifest.xray
    $zip = Join-Path $Destination 'Xray-windows-64.zip'
    if ($Cache) { Copy-Item -LiteralPath (Join-Path $Cache 'Xray-windows-64.zip') -Destination $zip }
    else { Invoke-WebRequest -Uri $xray.url -OutFile $zip }
    if ((Get-Item -LiteralPath $zip).Length -ne $xray.bytes -or
        (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ine $xray.sha256) {
        throw "Unexpected size or SHA-256 for $zip."
    }
    $xrayFolder = Join-Path $Destination 'xray-x64'
    $null = New-Item -ItemType Directory -Force -Path $xrayFolder
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        foreach ($name in @('xray.exe', 'wintun.dll', 'LICENSE', 'LICENSE-Wintun')) {
            $entry = $archive.GetEntry($name)
            if (-not $entry) { throw "Xray archive is missing $name." }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $xrayFolder $name), $true)
        }
    }
    finally { $archive.Dispose() }
    Remove-Item -LiteralPath $zip
    foreach ($file in $xray.files.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $xrayFolder $file) -Algorithm SHA256).Hash -ine $xray.files[$file]) {
            throw "Unexpected SHA-256 for $file in the Xray archive."
        }
    }
}

$wireSockTerms = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'WireSock-EULA.txt')
$dotNetTerms = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'DotNet-Library-License.txt')
$wireSockTerms, $dotNetTerms | Set-Content -LiteralPath (Join-Path $Destination 'Offline-Licenses.txt') -Encoding utf8BOM

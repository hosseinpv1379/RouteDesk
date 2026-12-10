#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'win-x86')]
    [string[]] $Runtime = @('win-x64', 'win-arm64', 'win-x86'),
    [string] $DotNet = 'dotnet',
    [string] $PackageSource,
    [switch] $Offline,
    [switch] $Installer,
    [switch] $OfflineInstaller,
    [switch] $UseSigning,
    [string] $PrerequisiteCache,
    [string] $InnoSetupCompiler
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Join-Path $PSScriptRoot 'App/App.csproj'
$output = Join-Path $PSScriptRoot 'product'
$setupName = 'RouteDesk-Setup.exe'
if ($PrerequisiteCache -and -not $OfflineInstaller) {
    throw '-PrerequisiteCache requires -OfflineInstaller.'
}
if ($OfflineInstaller -and (-not $IsWindows -or ($Offline -and -not $PrerequisiteCache))) {
    throw 'The offline installer requires Windows for Authenticode validation, and -Offline requires -PrerequisiteCache.'
}
if ($Installer -or $OfflineInstaller) {
    if ($Installer -and @('win-x64', 'win-arm64', 'win-x86').Where({ $_ -notin $Runtime }).Count -gt 0) {
        throw 'Building Setup requires all three Windows runtimes.'
    }
    if (-not $InnoSetupCompiler) {
        $InnoSetupCompiler = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty Source
    }
    if (-not $InnoSetupCompiler -and ${env:ProgramFiles(x86)}) {
        $InnoSetupCompiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'
    }
    if (-not $InnoSetupCompiler -or -not (Test-Path -LiteralPath $InnoSetupCompiler -PathType Leaf)) {
        throw 'Install Inno Setup 6.3 or later, or pass its compiler path with -InnoSetupCompiler.'
    }
}
$staging = Join-Path $output ('.stage-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Force -Path $staging

function Publish-Executable {
    param([string] $ProjectPath, [string] $Rid, [string] $AssemblyName, [string] $OutputName,
        [bool] $SelfContained, [switch] $Trim)
    $publish = Join-Path $staging ([IO.Path]::GetFileNameWithoutExtension($OutputName))
    $options = @('publish', $ProjectPath, '-c', 'Release', '-r', $Rid,
        '--self-contained', $SelfContained.ToString().ToLowerInvariant(), '--disable-build-servers',
        '-p:PublishSingleFile=true', '-p:DebugType=None', '-o', $publish)
    if ($SelfContained) {
        $options += '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true'
    }
    if ($Trim) { $options += '-p:PublishTrimmed=true', '-p:InvariantGlobalization=true' }
    if ($PackageSource) { $options += @('--source', $PackageSource) }
    if ($Offline) { $options += '-p:NuGetAudit=false' }
    & $DotNet @options
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $OutputName." }
    $files = @(Get-ChildItem -LiteralPath $publish -File -Recurse)
    if ($files.Count -ne 1 -or $files[0].Name -ne "$AssemblyName.exe") {
        throw "Expected a single $AssemblyName.exe for $OutputName."
    }
    [IO.File]::Move($files[0].FullName, (Join-Path $staging $OutputName))
}

try {
    $architectures = @($Runtime | ForEach-Object { $_.Substring(4).ToLowerInvariant() } | Select-Object -Unique)
    if ($OfflineInstaller) {
        $prerequisites = Join-Path $staging 'prerequisites'
        & (Join-Path $PSScriptRoot 'installer/Get-OfflinePayload.ps1') -Destination $prerequisites `
            -Cache $PrerequisiteCache -Architecture $architectures
    }

    $published = [System.Collections.Generic.List[string]]::new()
    $testPayloads = [System.Collections.Generic.List[string]]::new()
    foreach ($architecture in $architectures) {
        $rid = "win-$architecture"
        $portable = "RouteDesk-$rid.exe"
        Publish-Executable $project $rid 'RouteDesk' $portable $true
        $published.Add($portable)
        if ($Installer -or $OfflineInstaller) {
            $installed = "RouteDesk-Installed-$architecture.exe"
            $helper = "RouteDesk-Prerequisites-$architecture.exe"
            Publish-Executable $project $rid 'RouteDesk' $installed $false
            Publish-Executable (Join-Path $PSScriptRoot 'SetupHelper/SetupHelper.csproj') $rid `
                'RouteDesk-Prerequisites' $helper $true -Trim
            $testPayloads.Add($installed)
            $testPayloads.Add($helper)
        }
    }

    if ($Installer -or $OfflineInstaller) {
        $version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
        $script = Join-Path $PSScriptRoot 'installer/RouteDesk.iss'
        $compilerArgs = @("/DAppVersion=$version", "/DPayloadDir=$staging", "/O$staging")
        if ($UseSigning) { $compilerArgs += '/DUseSigning' }
        if ($Installer) {
            $releases = Get-Content -Raw (Join-Path $PSScriptRoot 'WireSock/InstallerReleases.json') |
                ConvertFrom-Json -AsHashtable
            $downloadArgs = foreach ($architecture in $architectures) {
                $package = $releases.desktopRuntime.packages[$architecture]
                "/DRuntimeUrl_$architecture=$($package.url)"
                "/DRuntimeHash_$architecture=$($package.sha256)"
            }
            & $InnoSetupCompiler @compilerArgs @downloadArgs $script
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $staging $setupName) -PathType Leaf)) {
                throw 'RouteDesk installer compilation failed.'
            }
            $published.Add($setupName)
        }
        if ($OfflineInstaller) {
            foreach ($architecture in $architectures) {
                $name = "RouteDesk-Offline-Setup-$architecture.exe"
                & $InnoSetupCompiler @compilerArgs "/DOfflinePayloadDir=$prerequisites" "/DTargetArchitecture=$architecture" $script
                if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $staging $name) -PathType Leaf)) {
                    throw "RouteDesk offline installer compilation failed for $architecture."
                }
                $published.Add($name)
            }
        }
    }

    $hashLines = [System.Collections.Generic.List[string]]::new()
    foreach ($name in ($published | Sort-Object)) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $staging $name)).Hash.ToLowerInvariant()
        $hashLines.Add("$hash  $name")
    }
    foreach ($name in ($published + $testPayloads)) {
        [IO.File]::Move((Join-Path $staging $name), (Join-Path $output $name), $true)
    }
    $checksums = Join-Path $staging 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($checksums, $hashLines, [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($checksums, (Join-Path $output 'SHA256SUMS.txt'), $true)
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force }

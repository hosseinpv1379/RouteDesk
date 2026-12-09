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
    [string] $PrerequisiteCache,
    [string] $InnoSetupCompiler
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Join-Path $PSScriptRoot 'App/App.csproj'
$output = Join-Path $PSScriptRoot 'product'
$setupName = 'RouteDesk-Setup.exe'
$offlineSetupName = 'RouteDesk-Offline-Setup.exe'
if ($PrerequisiteCache -and -not $OfflineInstaller) {
    throw '-PrerequisiteCache requires -OfflineInstaller.'
}
if ($OfflineInstaller -and (-not $IsWindows -or ($Offline -and -not $PrerequisiteCache))) {
    throw 'The offline installer requires Windows for Authenticode validation, and -Offline requires -PrerequisiteCache.'
}
if ($Installer -or $OfflineInstaller) {
    if (@('win-x64', 'win-arm64', 'win-x86').Where({ $_ -notin $Runtime }).Count -gt 0) {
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
try {
    if ($OfflineInstaller) {
        $prerequisites = Join-Path $staging 'prerequisites'
        & (Join-Path $PSScriptRoot 'installer/Get-OfflinePayload.ps1') -Destination $prerequisites -Cache $PrerequisiteCache
    }

    foreach ($rid in $Runtime) {
        $publish = Join-Path $staging $rid
        $options = @('publish', $project, '-c', 'Release', '-r', $rid, '--self-contained', 'true', '--disable-build-servers',
            '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true', '-p:DebugType=None', '-o', $publish)
        if ($PackageSource) { $options += @('--source', $PackageSource) }
        if ($Offline) { $options += '-p:NuGetAudit=false' }
        & $DotNet @options
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $rid." }
        $files = @(Get-ChildItem -LiteralPath $publish -File -Recurse)
        if ($files.Count -ne 1 -or $files[0].Name -ne 'RouteDesk.exe') {
            throw "Expected one self-contained executable for $rid."
        }
        [IO.File]::Move($files[0].FullName, (Join-Path $staging "RouteDesk-$rid.exe"))
    }

    if ($Installer -or $OfflineInstaller) {
        $version = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot 'Directory.Build.props'))).Project.PropertyGroup.Version
        $script = Join-Path $PSScriptRoot 'installer/RouteDesk.iss'
        $compilerArgs = @("/DAppVersion=$version", "/DPayloadDir=$staging", "/O$staging")
        if ($Installer) {
            & $InnoSetupCompiler @compilerArgs $script
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $staging $setupName) -PathType Leaf)) {
                throw 'RouteDesk installer compilation failed.'
            }
        }
        if ($OfflineInstaller) {
            & $InnoSetupCompiler @compilerArgs "/DOfflinePayloadDir=$prerequisites" $script
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $staging $offlineSetupName) -PathType Leaf)) {
                throw 'RouteDesk offline installer compilation failed.'
            }
        }
    }

    $hashLines = [System.Collections.Generic.List[string]]::new()
    foreach ($rid in $Runtime) {
        $name = 'RouteDesk-' + $rid + '.exe'
        $final = Join-Path $output $name
        [IO.File]::Move((Join-Path $staging $name), $final, $true)
    }
    if ($Installer) {
        [IO.File]::Move((Join-Path $staging $setupName), (Join-Path $output $setupName), $true)
    }
    if ($OfflineInstaller) {
        [IO.File]::Move((Join-Path $staging $offlineSetupName), (Join-Path $output $offlineSetupName), $true)
    }

    $executables = Get-ChildItem -LiteralPath $output -Filter 'RouteDesk-*.exe' |
        Where-Object { $_.Name -like 'RouteDesk-win-*.exe' -or ($Installer -and $_.Name -eq $setupName) -or
            ($OfflineInstaller -and $_.Name -eq $offlineSetupName) } |
        Sort-Object Name
    foreach ($exe in $executables) {
        $hashLines.Add(('{0}  {1}' -f (Get-FileHash -LiteralPath $exe.FullName).Hash.ToLowerInvariant(), $exe.Name))
    }
    $checksums = Join-Path $staging 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($checksums, $hashLines, [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($checksums, (Join-Path $output 'SHA256SUMS.txt'), $true)
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force }

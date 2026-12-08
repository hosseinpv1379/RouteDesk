#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64', 'win-x86')]
    [string[]] $Runtime = @('win-x64', 'win-arm64', 'win-x86'),
    [string] $DotNet = 'dotnet',
    [string] $PackageSource,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = Join-Path $PSScriptRoot 'App/App.csproj'
$output = Join-Path $PSScriptRoot 'product'
$staging = Join-Path $output ('.stage-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Force -Path $staging
try {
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
    }

    $hashLines = [System.Collections.Generic.List[string]]::new()
    foreach ($rid in $Runtime) {
        $name = 'RouteDesk-' + $rid + '.exe'
        $final = Join-Path $output $name
        [IO.File]::Move((Join-Path $staging "$rid/RouteDesk.exe"), $final, $true)
    }

    foreach ($exe in Get-ChildItem -LiteralPath $output -Filter 'RouteDesk-win-*.exe' | Sort-Object Name) {
        $hashLines.Add(('{0}  {1}' -f (Get-FileHash -LiteralPath $exe.FullName).Hash.ToLowerInvariant(), $exe.Name))
    }
    $checksums = Join-Path $staging 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($checksums, $hashLines, [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($checksums, (Join-Path $output 'SHA256SUMS.txt'), $true)
}
finally { Remove-Item -LiteralPath $staging -Recurse -Force }
